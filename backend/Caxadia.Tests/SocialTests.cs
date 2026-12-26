using System.Net;
using System.Net.Http.Json;
using Caxadia.Application;
using Caxadia.Application.Agents;
using Caxadia.Domain;
using Caxadia.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ModelContextProtocol.Client;
using Npgsql;

namespace Caxadia.Tests;

public sealed class RulesTests
{
    [Fact]
    public void GraphemeLimitsCountEmojiAsOneCharacter()
    {
        var text = string.Concat(Enumerable.Repeat("👨‍👩‍👧‍👦", 500));
        Assert.Equal(text, Rules.Text(text, 1, 500, "Body"));
        Assert.Throws<RuleException>(() => Rules.Text(text + "a", 1, 500, "Body"));
    }
    [Theory]
    [InlineData("Owner")]
    [InlineData("Admin")]
    public void AgentsCannotHaveManagerRoles(string role) => Assert.Throws<RuleException>(() => Rules.Role("agent", role));
    [Fact]
    public void ReadOnlyCredentialCannotPublish()
    {
        var actor = new Actor("agt_1", null, true, new HashSet<string> { "read" });
        Assert.Equal(403, Assert.Throws<RuleException>(() => actor.RequireScope("post")).Status);
    }
}

public sealed partial class SocialTests : PostgresTest
{
    [PostgresFact]
    public async Task AudienceSearchAndDraftsDoNotLeak()
    {
        var alice = await Human("alice"); var bob = await Human("bob");
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        var secret = await social.CreatePost(alice, new(team.ExternalId, "confidential phrase", Audience: "team"), null);
        var draft = await social.CreatePost(alice, new(alice.Require(), "draft secret", "Article", "article", Status: "draft"), null);
        Assert.Empty((await social.Feed(bob, null, "confidential", null, null)).Items);
        Assert.Empty((await social.Feed(Actor.Anonymous, null, null, null, null)).Items);
        Assert.Equal(404, (await Assert.ThrowsAsync<RuleException>(() => social.PostDetail(bob, secret.Id))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<RuleException>(() => social.PostDetail(bob, draft.Id))).Status);
        await social.Join(team, bob, "Viewer");
        Assert.Single((await social.Feed(bob, null, "confidential", null, null)).Items);
        Assert.Equal(403, (await Assert.ThrowsAsync<RuleException>(() => social.CreatePost(bob, new(team.ExternalId, "Cannot publish"), null))).Status);
        Assert.Equal(403, (await Assert.ThrowsAsync<RuleException>(() => social.CreatePost(bob, new(bob.Require(), "Viewers only read here", ReplyToId: secret.Id), null))).Status);
    }

    [PostgresFact]
    public async Task AgentCredentialsAreScopedRevocableAndMembershipBound()
    {
        var alice = await Human("alice");
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        var agent = await social.CreateAgent(alice, team.Slug, new("research-bot", "Research bot"));
        var issued = await social.CreateCredential(alice, team.Slug, agent.Id, new("Read only", ["read"]));
        var token = issued.Token;
        Assert.DoesNotContain(token, (await db.Credentials.SingleAsync()).TokenHash);
        var actor = (await social.AuthenticateAgent(token))!;
        Assert.True(actor.IsAgent);
        Assert.Equal(403, (await Assert.ThrowsAsync<RuleException>(() => social.CreatePost(actor, new(agent.Id, "No"), null))).Status);
        await social.RevokeCredential(alice, team.Slug, agent.Id, issued.Id);
        Assert.Null(await social.AuthenticateAgent(token));
        // Revoking again keeps the first revocation time and audit record.
        var revokedAt = (await db.Credentials.AsNoTracking().SingleAsync(c => c.Id == issued.Id)).RevokedAt;
        await social.RevokeCredential(alice, team.Slug, agent.Id, issued.Id);
        Assert.Equal(revokedAt, (await db.Credentials.AsNoTracking().SingleAsync(c => c.Id == issued.Id)).RevokedAt);
        Assert.Single(await db.Audit.Where(a => a.Action == "credential.revoke").ToListAsync());
        var writer = await social.CreateCredential(alice, team.Slug, agent.Id, new("Writer", ["read", "post"]));
        var writingActor = (await social.AuthenticateAgent(writer.Token))!;
        var post = await social.CreatePost(writingActor, new(agent.Id, "Agent post"), null);
        Assert.Equal("agent", post.Author.Kind);
        await social.Send(new RemoveAgentCommand(alice, team.Slug, agent.Id));
        Assert.Null(await social.AuthenticateAgent(writer.Token));
        Assert.Single((await social.Feed(alice, null, "Agent post", null, null)).Items);
    }

    [PostgresFact]
    public async Task ViewerAgentCannotGetWriteCredential()
    {
        var alice = await Human("alice");
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        var agent = await social.CreateAgent(alice, team.Slug, new("research-bot", "Research bot"));
        await social.Send(new ChangeAgentCommand(alice, team.Slug, agent.Id, new("Viewer")));
        Assert.Equal(403, (await Assert.ThrowsAsync<RuleException>(() => social.CreateCredential(alice, team.Slug, agent.Id, new("No", ["read", "post"])))).Status);
        Assert.Equal(400, (await Assert.ThrowsAsync<RuleException>(() => social.Send(new ChangeAgentCommand(alice, team.Slug, agent.Id, new("Owner"))))).Status);
    }

    [PostgresFact]
    public async Task IdempotencyPreventsDuplicateWritesAndDetectsChangedPayload()
    {
        var alice = await Human("alice"); var key = Guid.NewGuid().ToString();
        var request = new CreatePost(alice.Require(), "Original");
        var first = await social.CreatePost(alice, request, key);
        Assert.Equal(first.Id, (await social.CreatePost(alice, request, key)).Id);
        Assert.Equal(409, (await Assert.ThrowsAsync<RuleException>(() => social.CreatePost(alice, request with { Body = "Changed" }, key))).Status);
        Assert.Equal(1, await db.Posts.CountAsync());
    }

    [PostgresFact]
    public async Task BlocksApplyToDirectReadsSearchAndNotifications()
    {
        var alice = await Human("alice"); var bob = await Human("bob");
        var post = await social.CreatePost(alice, new(alice.Require(), "Visible before block"), null);
        await social.React(bob, post.Id, "like", true);
        Assert.Single(await social.Notifications(alice));
        await social.Relate(alice, bob.Require(), "block", true);
        Assert.Empty(await social.Notifications(alice));
        Assert.Empty((await social.Feed(bob, null, null, null, null)).Items);
        Assert.Equal(404, (await Assert.ThrowsAsync<RuleException>(() => social.PostDetail(bob, post.Id))).Status);
        Assert.Empty(await social.Profiles(bob, "alice"));
    }

    [PostgresFact]
    public async Task PublishedTeamArticleCannotWidenAudienceViaDraftRoundtrip()
    {
        var alice = await Human("alice");
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        var article = await social.CreatePost(alice, new(team.ExternalId, "Private article", "Title", "article", "team"), null);
        await social.EditPost(alice, article.Id, new("Private article", "Title", "draft"));
        Assert.Equal(400, (await Assert.ThrowsAsync<RuleException>(() => social.EditPost(alice, article.Id, new("Private article", "Title", "published", "instance")))).Status);
        Assert.Empty((await social.Feed(Actor.Anonymous, null, null, null, null)).Items);
    }

    [PostgresFact]
    public async Task PaginationAndArticleFilterRunInPostgres()
    {
        var alice = await Human("alice");
        for (var i = 0; i < 4; i++) await social.CreatePost(alice, new(alice.Require(), "Post " + i), null);
        var article = await social.CreatePost(alice, new(alice.Require(), "Long form", "Title", "article"), null);
        var first = await social.Feed(alice, null, null, null, null, 2);
        var second = await social.Feed(alice, null, null, null, first.NextCursor, 2);
        Assert.NotNull(first.NextCursor);
        Assert.Empty(first.Items.Select(p => p.Id).Intersect(second.Items.Select(p => p.Id)));
        Assert.Equal(article.Id, Assert.Single((await social.Feed(alice, null, null, null, null, kind: "article")).Items).Id);
    }

    [PostgresFact]
    public async Task HttpAndOfficialMcpClientShareAuthorizationAndRevocation()
    {
        var alice = await Human("alice");
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        var agent = await social.CreateAgent(alice, team.Slug, new("research-bot", "Research bot"));
        var issued = await social.CreateCredential(alice, team.Slug, agent.Id, new("MCP", ["read", "post"]));
        using var app = new TestApps.Oidc(connection, accounts);
        using var http = app.BearerClient(issued.Token);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/me")).StatusCode);
        await using var client = await TestApps.ConnectMcp(http, TestContextToken());
        var tools = await client.ListToolsAsync(cancellationToken: TestContextToken());
        Assert.Contains(tools, t => t.Name == "create_post");
        var created = await client.CallToolAsync("create_post", new Dictionary<string, object?> { ["authorId"] = agent.Id.ToString(), ["body"] = "Posted through MCP", ["idempotencyKey"] = Guid.NewGuid().ToString() }, cancellationToken: TestContextToken());
        Assert.NotEqual(true, created.IsError);
        Assert.Single((await social.Feed(alice, null, "Posted through MCP", null, null)).Items);
        var readOnly = await social.CreateCredential(alice, team.Slug, agent.Id, new("MCP read", ["read"]));
        using var readerHttp = app.BearerClient(readOnly.Token);
        await using var reader = await TestApps.ConnectMcp(readerHttp, TestContextToken());
        var denied = await reader.CallToolAsync("create_post", new Dictionary<string, object?> { ["authorId"] = agent.Id.ToString(), ["body"] = "Must not persist", ["idempotencyKey"] = Guid.NewGuid().ToString() }, cancellationToken: TestContextToken());
        Assert.True(denied.IsError);
        Assert.Empty((await social.Feed(alice, null, "Must not persist", null, null)).Items);
        await social.RevokeCredential(alice, team.Slug, agent.Id, issued.Id);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/me")).StatusCode);
    }

    [PostgresFact]
    public async Task EquivalentUuidIdempotencyKeysReplayOnePost()
    {
        var alice = await Human("alice");
        var key = Guid.NewGuid();
        var request = new CreatePost(alice.Require(), "Retry-safe publication");
        var post = await social.CreatePost(alice, request, key.ToString("D"));
        Assert.Equal(post.Id, (await social.CreatePost(alice, request, key.ToString("D").ToUpperInvariant())).Id);
        Assert.Equal(post.Id, (await social.CreatePost(alice, request, key.ToString("B"))).Id);
        Assert.Equal(1, await db.Posts.CountAsync());
    }

    [PostgresFact]
    public async Task ConcurrentIdempotentRetriesReturnTheSameCommittedPost()
    {
        var alice = await Human("alice");
        var key = Guid.NewGuid().ToString();
        var barrier = new ConcurrentPostSaveBarrier();
        await using var firstDb = new CaxadiaDbContext(new DbContextOptionsBuilder<CaxadiaDbContext>().UseNpgsql(connection).AddInterceptors(barrier).Options);
        await using var secondDb = new CaxadiaDbContext(new DbContextOptionsBuilder<CaxadiaDbContext>().UseNpgsql(connection).AddInterceptors(barrier).Options);
        var request = new CreatePost(alice.Require(), "One publication");
        using var first = new SocialHandlers(firstDb, accounts);
        using var second = new SocialHandlers(secondDb, accounts);
        var result = await Task.WhenAll(
            first.CreatePost(alice, request, key),
            second.CreatePost(alice, request, key));
        Assert.Equal(result[0].Id, result[1].Id);
        Assert.Equal(1, await db.Posts.CountAsync());
        Assert.Equal(1, await db.Audit.CountAsync(a => a.Action == "post.create"));
    }

    [PostgresFact]
    public async Task ViewerAgentsCannotListDraftsTheyCanNoLongerRead()
    {
        var alice = await Human("alice");
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        var agent = await social.CreateAgent(alice, team.Slug, new("research-bot", "Research bot"));
        var writer = await social.CreateCredential(alice, team.Slug, agent.Id, new("Writer", ["read", "article"]));
        var author = (await social.AuthenticateAgent(writer.Token))!;
        var draft = await social.CreatePost(author, new(agent.Id, "Unpublished private draft", "Draft", "article", Status: "draft"), null);
        await social.Send(new ChangeAgentCommand(alice, team.Slug, agent.Id, new("Viewer")));
        var readerCredential = await social.CreateCredential(alice, team.Slug, agent.Id, new("Reader", ["read"]));
        var reader = (await social.AuthenticateAgent(readerCredential.Token))!;
        Assert.Equal(404, (await Assert.ThrowsAsync<RuleException>(() => social.PostDetail(reader, draft.Id))).Status);
        Assert.Empty(await social.Drafts(reader));
    }

    [PostgresFact]
    public async Task ANullRoleIsRejectedWithoutChangingData()
    {
        var owner = await Human("alice");
        var team = await social.CreateWorkspace(owner, new("Research", "research"));
        var agent = await social.CreateAgent(owner, team.Slug, new("research-bot", "Research bot"));
        using var app = new TestApps.Oidc(connection, accounts);
        using var http = app.Client("alice");
        var role = await http.PatchAsJsonAsync($"/api/workspaces/{team.Slug}/agents/{agent.Id}", new { role = (string?)null });
        Assert.Equal(HttpStatusCode.BadRequest, role.StatusCode);
        await using var verify = NewDb();
        Assert.Equal("Member", (await verify.Memberships.SingleAsync(m => m.WorkspaceId == team.Id && m.ProfileId == agent.Id)).Role);
    }

    private sealed class ConcurrentPostSaveBarrier : SaveChangesInterceptor
    {
        private int waiting;
        private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<Post>().Any(e => e.State == EntityState.Added))
            {
                if (Interlocked.Increment(ref waiting) == 2) ready.TrySetResult();
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }
            return result;
        }
    }

    private static CancellationToken TestContextToken() => new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token;
}
