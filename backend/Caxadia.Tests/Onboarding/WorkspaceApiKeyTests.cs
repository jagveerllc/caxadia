using System.Net;
using System.Net.Http.Json;
using Caxadia.Application;
using Caxadia.Application.Keys;
using Caxadia.Application.Articles;
using Caxadia.Application.Common;
using Caxadia.Application.Jobs;
using Caxadia.Application.Media;
using Caxadia.Domain;
using Caxadia.Infrastructure.Jobs;
using Jagveer.Platform.Runtime.SignIn;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using static Caxadia.Tests.Media.TestImages;

namespace Caxadia.Tests.Onboarding;

public sealed class WorkspaceApiKeyTests : OnboardingTest
{
    private static string Text(CallToolResult result) =>
        string.Join("", result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    [PostgresFact]
    public async Task WorkspaceKeysDistinguishShortPostAndArticlePermission()
    {
        using var app = new TestApps.Oidc(connection, accounts);
        using var human = app.Client("alice");
        var workspace = (await Body(await human.GetAsync("/api/me"))).GetProperty("workspaces")[0];
        Assert.False(workspace.TryGetProperty("canPublishPosts", out _));
        foreach (var scope in new[] { "read", "article", "post" })
        {
            var (_, secret) = await MakeKey(human, "alice", scope == "read" ? [] : [scope]);
            using var reader = app.BearerClient(secret);
            var selected = Assert.Single((await Body(await reader.GetAsync("/api/workspaces"))).EnumerateArray());
            Assert.Equal(scope != "read", selected.GetProperty("canPublish").GetBoolean());
            Assert.Equal(scope == "post", selected.GetProperty("canPublishPosts").GetBoolean());
        }
    }

    [PostgresFact]
    public async Task KeysDefaultToReadOnly()
    {
        using var app = new TestApps.Oidc(connection, accounts);
        using var human = app.Client("alice");
        var me = await Body(await human.GetAsync("/api/me"));
        var workspaceId = me.GetProperty("workspaces")[0].GetProperty("id").GetGuid();
        var authorId = me.GetProperty("profile").GetProperty("id").GetString()!;
        const string Keys = "/api/workspaces/alice/api-keys";
        var request = new { name = "Local reader" };
        var made = await human.PostAsJsonAsync(Keys, request);
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        Assert.True(made.Headers.CacheControl?.NoStore);
        var body = await Body(made);
        var secret = body.GetProperty("secret").GetString()!;
        Assert.StartsWith("caxk_", secret);
        var id = body.GetProperty("key").GetProperty("id").GetGuid();
        Assert.Equal(["read"], (await db.ApiKeys.AsNoTracking().SingleAsync()).Scopes);

        using var key = app.BearerClient(secret);
        var selected = (await Body(await key.GetAsync("/api/me"))).GetProperty("workspaces")[0];
        Assert.False(selected.GetProperty("canPublish").GetBoolean());
        Assert.False(selected.GetProperty("canManage").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await key.GetAsync("/api/feed")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await key.GetAsync("/api/feed?feed=bookmarks")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await key.PostAsJsonAsync("/api/posts", new { authorId, body = "No write" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await key.GetAsync(Keys)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await key.PostAsJsonAsync(Keys, request)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await key.DeleteAsync($"{Keys}/{id}")).StatusCode);
        await using (var client = await TestApps.ConnectMcp(key))
        {
            var tools = await client.ListToolsAsync();
            Assert.Contains(tools, t => t.Name == "get_me");
            Assert.DoesNotContain(tools, t => t.Name == "create_post");
            Assert.DoesNotContain(tools, t => t.Name == "read_notifications");
            Assert.Contains(workspaceId.ToString(), Text(await client.CallToolAsync("get_me", new Dictionary<string, object?>())));
            Assert.True((await client.CallToolAsync("create_post", new Dictionary<string, object?>
            {
                ["authorId"] = authorId.ToString(), ["body"] = "No write", ["idempotencyKey"] = Guid.NewGuid().ToString(),
            })).IsError);
        }

        Assert.Equal(HttpStatusCode.NoContent, (await human.DeleteAsync($"{Keys}/{id}")).StatusCode);
        foreach (var invalid in new[] { secret, "caxk_bad", "caxp_" + secret[5..], "unrecognized" })
        {
            key.DefaultRequestHeaders.Authorization = new("Bearer", invalid);
            Assert.Equal(HttpStatusCode.Unauthorized, (await key.GetAsync("/api/me")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await key.PostAsJsonAsync(Keys, request)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await key.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/list" })).StatusCode);
        }
        Assert.Empty(await db.Posts.AsNoTracking().ToListAsync());
    }

    [PostgresFact]
    public async Task RestAndMcpConfineTheSameKeyToItsTeamAndRemoveItWithMembership()
    {
        using var app = App("private");
        var (alice, aliceId, _) = await SignIn(app, "alice");
        var (bob, _, _) = await SignIn(app, "bob");
        var person = new Actor(aliceId, "alice", false, new HashSet<string>());
        var research = await social.CreateWorkspace(person, new("Research", "research"));
        var other = await social.CreateWorkspace(person, new("Another team", "another-team"));
        var hidden = await social.CreatePost(person, new(other.ExternalId, "Private other content", Audience: "team"), null);
        var chart = await social.Send(new UploadMediaCommand(person, Png(), "Account upload", null));
        Assert.Equal(HttpStatusCode.NotFound, (await bob.PostAsJsonAsync("/api/workspaces/research/api-keys", new { name = "Writer" })).StatusCode);
        var (id, secret) = await MakeKey(alice, "research", "post");
        using var http = Bearer(app, secret);
        var me = await Body(await http.GetAsync("/api/me"));
        Assert.Equal(research.Id, Assert.Single(me.GetProperty("workspaces").EnumerateArray()).GetProperty("id").GetGuid());
        var spaces = await Body(await http.GetAsync("/api/workspaces"));
        Assert.Equal(research.Id, Assert.Single(spaces.EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/api/notifications")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/api/posts/{hidden.Id}")).StatusCode);
        var post = new { authorId = research.ExternalId, body = "Bound team post", audience = "team" };
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsJsonAsync("/api/posts", post with { authorId = other.ExternalId })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.PostAsJsonAsync("/api/posts", post with { authorId = aliceId })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.PostAsJsonAsync("/api/posts", new
        {
            authorId = research.ExternalId, body = "Do not attach", mediaIds = new[] { chart.Id },
        })).StatusCode);
        var published = await http.PostAsJsonAsync("/api/posts", post);
        Assert.Equal(HttpStatusCode.Created, published.StatusCode);
        var postId = (await Body(published)).GetProperty("id").GetGuid();
        var feed = await http.GetStringAsync("/api/feed?feed=discover");
        Assert.Contains(post.body, feed);
        Assert.DoesNotContain(hidden.Id.ToString(), feed);

        await using var client = await TestApps.ConnectMcp(http);
        var context = Text(await client.CallToolAsync("get_me", new Dictionary<string, object?>()));
        Assert.Contains(research.Id.ToString(), context);
        Assert.DoesNotContain(other.Id.ToString(), context);
        Assert.True((await client.CallToolAsync("read_post", new Dictionary<string, object?> { ["id"] = hidden.Id.ToString() })).IsError);
        async Task<CallToolResult> Publish(string authorId) => await client.CallToolAsync("create_post", new Dictionary<string, object?>
        {
            ["authorId"] = authorId.ToString(), ["body"] = "Via MCP", ["idempotencyKey"] = Guid.NewGuid().ToString(), ["audience"] = "team",
            ["replyToId"] = postId.ToString(),
        });
        Assert.True((await Publish(other.ExternalId)).IsError);
        Assert.NotEqual(true, (await Publish(research.ExternalId)).IsError);
        accounts.SetRole(research.ExternalId, "alice", "Viewer");
        var writer = await alice.PostAsJsonAsync("/api/workspaces/research/api-keys", new { name = "Writer", scopes = new[] { "read", "post" } });
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "scope-not-allowed"), (writer.StatusCode, await ProblemType(writer)));
        Assert.Equal(HttpStatusCode.Forbidden, (await http.PostAsJsonAsync("/api/posts", post)).StatusCode);
        Assert.True((await Publish(research.ExternalId)).IsError);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"/api/posts/{postId}")).StatusCode);

        // The key goes with the membership, and doesn't come back with it.
        // A sign-in token says when it was made in whole seconds, and only a later one counts against a key.
        await db.ApiKeys.Where(k => k.Id == id).ExecuteUpdateAsync(set => set.SetProperty(k => k.CreatedAt, k => k.CreatedAt.AddSeconds(-1)));
        accounts.SetRole(research.ExternalId, "alice", null);
        Assert.Equal(HttpStatusCode.NotFound, (await alice.GetAsync($"/api/workspaces/{research.Slug}")).StatusCode);
        Assert.False(await db.ApiKeys.AnyAsync(t => t.Id == id));
        accounts.SetRole(research.ExternalId, "alice", "Owner");
        Assert.Equal(HttpStatusCode.OK, (await alice.GetAsync($"/api/workspaces/{research.Slug}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/list" })).StatusCode);
    }

    // Owners and Admins see everyone's keys for the team, by name, and may revoke them. A member has their own.
    [PostgresFact]
    public async Task ManagersSeeAndRevokeEveryMembersKeysForTheirTeamOnly()
    {
        using var app = App();
        var (alice, aliceId, _) = await SignIn(app, "alice");
        var (bob, _, _) = await SignIn(app, "bob");
        var team = await social.CreateWorkspace(new(aliceId, "alice", false, new HashSet<string>()), new("Research", "research"));
        accounts.SetRole(team.ExternalId, "bob", "Member");
        var (first, secret) = await MakeKey(bob, "research", "post");
        var (second, _) = await MakeKey(alice, "research");
        var (elsewhere, _) = await MakeKey(bob, "bob");
        async Task<List<(Guid Id, string? Owner)>> Listed(HttpClient person, string workspace = "research") =>
            [.. (await Body(await person.GetAsync($"/api/workspaces/{workspace}/api-keys"))).GetProperty("items").EnumerateArray()
                .Select(k => (k.GetProperty("id").GetGuid(), k.GetProperty("owner").GetString()))];

        Assert.Equal([(second, "@alice"), (first, "@bob")], await Listed(alice));
        Assert.Equal([(first, null)], await Listed(bob));
        Assert.Equal([(elsewhere, null)], await Listed(bob, "bob"));
        Assert.Equal(HttpStatusCode.NotFound, (await bob.DeleteAsync($"/api/workspaces/research/api-keys/{second}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice.DeleteAsync($"/api/workspaces/research/api-keys/{elsewhere}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await alice.DeleteAsync($"/api/workspaces/research/api-keys/{first}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.BearerClient(secret).GetAsync("/api/me")).StatusCode);
    }

    [PostgresFact]
    public async Task NobodyMakesAKeyForATeamThatAModeratorHid()
    {
        using var app = App();
        var (alice, aliceId, _) = await SignIn(app, "alice");
        var team = await social.CreateWorkspace(new(aliceId, "alice", false, new HashSet<string>()), new("Research", "research"));
        var (id, _) = await MakeKey(alice, "research");
        await db.Profiles.Where(p => p.Id == team.ExternalId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Hidden, true));
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.PostAsJsonAsync("/api/workspaces/research/api-keys", new { name = "Another" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await alice.DeleteAsync($"/api/workspaces/research/api-keys/{id}")).StatusCode);
    }
}
