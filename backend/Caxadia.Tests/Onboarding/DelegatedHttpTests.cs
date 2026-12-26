using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Caxadia.Application;
using Caxadia.Application.Media;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using static Caxadia.Tests.Media.TestImages;

namespace Caxadia.Tests.Onboarding;

// An API key over HTTP and MCP: Bearer caxk_ routes to its own scheme; the official C# MCP
// client works with it within its scopes; revocation, expiry, suspension and deletion end it on the next request; and
// the media URLs it is given are bound to it (c=) and die with it.
public sealed class DelegatedHttpTests : OnboardingTest
{
    private static string Text(CallToolResult result) => string.Join("", result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    [PostgresFact]
    public async Task TheOfficialMcpClientWorksWithAnApiKeyWithinItsScopesUntilRevoked()
    {
        using var app = App("private");
        var (alice, aliceId, _) = await SignIn(app, "alice");
        var (id, secret) = await MakeKey(alice, "alice", "drafts");
        using var http = Bearer(app, secret);

        await using (var client = await TestApps.ConnectMcp(http))
        {
            var tools = await client.ListToolsAsync();
            Assert.Contains(tools, t => t.Name == "create_post");
            // It is alice.
            Assert.Contains(aliceId.ToString(), Text(await client.CallToolAsync("get_me", new Dictionary<string, object?>())));
            // A draft article is fine; publishing one, or a short post, is refused and nothing is stored.
            var draft = await client.CallToolAsync("create_post", new Dictionary<string, object?>
            {
                ["authorId"] = aliceId.ToString(), ["body"] = "Drafted by my client", ["title"] = "Notes", ["kind"] = "article", ["status"] = "draft", ["idempotencyKey"] = Guid.NewGuid().ToString(),
            });
            Assert.NotEqual(true, draft.IsError);
            var published = await client.CallToolAsync("create_post", new Dictionary<string, object?>
            {
                ["authorId"] = aliceId.ToString(), ["body"] = "Published by my client", ["title"] = "Live", ["kind"] = "article", ["idempotencyKey"] = Guid.NewGuid().ToString(),
            });
            Assert.True(published.IsError);
            Assert.Contains("drafts scope", Text(published));
            var shortPost = await client.CallToolAsync("create_post", new Dictionary<string, object?> { ["authorId"] = aliceId.ToString(), ["body"] = "Short", ["idempotencyKey"] = Guid.NewGuid().ToString() });
            Assert.True(shortPost.IsError);
        }
        var posts = await db.Posts.AsNoTracking().Where(p => p.AuthorId == aliceId).ToListAsync();
        var stored = Assert.Single(posts);
        Assert.Equal(("Drafted by my client", "draft"), (stored.Body, stored.Status));
        // The audit trail names alice, who the token acts for.
        Assert.Contains(await db.Audit.AsNoTracking().ToListAsync(), a => a.Action == "post.create" && a.ActorId == aliceId && a.Target == stored.Id.ToString());

        // Revoked: /mcp and /api both answer 401 on the next request.
        Assert.Equal(HttpStatusCode.NoContent, (await alice.DeleteAsync($"/api/workspaces/alice/api-keys/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/list" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/me")).StatusCode);
    }

    [PostgresFact]
    public async Task ASuspendedDeletedOrExpiredOwnersTokenIsRefused()
    {
        using var app = App("private");
        var (alice, aliceId, _) = await SignIn(app, "alice");
        using var http = Bearer(app, (await MakeKey(alice, "alice", "post")).Secret);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/me")).StatusCode);

        async Task Toggle(Func<Task> off, Func<Task> on, HttpStatusCode refused = HttpStatusCode.Unauthorized)
        {
            await off();
            Assert.Equal(refused, (await http.GetAsync("/api/me")).StatusCode);
            Assert.Equal(refused, (await http.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/list" })).StatusCode);
            await on();
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/me")).StatusCode);
        }
        await Toggle(() => db.Profiles.Where(p => p.Id == aliceId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Hidden, true)),
            () => db.Profiles.Where(p => p.Id == aliceId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Hidden, false)));
        await Toggle(() => DeletionPending("alice"), () => db.DeletedAccounts.ExecuteDeleteAsync(), HttpStatusCode.Forbidden);
        await Toggle(() => db.ApiKeys.ExecuteUpdateAsync(s => s.SetProperty(t => t.ExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1))),
            () => db.ApiKeys.ExecuteUpdateAsync(s => s.SetProperty(t => t.ExpiresAt, DateTimeOffset.UtcNow.AddDays(1))));
    }

    [PostgresFact]
    public async Task AnOidcTokenCarryingDelegatedClaimsIsOnlyItsOwnHuman()
    {
        using var app = App("private");
        var (_, aliceId, _) = await SignIn(app, "alice");
        var (mallory, _, _) = await SignIn(app, "mallory");
        var (_, secret) = await MakeKey(mallory, "mallory", "post");
        // A JWT can't choose its scheme: claims naming alice's profile, a credential and scopes are just claims.
        using var forged = app.Client("mallory", "Mallory",
            ("actor_kind", "delegated"), ("profile_id", aliceId.ToString()), ("credential_id", Guid.NewGuid().ToString()), ("scope", "post"));
        var me = await Body(await forged.GetAsync("/api/me"));
        Assert.NotEqual(aliceId, me.GetProperty("profile").GetProperty("id").GetString()!);
        // Unlike a token, it is mallory signed in to the app: human-only routes work.
        Assert.Equal(HttpStatusCode.OK, (await forged.GetAsync("/api/workspaces/mallory/api-keys")).StatusCode);
        // And "Bearer caxk_" is never handed to the OIDC handler: an invalid one is 401, not a JWT error or a human.
        using var broken = Bearer(app, secret[..^2] + "zz");
        Assert.Equal(HttpStatusCode.Unauthorized, (await broken.GetAsync("/api/me")).StatusCode);
    }

    [PostgresFact]
    public async Task MediaUrlsGivenToADelegatedTokenAreBoundToItAndDieWithIt()
    {
        using var app = App("private");
        var (alice, aliceId, _) = await SignIn(app, "alice");
        var aliceActor = new Actor(aliceId, "alice", false, new HashSet<string>());
        var team = await social.CreateWorkspace(aliceActor, new("Research", "research"));
        var image = await social.Send(new UploadMediaCommand(aliceActor, Png(), "Team chart", null));
        var post = await social.CreatePost(aliceActor, new CreatePost(team.ExternalId, "Team only", Audience: "team") { MediaIds = [image.Id] }, null);
        var tokenId = await MakeKey(alice, "research");
        var (leaked, other) = (tokenId.Secret, await MakeKey(alice, "research"));
        using var http = Bearer(app, leaked);
        using var browser = app.Client();

        // The URL the token is given carries its id, and works.
        var detail = await Body(await http.GetAsync($"/api/posts/{post.Id}"));
        var url = detail.GetProperty("post").GetProperty("media")[0].GetProperty("url").GetString()!;
        var q = System.Web.HttpUtility.ParseQueryString(new Uri(new Uri("http://x"), url).Query);
        Assert.Equal((aliceId, tokenId.Id.ToString("D")), (q["v"], q["c"]));
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(url)).StatusCode);
        // The token's URL with the other token's id swapped in, or the token dropped, is refused; so is a URL naming
        // alice's token for someone else.
        var urls = app.Services.GetRequiredService<MediaUrls>();
        var expires = long.Parse(q["e"]!);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(url.Replace($"c={q["c"]}", $"c={other.Id:D}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(url.Replace($"&c={q["c"]}", ""))).StatusCode);
        var (_, malloryId, _) = await SignIn(app, "mallory");
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(urls.Signed(image.Id, malloryId, tokenId.Id.ToString("D"), expires))).StatusCode);

        // Revoking the token ends the URL at once; alice's own URL (no c) is unaffected.
        Assert.Equal(HttpStatusCode.NoContent, (await alice.DeleteAsync($"/api/workspaces/research/api-keys/{tokenId.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(urls.For(image.Id, aliceActor))).StatusCode);

        // A URL through a live token dies when alice leaves the team's readers (the access is re-checked), and with a
        // suspension of alice.
        using var second = Bearer(app, other.Secret);
        var secondUrl = (await Body(await second.GetAsync($"/api/posts/{post.Id}"))).GetProperty("post").GetProperty("media")[0].GetProperty("url").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(secondUrl)).StatusCode);
        await db.Profiles.Where(p => p.Id == aliceId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Hidden, true));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(secondUrl)).StatusCode);
    }
}
