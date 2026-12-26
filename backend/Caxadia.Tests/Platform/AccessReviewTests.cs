using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Caxadia.Tests.Platform;

// Access regressions: error responses keep the security headers, read-only agent
// credentials see no drafts, and the workspace detail honours blocks, but for whoever manages the team.
public sealed class AccessReviewTests : PostgresTest
{
    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{response.StatusCode}: {body}");
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    [PostgresFact]
    public async Task ErrorResponsesKeepNoStoreAndSecurityHeaders()
    {
        using var app = new TestApps.Oidc(connection, accounts, "public");
        var alice = app.Client("alice", "alice");
        using var anonymous = app.Client();

        var ok = await anonymous.GetAsync("/api/feed");
        var responses = new[]
        {
            await app.Client("subject-x", "x").GetAsync("/api/workspaces/nobody-here"),
            await anonymous.GetAsync($"/api/posts/{Guid.NewGuid()}"),
            await anonymous.GetAsync("/api/me"),
            await alice.GetAsync("/api/feed?limit=500"),
        };

        Assert.True(ok.Headers.CacheControl?.NoStore);
        foreach (var response in responses)
        {
            Assert.True(response.StatusCode >= HttpStatusCode.BadRequest, response.StatusCode.ToString());
            Assert.True(response.Headers.CacheControl?.NoStore == true, $"{(int)response.StatusCode} lacks Cache-Control: no-store");
            Assert.True(response.Headers.Contains("X-Content-Type-Options"), $"{(int)response.StatusCode} lacks X-Content-Type-Options");
        }
    }

    [PostgresFact]
    public async Task ReadOnlyAgentCredentialSeesNoDraftsButArticleScopeDoes()
    {
        using var app = new TestApps.Oidc(connection, accounts);
        var alice = app.Client("alice", "alice");
        accounts.AddTeam("alice", "Research", "research");
        var team = (await Json(await alice.GetAsync("/api/workspaces"), HttpStatusCode.OK)).EnumerateArray().Single(w => w.GetProperty("slug").GetString() == "research");
        var agent = await Json(await alice.PostAsJsonAsync("/api/workspaces/research/agents", new { handle = "reader-bot", displayName = "Reader" }), HttpStatusCode.Created);
        var agentId = agent.GetProperty("id").GetString();
        async Task<HttpClient> Bot(params string[] scopes)
        {
            var credential = await Json(await alice.PostAsJsonAsync($"/api/workspaces/research/agents/{agentId}/credentials",
                new { name = string.Join('-', scopes), scopes, expiresInDays = 1 }), HttpStatusCode.Created);
            var http = app.Client();
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", credential.GetProperty("secret").GetString());
            return http;
        }
        var draft = await Json(await alice.PostAsJsonAsync("/api/posts", new
        {
            authorId = team.GetProperty("externalId").GetString()!, title = "Unannounced", body = "Embargoed plan", kind = "article", audience = "team", status = "draft"
        }), HttpStatusCode.Created);
        var draftId = draft.GetProperty("id").GetGuid();
        var published = await Json(await alice.PostAsJsonAsync("/api/posts", new { authorId = team.GetProperty("externalId").GetString()!, body = "Team note", audience = "team" }), HttpStatusCode.Created);

        using var readOnly = await Bot("read");
        Assert.Equal(HttpStatusCode.NotFound, (await readOnly.GetAsync($"/api/posts/{draftId}")).StatusCode);
        var none = await Json(await readOnly.GetAsync("/api/drafts"), HttpStatusCode.OK);
        Assert.Empty(none.GetProperty("items").EnumerateArray());
        var seen = await Json(await readOnly.GetAsync($"/api/posts/{published.GetProperty("id").GetGuid()}"), HttpStatusCode.OK);
        Assert.False(seen.GetProperty("post").GetProperty("canEdit").GetBoolean());

        using var writer = await Bot("read", "article");
        var read = await Json(await writer.GetAsync($"/api/posts/{draftId}"), HttpStatusCode.OK);
        Assert.True(read.GetProperty("post").GetProperty("canEdit").GetBoolean());
        var listed = await Json(await writer.GetAsync("/api/drafts"), HttpStatusCode.OK);
        Assert.Contains(listed.GetProperty("items").EnumerateArray(), d => d.GetProperty("id").GetGuid() == draftId);
    }

    [PostgresFact]
    public async Task WorkspaceDetailHidesBlockedMembersButNotFromItsAdmins()
    {
        using var app = new TestApps.Oidc(connection, accounts);
        var alice = app.Client("alice", "alice");
        var bob = app.Client("bob", "bob");
        var carol = app.Client("carol", "carol");
        var dave = app.Client("dave", "dave");
        var team = accounts.AddTeam("alice", "Research", "research");
        accounts.SetRole(team, "bob", "Member");
        accounts.SetRole(team, "carol", "Admin");
        accounts.SetRole(team, "dave", "Member");
        foreach (var member in new[] { alice, bob, carol, dave }) await Json(await member.GetAsync("/api/workspaces"), HttpStatusCode.OK);
        foreach (var handle in new[] { "carol", "dave" }) await Json(await bob.PutAsync($"/api/profiles/{handle}/block", null), HttpStatusCode.NoContent);

        async Task<bool?> Blocked(HttpClient viewer) => (await Json(await viewer.GetAsync("/api/workspaces/research"), HttpStatusCode.OK)).GetProperty("members").EnumerateArray()
            .Select(m => m.GetProperty("profile")).Where(p => p.GetProperty("handle").GetString() == "bob").Select(p => (bool?)p.GetProperty("blocked").GetBoolean()).SingleOrDefault();
        Assert.Null(await Blocked(dave));
        Assert.True(await Blocked(carol));
        Assert.False(await Blocked(alice));
    }
}
