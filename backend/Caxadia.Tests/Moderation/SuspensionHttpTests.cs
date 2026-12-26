using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Caxadia.Application;
using Caxadia.Application.Media;
using Caxadia.Application.Profiles;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using static Caxadia.Tests.Media.TestImages;

namespace Caxadia.Tests.Moderation;

// What only HTTP shows: what a suspended human may still do, suspended agents' credentials, MCP reads and the media route.
public sealed partial class SuspensionHttpTests : PostgresTest
{
    private TestApps.Oidc App(string visibility = "private") => new(connection, accounts, visibility);

    // Signs a human in once (creating the profile) and returns its client and profile id.
    private static async Task<(HttpClient Http, string Id, string Handle)> SignIn(TestApps.Oidc app, string subject)
    {
        var http = app.Client(subject, subject);
        var me = await http.GetFromJsonAsync<JsonElement>("/api/me");
        var profile = me.GetProperty("profile");
        return (http, profile.GetProperty("id").GetString()!, profile.GetProperty("handle").GetString()!);
    }

    private async Task SetSuspended(string profileId, bool suspended)
    {
        await db.Profiles.Where(p => p.Id == profileId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Hidden, suspended));
        db.ChangeTracker.Clear();
    }

    private static async Task<string?> ProblemType(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("type", out var type) ? type.GetString() : null;

    private static Task<HttpResponseMessage> Json(HttpClient http, string method, string path, object body) =>
        http.SendAsync(new HttpRequestMessage(new HttpMethod(method), path) { Content = JsonContent.Create(body) });

    [PostgresFact]
    public async Task ASuspendedHumanReadsAndEveryWriteIs403SuspendedExceptTheAllowlist()
    {
        using var app = App();
        var (alice, aliceId, _) = await SignIn(app, "alice");
        Assert.Equal(HttpStatusCode.Created, (await Json(alice, "POST", "/api/posts", new { authorId = aliceId, body = "Before the suspension" })).StatusCode);
        await SetSuspended(aliceId, true);

        var routes = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => (Pattern: "/" + (e.RoutePattern.RawText ?? "").TrimStart('/'), Methods: e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"]))
            .Where(e => e.Pattern.StartsWith("/api/", StringComparison.Ordinal))
            .SelectMany(e => e.Methods.Where(m => m is not ("GET" or "HEAD")).Select(m => (e.Pattern, Method: m)))
            .ToList();
        Assert.True(routes.Count > 30, $"Expected the API's write routes, found {routes.Count}.");
        foreach (var (pattern, method) in routes)
        {
            var path = Regex.Replace(Regex.Replace(pattern, "\\{[^}]+:int\\}", "1"), "\\{[^}]+\\}", Guid.NewGuid().ToString());
            using var request = new HttpRequestMessage(new HttpMethod(method), path) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            var response = await alice.SendAsync(request);
            if (pattern is "/api/me/exports" or "/api/bug-reports" && method == "POST" ||
                pattern == "/api/settings/{key}" && method == "PUT" ||   // their own theme and the like
                pattern == "/api/workspaces/{slug}/api-keys/{id:guid}" && method == "DELETE")   // revoking a key
                Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
            else
            {
                Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{method} {pattern} answered {(int)response.StatusCode} to a suspended human.");
                Assert.Equal("suspended", await ProblemType(response));
            }
        }
        // Reads still work: the profile with its state, the feed with their own post.
        var me = await alice.GetFromJsonAsync<JsonElement>("/api/me");
        Assert.True(me.GetProperty("profile").GetProperty("suspended").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await alice.GetAsync($"/api/feed?author={aliceId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await alice.GetAsync("/api/notifications")).StatusCode);

        await SetSuspended(aliceId, false);
        Assert.Equal(HttpStatusCode.Created, (await Json(alice, "POST", "/api/posts", new { authorId = aliceId, body = "After the suspension" })).StatusCode);
    }

    // A suspended human may revoke an API key, through the allowlist's one wildcard line
    // `DELETE /api/workspaces/*/api-keys/*`: creating a token,
    // the collection, an empty or extra segment, and any other method stay 403 `suspended`.
    [PostgresFact]
    public async Task ASuspendedHumanRevokesATokenAndTheWildcardAllowsNothingElse()
    {
        using var app = App();
        var (alice, aliceId, _) = await SignIn(app, "alice");
        var (tokenId, token) = await MakeKey(alice, "alice", "post");
        const string Keys = "/api/workspaces/alice/api-keys";
        await SetSuspended(aliceId, true);

        foreach (var (method, path) in new[]
        {
            ("POST", Keys), ("DELETE", "/api/profiles/bob/mute"), ("PATCH", "/api/workspaces/alice"), ("DELETE", $"/api/me/muted-words/{tokenId}"),
        })
        {
            var response = await Json(alice, method, path, new { name = "Another", scopes = new[] { "read" }, expiresInDays = 7 });
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{method} {path} answered {(int)response.StatusCode} to a suspended human.");
            Assert.Equal("suspended", await ProblemType(response));
        }
        Assert.Single((await alice.GetFromJsonAsync<JsonElement>(Keys)).GetProperty("items").EnumerateArray());

        // The wildcard line itself: someone else's or an unknown id is the usual not-found; their own token is revoked.
        Assert.Equal(HttpStatusCode.NotFound, (await alice.DeleteAsync($"{Keys}/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await alice.DeleteAsync($"{Keys}/{tokenId.ToString().ToUpperInvariant()}")).StatusCode);
        Assert.Empty((await alice.GetFromJsonAsync<JsonElement>(Keys)).GetProperty("items").EnumerateArray());
        // The token no longer authenticates (it was refused while the human was suspended anyway, and stays refused after).
        await SetSuspended(aliceId, false);
        using var delegated = app.Client();
        delegated.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await delegated.GetAsync("/api/me")).StatusCode);
    }

    [PostgresFact]
    public async Task SuspendedAgentsAndAgentsOfSuspendedTeamsAreRefusedAndMcpReadsLoseSuspendedAuthors()
    {
        using var app = App("public");
        var (owner, ownerId, _) = await SignIn(app, "owner");
        var (alice, aliceId, _) = await SignIn(app, "alice");
        using var anonymous = app.Client();
        var ownerActor = new Actor(ownerId, "owner", false, new HashSet<string>());
        var team = await social.CreateWorkspace(ownerActor, new("Research", "research"));
        var agent = await social.CreateAgent(ownerActor, team.Slug, new("research-bot", "Research bot"));
        var token = (await social.CreateCredential(ownerActor, team.Slug, agent.Id, new("MCP", ["read", "post"]))).Token;
        using var bot = app.Client();
        bot.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Alice's image post: the bot and an anonymous reader see it, image included.
        var image = await social.Send(new UploadMediaCommand(new Actor(aliceId, "alice", false, new HashSet<string>()), Png(), "Chart", null));
        var post = await (await Json(alice, "POST", "/api/posts", new { authorId = aliceId, body = "Alice's chart", mediaIds = new[] { image.Id } })).Content.ReadFromJsonAsync<JsonElement>();
        var postId = post.GetProperty("id").GetGuid();
        var urls = app.Services.GetRequiredService<MediaUrls>();
        var botActor = (await social.AuthenticateAgent(token))!;
        var botUrl = urls.For(image.Id, botActor);
        var aliceUrl = urls.For(image.Id, new Actor(aliceId, null, false, new HashSet<string>()));
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(botUrl)).StatusCode);

        await using (var client = await TestApps.ConnectMcp(bot))
        {
            Assert.Contains(postId.ToString(), Text(await client.CallToolAsync("read_feed", new Dictionary<string, object?>())));
            await SetSuspended(aliceId, true);
            Assert.DoesNotContain(postId.ToString(), Text(await client.CallToolAsync("read_feed", new Dictionary<string, object?>())));
            Assert.DoesNotContain("Alice", Text(await client.CallToolAsync("search_profiles", new Dictionary<string, object?> { ["query"] = "alice" })));
            Assert.True((await client.CallToolAsync("read_post", new Dictionary<string, object?> { ["id"] = postId.ToString() })).IsError);
        }
        // The image is the standard not-found for everyone else, and still hers.
        var unknown = await NotFound(await anonymous.GetAsync(urls.For(Guid.NewGuid(), botActor)));
        Assert.Equal(unknown, await NotFound(await anonymous.GetAsync(botUrl)));
        Assert.Equal(unknown, await NotFound(await anonymous.GetAsync(MediaUrls.Unsigned(image.Id))));
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(aliceUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync($"/api/posts/{postId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync("/api/profiles/alice")).StatusCode);
        await SetSuspended(aliceId, false);

        // Suspending the agent, then its team, refuses its credential like a revoked one, and its signed URLs with it.
        Assert.Equal(HttpStatusCode.OK, (await bot.GetAsync("/api/me")).StatusCode);
        foreach (var suspended in new[] { agent.Id, team.ExternalId })
        {
            await SetSuspended(suspended, true);
            Assert.Equal(HttpStatusCode.Unauthorized, (await bot.GetAsync("/api/me")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await bot.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/list" })).StatusCode);
            Assert.Equal(unknown, await NotFound(await anonymous.GetAsync(botUrl)));
            await SetSuspended(suspended, false);
            Assert.Equal(HttpStatusCode.OK, (await bot.GetAsync("/api/me")).StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(botUrl)).StatusCode);
        _ = owner;
    }

    private static string Text(ModelContextProtocol.Protocol.CallToolResult result) =>
        string.Join("", result.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(c => c.Text));

    // The 404 body without its per-request trace id.
    private static async Task<string> NotFound(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        return TraceId().Replace(await response.Content.ReadAsStringAsync(), "");
    }

    [GeneratedRegex(",?\"traceId\":\"[^\"]*\"")]
    private static partial Regex TraceId();
}
