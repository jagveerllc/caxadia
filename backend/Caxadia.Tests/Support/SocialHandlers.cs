using System.Text.Json.Nodes;
using Caxadia.Application;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Agents;
using Caxadia.Application.Chat;
using Caxadia.Application.Media;
using Caxadia.Application.Common;
using Caxadia.Application.Notifications;
using Caxadia.Application.Posts;
using Caxadia.Application.Profiles;
using Caxadia.Application.RateLimits;
using Caxadia.Application.Workspaces;
using Caxadia.Domain;
using Caxadia.Infrastructure;
using Caxadia.Infrastructure.Lifecycle;
using Caxadia.Infrastructure.Media;
using Jagveer.Platform.Runtime.Profiles;
using Jagveer.Platform.Runtime.SignIn;
using Jagveer.Platform.Runtime.Storage;
using Jagveer.Platform.Runtime.Workspaces;
using MediatR;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;

namespace Caxadia.Tests;

// Sends application requests through the same mediator pipeline as HTTP, MCP and chat (validators included), over
// one DbContext. The methods are the operations the PostgreSQL tests use, one request each.
public sealed class SocialHandlers : IDisposable
{
    private readonly CaxadiaDbContext db;
    private readonly FakeAccounts accounts;
    private readonly TimeProvider time;
    private readonly ServiceProvider services;
    private readonly IServiceScope scope;

    // configuration: settings for the media and lifecycle services (Media:*, Storage:*, Retention:*); none keeps the defaults.
    // time: the clock (signed media URLs); the system clock when null. objects: the object store, with Storage:Provider set to one.
    public SocialHandlers(CaxadiaDbContext db, FakeAccounts accounts, IConfiguration? configuration = null, TimeProvider? time = null, IObjectStore? objects = null)
    {
        (this.db, this.accounts, this.time) = (db, accounts, time ?? TimeProvider.System);
        var collection = new ServiceCollection().AddSingleton(this.time).AddSingleton(db).AddSingleton<ICaxadiaDbContext>(db)
            .AddCaxadia(accounts, configuration, objects);
        services = collection.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        scope = services.CreateScope();
    }

    public Task<T> Send<T>(IRequest<T> request) => scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    public Task Send(IRequest request) => scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    // A service of the handlers' scope, or one built from its services (a test's own helper).
    public T Service<T>() where T : notnull => scope.ServiceProvider.GetRequiredService<T>();
    public T Create<T>() => ActivatorUtilities.CreateInstance<T>(scope.ServiceProvider);
    public void Dispose() { scope.Dispose(); services.Dispose(); }

    // A person signs in: they and their workspaces come from Accounts, with their profiles.
    public async Task<string> SignIn(string subject)
    {
        var claim = accounts.Claim(subject);
        // In whole seconds like a token, or one that is made later in this second counts as older.
        var issuedAt = DateTimeOffset.FromUnixTimeSeconds(time.GetUtcNow().ToUnixTimeSeconds());
        var workspaces = new SignedInWorkspaces(WorkspaceClaims.Parse(claim, "caxadia").Entries!, WorkspaceClaims.Hash(claim), issuedAt);
        await Service<ISignInStore>().SaveAsync(new(subject, null, null, false, null), workspaces, default);
        await Service<ProfileDirectory>().KnowAsync(workspaces.Entries.Select(e => e.Id), default);
        return await db.Authors.Where(a => a.Subject == subject).Select(a => a.Id).SingleAsync();
    }

    // What changed in Accounts since the last time: profiles, follows, blocks, moderators' decisions.
    public async Task Hear()
    {
        await services.RunAccountsJobs();
        db.ChangeTracker.Clear();
    }

    public Task<Actor?> AuthenticateAgent(string token) => scope.ServiceProvider.GetRequiredService<AgentAuthentication>().Authenticate(token);

    public Task<MeDto> Me(Actor actor) => Send(new GetMeQuery(actor));
    public Task<ProfileDto[]> Profiles(Actor actor, string? query) => Send(new SearchProfilesQuery(actor, query));
    // In Accounts, where follows and blocks are. Its own commands need a page of the other one here.
    public Task Relate(Actor actor, string id, string kind, bool enabled)
    {
        accounts.Relate(actor.Require(), kind, id, enabled);
        return Hear();
    }
    public async Task Mute(Actor actor, string id, bool muted = true)
    {
        if (muted) db.Mutes.Add(new() { SourceId = actor.Require(), TargetId = id, CreatedAt = time.GetUtcNow() });
        else db.Mutes.Remove(await db.Mutes.SingleAsync(m => m.SourceId == actor.Require() && m.TargetId == id));
        await db.SaveChangesAsync();
    }

    public Task<FeedDto> Feed(Actor actor, string? feed, string? query, string? author, string? before, int limit = 20, string? kind = null, string? authors = null,
        string? replies = null, bool media = false) =>
        Send(new GetFeedQuery(actor, feed, query, author, before, limit, kind, authors, replies, media));
    public Task<PostDetailDto> PostDetail(Actor actor, Guid id) => Send(new GetPostQuery(actor, id));
    public async Task<IReadOnlyList<PostDto>> Drafts(Actor actor) => (await Send(new ListDraftsQuery(actor))).Items;
    public Task<PostDto> CreatePost(Actor actor, CreatePost post, string? key) => Send(new CreatePostCommand(actor, post, key));
    public Task<PostDto> EditPost(Actor actor, Guid id, UpdatePost changes) => Send(new UpdatePostCommand(actor, id, changes));
    public Task React(Actor actor, Guid id, string kind, bool enabled) => Send(new SetReactionCommand(actor, id, kind, enabled));
    public async Task<IReadOnlyList<NotificationDto>> Notifications(Actor actor) => (await Send(new ListNotificationsQuery(actor))).Items;
    public Task<NotificationPageDto> NotificationPage(Actor actor, string? before = null, int limit = 30) => Send(new ListNotificationsQuery(actor, before, limit));
    public Task<int> NewCount(Actor actor) => Send(new CountNewNotificationsQuery(actor));

    public Task<WorkspaceDetailDto> Workspace(Actor actor, string slug) => Send(new GetWorkspaceQuery(actor, slug));

    // A team made in Accounts, as Caxadia knows it once its owner is back.
    public async Task<WorkspaceDto> CreateWorkspace(Actor owner, NewTeam team)
    {
        var id = accounts.AddTeam(owner.Subject!, team.Name, team.Handle);
        await SignIn(owner.Subject!);
        return (await Send(new ListMyWorkspacesQuery(owner))).Single(w => w.ExternalId == id);
    }

    // The person joins the team with this role in Accounts, or has it from now on.
    public Task Join(WorkspaceDto team, Actor person, string role) => SetRole(team, person, role);
    public Task Leave(WorkspaceDto team, Actor person) => SetRole(team, person, null);

    private Task SetRole(WorkspaceDto team, Actor person, string? role)
    {
        accounts.SetRole(team.ExternalId, person.Subject!, role);
        return SignIn(person.Subject!);
    }

    public Task<ProfileDto> CreateAgent(Actor actor, string slug, CreateAgent agent) => Send(new CreateAgentCommand(actor, slug, agent));
    public async Task<(Guid Id, string Token)> CreateCredential(Actor actor, string slug, string agentId, CreateCredential credential)
    {
        var made = await Send(new CreateCredentialCommand(actor, slug, agentId, credential));
        return (made.Key.Id, made.Secret);
    }
    public Task RevokeCredential(Actor actor, string slug, string agentId, Guid credentialId) => Send(new RevokeCredentialCommand(actor, slug, agentId, credentialId));
}

// A team as someone names it in Accounts.
public sealed record NewTeam(string Name, string Handle);
