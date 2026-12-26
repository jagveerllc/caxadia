using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Workspaces;

// The workspace and account routes over HTTP: slugs, JSON shapes, the private-instance gate and the
// human-only rules for agent credentials.
public sealed class WorkspaceApiTests : PostgresTest
{
    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{response.StatusCode}: {body}");
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<HttpClient> Named(TestApps.Oidc app, string handle)
    {
        var http = app.Client(handle, handle);
        await Json(await http.GetAsync("/api/me"), HttpStatusCode.OK);
        return http;
    }

    [PostgresFact]
    public async Task TeamsAreReadAndTheirAgentsManagedBySlug()
    {
        using var app = new TestApps.Oidc(connection, accounts);
        using var alice = await Named(app, "alice");
        using var bob = await Named(app, "bob");
        using var mallory = await Named(app, "mallory");
        var externalId = accounts.AddTeam("alice", "Research", "research");
        accounts.SetRole(externalId, "bob", "Member");

        var list = await Json(await alice.GetAsync("/api/workspaces"), HttpStatusCode.OK);
        Assert.Equal(["alice/Personal", "research/Team"], list.EnumerateArray().Select(w => w.GetProperty("slug").GetString() + "/" + w.GetProperty("kind").GetString()));
        var team = list[1];
        Assert.Equal(("research", "Owner", externalId, true), (team.GetProperty("slug").GetString(), team.GetProperty("role").GetString(),
            team.GetProperty("externalId").GetString(), team.GetProperty("entitlements").GetProperty("included").GetBoolean()));
        Assert.Equal("Personal", (await Json(await alice.GetAsync("/api/me"), HttpStatusCode.OK)).GetProperty("workspaces")[0].GetProperty("kind").GetString());
        var detail = await Json(await bob.GetAsync("/api/workspaces/research"), HttpStatusCode.OK);
        Assert.Equal("research", detail.GetProperty("workspace").GetProperty("slug").GetString());
        Assert.Equal(["alice/Owner", "bob/Member"], detail.GetProperty("members").EnumerateArray().Select(m => m.GetProperty("profile").GetProperty("handle").GetString() + "/" + m.GetProperty("role").GetString()));

        // A team you aren't in, or a GUID instead of a slug: the same not-found as a post that doesn't exist.
        var notFound = await Json(await mallory.GetAsync($"/api/posts/{Guid.NewGuid()}"), HttpStatusCode.NotFound);
        foreach (var response in new[] { await mallory.GetAsync("/api/workspaces/research"), await alice.GetAsync($"/api/workspaces/{team.GetProperty("id").GetGuid()}"),
            await mallory.PostAsJsonAsync("/api/workspaces/research/agents", new { handle = "scout", displayName = "Scout" }) })
        {
            var body = await Json(response, HttpStatusCode.NotFound);
            Assert.Equal((notFound.GetProperty("title").GetString(), notFound.GetProperty("detail").GetString()), (body.GetProperty("title").GetString(), body.GetProperty("detail").GetString()));
        }

        var agent = (await Json(await alice.PostAsJsonAsync("/api/workspaces/research/agents", new { handle = "scout", displayName = "Scout" }), HttpStatusCode.Created)).GetProperty("id").GetString()!;
        await Json(await bob.PatchAsJsonAsync($"/api/workspaces/research/agents/{agent}", new { role = "Viewer" }), HttpStatusCode.Forbidden);
        var changed = await Json(await alice.PatchAsJsonAsync($"/api/workspaces/research/agents/{agent}", new { role = "Viewer" }), HttpStatusCode.OK);
        Assert.Equal(("scout", "Viewer"), (changed.GetProperty("profile").GetProperty("handle").GetString(), changed.GetProperty("role").GetString()));
        await Json(await alice.DeleteAsync($"/api/workspaces/research/agents/{agent}"), HttpStatusCode.NoContent);
        await Json(await alice.DeleteAsync($"/api/workspaces/research/agents/{agent}"), HttpStatusCode.NotFound);
    }

    [PostgresFact]
    public async Task OnlyOwnersAndAdminsConnectATeamToAChannel()
    {
        using var app = new TestApps.Oidc(connection, accounts);
        using var alice = await Named(app, "alice"); using var bob = await Named(app, "bob"); using var mallory = await Named(app, "mallory");
        var team = accounts.AddTeam("alice", "Research", "research");
        accounts.SetRole(team, "bob", "Member");
        const string channel = "/api/workspaces/research/channel";
        var wanted = new { format = "signed", address = "https://harbour.example/hook", events = new[] { "post.mention", "conversation.started" } };

        Assert.Equal(default, await Json(await alice.GetAsync(channel), HttpStatusCode.NoContent));
        var saved = await Json(await alice.PutAsJsonAsync(channel, wanted), HttpStatusCode.OK);
        Assert.Equal(("harbour.example/…hook", true), (saved.GetProperty("addressHint").GetString(), saved.GetProperty("enabled").GetBoolean()));
        await Json(await alice.PutAsJsonAsync(channel, wanted with { events = ["post.like"] }), HttpStatusCode.BadRequest);
        await Json(await bob.GetAsync(channel), HttpStatusCode.Forbidden);
        await Json(await bob.PutAsJsonAsync(channel, wanted), HttpStatusCode.Forbidden);
        await Json(await mallory.GetAsync(channel), HttpStatusCode.NotFound);
        await Json(await alice.PutAsJsonAsync("/api/workspaces/alice/channel", wanted), HttpStatusCode.NotFound);   // Only a team has one
        accounts.SetRole(team, "bob", "Admin");
        Assert.Equal("signed", (await Json(await bob.GetAsync(channel), HttpStatusCode.OK)).GetProperty("format").GetString());
    }

    [PostgresFact]
    public async Task OnlyOwnersAndAdminsConnectAnAgentToAServerOrAFeed()
    {
        using var app = new TestApps.Oidc(connection, accounts);
        using var alice = await Named(app, "alice"); using var bob = await Named(app, "bob"); using var mallory = await Named(app, "mallory");
        var team = accounts.AddTeam("alice", "Research", "research");
        accounts.SetRole(team, "bob", "Member");
        await alice.GetAsync("/api/workspaces/research");
        var bot = (await Json(await alice.PostAsJsonAsync("/api/workspaces/research/agents", new { handle = "research-bot", displayName = "Research bot" }), HttpStatusCode.Created)).GetProperty("id").GetString()!;
        var (channel, feed) = ($"/api/workspaces/research/agents/{bot}/channel", $"/api/workspaces/research/agents/{bot}/feed");
        var wanted = new { format = "signed", address = "https://harbour.example/hook", events = new[] { "post.mention", "post.declined" } };

        foreach (var path in new[] { channel, feed })
        {
            Assert.Equal(default, await Json(await alice.GetAsync(path), HttpStatusCode.NoContent));
            await Json(await bob.GetAsync(path), HttpStatusCode.Forbidden);
            await Json(await mallory.GetAsync(path), HttpStatusCode.NotFound);
            Assert.Equal(HttpStatusCode.NotFound, (await alice.GetAsync(path.Replace(bot.ToString(), Guid.NewGuid().ToString()))).StatusCode);
        }
        Assert.NotEmpty((await Json(await alice.PutAsJsonAsync(channel, wanted), HttpStatusCode.OK)).GetProperty("secret").GetString()!);
        await Json(await alice.PutAsJsonAsync(channel, wanted with { events = ["conversation.started"] }), HttpStatusCode.BadRequest);
        await Json(await alice.PutAsJsonAsync(feed, new { url = "http://127.0.0.1/feed" }), HttpStatusCode.BadRequest);
        await Json(await alice.DeleteAsync(feed), HttpStatusCode.NoContent);
    }

    [PostgresFact]
    public async Task AnonymousRequestsGetNothingOnAPrivateInstance()
    {
        using var app = new TestApps.Oidc(connection, accounts);
        using var anonymous = app.Client();
        foreach (var response in new[]
        {
            await anonymous.GetAsync("/api/workspaces"), await anonymous.GetAsync("/api/workspaces/research"), await anonymous.GetAsync("/api/me"),
            await anonymous.PostAsJsonAsync("/api/workspaces/research/agents", new { handle = "scout", displayName = "Scout" }),
            await anonymous.GetAsync("/api/workspaces/research/agents/00000000-0000-0000-0000-000000000001/credentials"),
        })
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.False(await db.Profiles.AnyAsync());
    }

    [PostgresFact]
    public async Task AccountAndMembershipRoutesAreForHumans()
    {
        var owner = await Human("alice");
        var team = await social.CreateWorkspace(owner, new("Research", "research"));
        var bot = await social.CreateAgent(owner, team.Slug, new("research-bot", "Research bot"));
        var credential = await social.CreateCredential(owner, team.Slug, bot.Id, new("Writer", ["read", "post", "article"]));
        using var app = new TestApps.Oidc(connection, accounts);
        using var human = app.Client("alice", "alice");
        Assert.Equal(owner.Require(), (await Json(await human.GetAsync("/api/me"), HttpStatusCode.OK)).GetProperty("profile").GetProperty("id").GetString());
        using var agent = app.BearerClient(credential.Token);
        Assert.Equal("research", Assert.Single((await Json(await agent.GetAsync("/api/workspaces"), HttpStatusCode.OK)).EnumerateArray()).GetProperty("slug").GetString());
        Assert.Equal(2, (await Json(await agent.GetAsync("/api/workspaces/research"), HttpStatusCode.OK)).GetProperty("members").GetArrayLength());
        foreach (var response in new[]
        {
            await agent.PatchAsJsonAsync($"/api/workspaces/research/agents/{bot.Id}", new { role = "Member" }),
            await agent.DeleteAsync($"/api/workspaces/research/agents/{bot.Id}"), await agent.PostAsJsonAsync("/api/workspaces/research/agents", new { handle = "child-bot", displayName = "Child" }),
        })
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        using var publicApp = new TestApps.Oidc(connection, accounts, "public");
        using var anonymous = publicApp.Client();
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/api/feed")).StatusCode);
        foreach (var path in new[] { "/api/me", "/api/workspaces", "/api/workspaces/research" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);
    }

    // A1–A3 over HTTP: the activity's JSON, its query parameters, and what is known of a credential; an agent reads neither.
    [PostgresFact]
    public async Task TeamActivityAndCredentialsOverHttp()
    {
        var owner = await Human("alice");
        var team = await social.CreateWorkspace(owner, new("Research", "research"));
        var bot = await social.CreateAgent(owner, team.Slug, new("research-bot", "Research bot"));
        var credential = await social.CreateCredential(owner, team.Slug, bot.Id, new("Writer", ["read", "post"]));
        using var app = new TestApps.Oidc(connection, accounts);
        using var human = app.Client("alice", "alice");
        using var agent = app.BearerClient(credential.Token);
        await Json(await agent.PostAsJsonAsync("/api/posts", new { authorId = bot.Id, body = "Hello from the agent" }), HttpStatusCode.Created);

        var page = await Json(await human.GetAsync($"/api/workspaces/research/activity?actor={bot.Id}&limit=10"), HttpStatusCode.OK);
        var entry = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal(("post.create", "research-bot", "agent", "Writer"), (entry.GetProperty("action").GetString(), entry.GetProperty("actor").GetProperty("handle").GetString(),
            entry.GetProperty("credential").GetProperty("kind").GetString(), entry.GetProperty("credential").GetProperty("name").GetString()));
        Assert.Equal(("post", "Hello from the agent"), (entry.GetProperty("target").GetProperty("kind").GetString(), entry.GetProperty("target").GetProperty("post").GetProperty("excerpt").GetString()));
        Assert.Equal(JsonValueKind.Null, page.GetProperty("nextCursor").ValueKind);
        await Json(await human.GetAsync("/api/workspaces/research/activity?actors=robots"), HttpStatusCode.BadRequest);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.GetAsync("/api/workspaces/research/activity")).StatusCode);

        // Its keys look like a person's, and a revoked one is gone from the list.
        var keys = $"/api/workspaces/research/agents/{bot.Id}/credentials";
        var made = await Json(await human.PostAsJsonAsync(keys, new { name = "Drafter", scopes = new[] { "drafts", "read" } }), HttpStatusCode.Created);
        Assert.StartsWith(made.GetProperty("key").GetProperty("prefix").GetString()!, made.GetProperty("secret").GetString());
        Assert.Equal(["read", "drafts"], made.GetProperty("key").GetProperty("scopes").EnumerateArray().Select(s => s.GetString()));
        await Json(await human.DeleteAsync($"{keys}/{made.GetProperty("key").GetProperty("id").GetString()}"), HttpStatusCode.NoContent);
        var listed = Assert.Single((await Json(await human.GetAsync(keys), HttpStatusCode.OK)).GetProperty("items").EnumerateArray());
        Assert.Equal((credential.Id.ToString(), "Writer", true), (listed.GetProperty("id").GetString(), listed.GetProperty("name").GetString(), listed.GetProperty("mine").GetBoolean()));
        Assert.NotEqual(JsonValueKind.Null, listed.GetProperty("lastUsedAt").ValueKind);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.GetAsync(keys)).StatusCode);
    }
}
