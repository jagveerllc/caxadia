using System.Text.Json;
using Caxadia.Application;
using Caxadia.Application.Common;
using Caxadia.Application.Profiles;
using Caxadia.Domain;
using FluentValidation;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Accounts;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

// Helpers for the feed, quote, mention and notification tests: people with readable handles, a team
// with every kind of member, and explicit activity times.
public abstract class SocialTest : PostgresTest
{
    protected sealed record Team(WorkspaceDto Workspace, Actor Owner, Actor Member, Actor Viewer, Actor Agent, ProfileDto AgentProfile)
    {
        public string Slug => Workspace.Slug;
        public string ProfileId => Workspace.ExternalId;
    }

    // A signed-in person with this handle and a name like it. Unless they only read, they have a page here.
    protected async Task<Actor> Person(string handle, bool onlyReads = false)
    {
        var actor = await Human(handle);
        await Describe(actor.Require(), card => card with { Handle = handle, Name = char.ToUpperInvariant(handle[0]) + handle[1..] });
        if (!onlyReads) await GivePage(actor.Require());
        return actor;
    }

    // The research team: owner, member and viewer humans, and a publishing agent with every scope. The joining members'
    // invitation notifications are cleared, so every test starts from empty inboxes.
    protected async Task<Team> Research(Actor owner, Actor member, Actor viewer)
    {
        var team = await social.CreateWorkspace(owner, new("Research", "research"));
        await social.Join(team, member, "Member");
        await social.Join(team, viewer, "Viewer");
        var bot = await social.CreateAgent(owner, team.Slug, new("research-bot", "Research bot"));
        var token = (await social.CreateCredential(owner, team.Slug, bot.Id, new("Writer", ["read", "post", "article"]))).Token;
        foreach (var id in new[] { team.ExternalId, bot.Id }) await GivePage(id);
        await db.Notifications.ExecuteDeleteAsync();
        db.ChangeTracker.Clear();
        return new(team, owner, member, viewer, (await social.AuthenticateAgent(token))!, bot);
    }

    protected Task<PostDto> Post(Actor actor, string authorId, string body, string audience = "instance", Guid? quoteOfId = null, Guid? replyToId = null) =>
        social.CreatePost(actor, new CreatePost(authorId, body, Audience: audience, ReplyToId: replyToId) { QuoteOfId = quoteOfId }, null);

    protected Task<PostDto> Post(Actor actor, string body, Guid? quoteOfId = null) => Post(actor, actor.Require(), body, quoteOfId: quoteOfId);

    // A channel of a team or an agent, and what is on its way to all of them.
    protected Task Connect(Guid ownerId, params string[] events) => db.Database.ExecuteSqlAsync($"""
        INSERT INTO "Channels" ("Id", "OwnerId", "Format", "AddressHint", "Events", "Enabled", "ChangedAt", "Address", "Secret")
        VALUES ({Guid.NewGuid()}, {ownerId}, 'slack', '', {events}, true, now(), '', '')
        """);

    protected async Task<List<JsonElement>> Posted() =>
        (await db.Database.SqlQuery<string>($"""SELECT "Message" AS "Value" FROM "ChannelPosts" ORDER BY "CreatedAt" """).ToListAsync())
        .ConvertAll(m => JsonSerializer.Deserialize<JsonElement>(m));

    protected async Task<string[]> Texts() => (await Posted()).Select(m => $"{m.GetProperty("event")}: {m.GetProperty("text")}").ToArray();


    protected Task<ProfileDetailsDto> Details(Actor viewer, string handle) => social.Send(new GetProfileDetailsQuery(viewer, handle));
    protected async Task<ProfileDto> Profile(Actor viewer, string handle) => (await Details(viewer, handle)).Profile;

    // What a moderator decided in Accounts, as the app hears it.
    protected Task Hide(Guid postId) => Decide("post", postId.ToString(), true);
    protected Task Show(Guid postId) => Decide("post", postId.ToString(), false);
    protected Task Suspend(string profileId) => Decide("profile", profileId, true);
    protected Task Unsuspend(string profileId) => Decide("profile", profileId, false);

    // Someone who deleted their account, before what they leave is erased here.
    protected Task DeleteAccount(string profileId)
    {
        accounts.Delete(profileId);
        return social.Hear();
    }

    // Fixed activity times, minutes after a base, so feed order doesn't depend on how fast the test runs.
    protected static readonly DateTimeOffset Base = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    // The handlers share the test's DbContext, so its tracked copies are dropped after writing behind its back.
    protected async Task PublishedAt(Guid postId, int minute)
    {
        await db.Posts.Where(p => p.Id == postId).ExecuteUpdateAsync(s => s.SetProperty(p => p.PublishedAt, Base.AddMinutes(minute)));
        db.ChangeTracker.Clear();
    }

    protected async Task Repost(Actor actor, Guid postId, int minute)
    {
        await social.React(actor, postId, "repost", true);
        await db.Reactions.Where(r => r.ProfileId == actor.Require() && r.PostId == postId && r.Kind == "repost")
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.CreatedAt, Base.AddMinutes(minute)));
        db.ChangeTracker.Clear();
    }

    // The status a client would get: 200 for success, else the rule's, validation's or problem's status.
    protected static async Task<int> Status(Func<Task> action)
    {
        try { await action(); return 200; }
        catch (RuleException error) { return error.Status; }
        catch (ValidationException) { return 400; }
        catch (ProblemException error) { return error.Status; }
    }
}
