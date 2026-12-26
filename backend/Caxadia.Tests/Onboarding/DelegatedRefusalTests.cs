using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Caxadia.Tests.Onboarding;

// Every human-only operation refuses an API key: team administration, credentials and keys, reports, Chat and account
// settings. The key here belongs to a team's Owner and has every scope, so each 403 is the key itself and not a missing
// role; the body says so. Every /api route is classified below: a new one must be added to one list or the other.
public sealed class DelegatedRefusalTests : OnboardingTest
{
    private const string TokenRefusal = "Only a person can do this. Sign in to the app.";

    // API key routes must honor the selected workspace. The rest is open to everyone: the configuration, the web app's
    // manifest, and images, whose signed addresses are their own permission.
    private static readonly string[] DelegatedRoutes =
    [
        "GET /api/me", "GET /api/profiles", "GET /api/profiles/{handle}/details", "GET /api/workspaces",
        "GET /api/feed", "GET /api/drafts", "POST /api/posts",
        "GET /api/posts/{id:guid}", "PATCH /api/posts/{id:guid}", "GET /api/posts/{id:guid}/replies",
        "GET /api/spaces", "GET /api/spaces/{slug}",
        "GET /api/config", "GET /api/manifest.webmanifest", "GET /api/media/{id:guid}/content",
    ];

    // These routes additionally allow a team agent, but never a person's API key.
    private static readonly HashSet<string> AgentOnly =
    [
        "GET /api/me/muted", "PUT /api/profiles/{handle}/mute", "DELETE /api/profiles/{handle}/mute",
        "GET /api/posts/{id:guid}/likes", "GET /api/posts/{id:guid}/reposts", "GET /api/posts/{id:guid}/coming",
        "DELETE /api/posts/{id:guid}", "PUT /api/posts/{id:guid}/like", "DELETE /api/posts/{id:guid}/like",
        "PUT /api/posts/{id:guid}/repost", "DELETE /api/posts/{id:guid}/repost",
        "PUT /api/posts/{id:guid}/bookmark", "DELETE /api/posts/{id:guid}/bookmark",
        "PUT /api/posts/{id:guid}/pin", "DELETE /api/posts/{id:guid}/pin",
        "GET /api/notifications", "GET /api/notifications/count", "POST /api/notifications/read",
        "GET /api/notifications/choices", "PUT /api/notifications/choices/{id}",
        "POST /api/media", "PATCH /api/media/{id:guid}", "GET /api/workspaces/{slug}",
        "GET /api/articles/by-slug/{handle}/{slug}", "GET /api/posts/{id:guid}/revisions",
        "GET /api/posts/{id:guid}/revisions/{number:int}", "POST /api/posts/{id:guid}/revisions/{number:int}/restore",
        "GET /api/tags/trending", "GET /api/me/spaces", "PUT /api/spaces/{slug}/membership",
        "DELETE /api/spaces/{slug}/membership", "GET /api/spaces/{slug}/members"
    ];

    // Key access is denied before request binding, including for operations that agents may use.
    private static readonly (string Method, string Pattern, string? Body)[] Denied =
    [
        ("GET", "/api/profiles/me", null),
        ("GET", "/api/profiles/{handle}", null),
        ("PUT", "/api/profiles/{handle}/follow", null),
        ("DELETE", "/api/profiles/{handle}/follow", null),
        ("PUT", "/api/profiles/{handle}/block", null),
        ("DELETE", "/api/profiles/{handle}/block", null),
        ("PUT", "/api/profiles/{handle}/mute", null),
        ("DELETE", "/api/profiles/{handle}/mute", null),
        ("GET", "/api/profiles/{handle}/followers", null),
        ("GET", "/api/profiles/{handle}/following", null),
        ("GET", "/api/pictures/{picture}", null),   // Open to whoever sends no token
        ("GET", "/api/feed/highlights", null),
        ("GET", "/api/mentions", null),
        ("GET", "/api/me/muted", null),
        ("GET", "/api/posts/{id:guid}/likes", null),
        ("GET", "/api/posts/{id:guid}/reposts", null),
        ("GET", "/api/posts/{id:guid}/coming", null),
        ("DELETE", "/api/posts/{id:guid}", null),
        ("PUT", "/api/posts/{id:guid}/like", null),
        ("DELETE", "/api/posts/{id:guid}/like", null),
        ("PUT", "/api/posts/{id:guid}/repost", null),
        ("DELETE", "/api/posts/{id:guid}/repost", null),
        ("PUT", "/api/posts/{id:guid}/bookmark", null),
        ("DELETE", "/api/posts/{id:guid}/bookmark", null),
        ("PUT", "/api/posts/{id:guid}/pin", null),
        ("DELETE", "/api/posts/{id:guid}/pin", null),
        ("POST", "/api/bug-reports", """{"text":"The feed is empty.","path":"/"}"""),
        ("POST", "/api/reports", """{"kind":"post","id":"{post}","category":"spam"}"""),
        ("GET", "/api/notifications", null),
        ("GET", "/api/notifications/count", null),
        ("POST", "/api/notifications/read", null),
        ("GET", "/api/notifications/choices", null),
        ("PUT", "/api/notifications/choices/{id}", null),
        ("GET", "/api/settings", null),
        ("PUT", "/api/settings/{key}", """{"value":true}"""),
        ("GET", "/api/push", null),
        ("PUT", "/api/push", "{}"),
        ("DELETE", "/api/push", "{}"),
        ("POST", "/api/media", null),
        ("PATCH", "/api/media/{id:guid}", null),
        ("GET", "/api/workspaces/{slug}", null),
        ("GET", "/api/workspaces/{slug}/address", null),
        ("GET", "/api/articles/by-slug/{handle}/{slug}", null),
        ("GET", "/api/posts/{id:guid}/revisions", null),
        ("GET", "/api/posts/{id:guid}/revisions/{number:int}", null),
        ("POST", "/api/posts/{id:guid}/revisions/{number:int}/restore", null),
        ("GET", "/api/tags/trending", null),
        ("POST", "/api/notifications/seen", null),
        // Team administration
        ("PATCH", "/api/workspaces/{slug}", """{"viewersCanReply":true}"""),
        ("PATCH", "/api/workspaces/{slug}/agents/{agentId}", """{"role":"Viewer"}"""),
        ("DELETE", "/api/workspaces/{slug}/agents/{agentId}", null),
        ("GET", "/api/workspaces/{slug}/activity", null),
        ("GET", "/api/workspaces/{slug}/results", null),
        ("GET", "/api/workspaces/{slug}/files/usage", null),
        ("GET", "/api/workspaces/{slug}/api-keys", null),
        ("POST", "/api/workspaces/{slug}/api-keys", """{"name":"Minted"}"""),
        ("DELETE", "/api/workspaces/{slug}/api-keys/{id:guid}", null),
        ("GET", "/api/workspaces/{slug}/channel", null),
        ("PUT", "/api/workspaces/{slug}/channel", """{"format":"signed","address":"https://example.org/hook","events":["post.mention"]}"""),
        ("DELETE", "/api/workspaces/{slug}/channel", null),
        ("POST", "/api/workspaces/{slug}/channel/secret", null),
        ("POST", "/api/workspaces/{slug}/channel/test", null),
        // What a person decides about an agent's posts
        ("GET", "/api/workspaces/{slug}/waiting", null),
        ("POST", "/api/posts/{id:guid}/decline", null),
        ("GET", "/api/posts/{id:guid}/comments", null),
        ("POST", "/api/posts/{id:guid}/comments", """{"body":"Looks good"}"""),
        ("DELETE", "/api/posts/{id:guid}/comments/{commentId:guid}", null),
        ("PUT", "/api/posts/{id:guid}/coming", null),
        ("DELETE", "/api/posts/{id:guid}/coming", null),
        ("POST", "/api/posts/reads", "{\"ids\":[\"{post}\"]}"),
        ("PUT", "/api/posts/{id:guid}/vote", "{\"choice\":0}"),
        // Spaces: agents join and see who is in one, and people look after them
        ("GET", "/api/me/spaces", null),
        ("POST", "/api/spaces", """{"slug":"minted","name":"Minted"}"""),
        ("PATCH", "/api/spaces/{slug}", """{"name":"Minted"}"""),
        ("DELETE", "/api/spaces/{slug}", null),
        ("POST", "/api/spaces/{slug}/restore", null),
        ("POST", "/api/spaces/{slug}/invite", null),
        ("PUT", "/api/spaces/{slug}/membership", "{}"),
        ("DELETE", "/api/spaces/{slug}/membership", null),
        ("GET", "/api/spaces/{slug}/members", null),
        ("PUT", "/api/spaces/{slug}/members/{id}", """{"role":"member"}"""),
        ("DELETE", "/api/spaces/{slug}/members/{id}", null),
        // Agents, credentials and tokens
        ("POST", "/api/workspaces/{slug}/agents", """{"handle":"another-bot","name":"Another bot"}"""),
        ("POST", "/api/workspaces/{slug}/agents/{agentId}/credentials", """{"name":"Minted","scopes":["read","post"],"expiresInDays":30}"""),
        ("GET", "/api/workspaces/{slug}/agents/{agentId}/credentials", null),
        ("DELETE", "/api/workspaces/{slug}/agents/{agentId}/credentials/{credentialId:guid}", null),
        ("GET", "/api/workspaces/{slug}/agents/{agentId}/channel", null),
        ("PUT", "/api/workspaces/{slug}/agents/{agentId}/channel", """{"format":"signed","address":"https://example.org/hook","events":["post.mention"]}"""),
        ("DELETE", "/api/workspaces/{slug}/agents/{agentId}/channel", null),
        ("POST", "/api/workspaces/{slug}/agents/{agentId}/channel/secret", null),
        ("POST", "/api/workspaces/{slug}/agents/{agentId}/channel/test", null),
        ("GET", "/api/workspaces/{slug}/agents/{agentId}/feed", null),
        ("PUT", "/api/workspaces/{slug}/agents/{agentId}/feed", """{"url":"https://example.org/feed"}"""),
        ("DELETE", "/api/workspaces/{slug}/agents/{agentId}/feed", null),
        // Chat
        ("GET", "/api/chat/config", null),
        ("POST", "/api/chat", """{"workspaceId":"{workspace}","message":"Post hello"}"""),
        ("POST", "/api/chat/actions", """{"workspaceId":"{workspace}","token":"forged"}"""),
        ("POST", "/api/chat/actions/dismiss", """{"workspaceId":"{workspace}","token":"forged"}"""),
        ("GET", "/api/chat/conversations", null),
        ("GET", "/api/chat/conversations/{id:guid}", null),
        ("DELETE", "/api/chat/conversations/{id:guid}", null),
        // Account settings and the app's own views
        ("POST", "/api/articles/preview", """{"title":"Draft","body":"Preview me"}"""),
        ("GET", "/api/me/subscriptions", null),
        ("PUT", "/api/profiles/{handle}/subscription", null),
        ("DELETE", "/api/profiles/{handle}/subscription", null),
        ("GET", "/api/me/muted-words", null),
        ("POST", "/api/me/muted-words", """{"value":"spoilers"}"""),
        ("DELETE", "/api/me/muted-words/{id:guid}", null),
        // Exports
        ("POST", "/api/me/exports", null),
        ("GET", "/api/me/exports", null),
        ("GET", "/api/me/exports/{id:guid}/download", null),
        ("POST", "/api/workspaces/{slug}/exports", null),
    ];

    // An Owner's world: a team with a member agent and its credential, an API key and someone else's post. Returns
    // the key's client and the values to fill in.
    private async Task<(HttpClient Delegated, Dictionary<string, string> Values)> World(TestApps.Oidc app)
    {
        var (owner, _, _) = await SignIn(app, "alice");
        var (bob, bobId, _) = await SignIn(app, "bob");
        await SignIn(app, "carol");
        accounts.AddTeam("alice", "Research", "research");
        var team = (await Body(await owner.GetAsync("/api/workspaces/research"))).GetProperty("workspace");
        var agent = await Body(await Send(owner, "POST", "/api/workspaces/research/agents", new { handle = "research-bot", displayName = "Research bot" }));
        var agentId = agent.GetProperty("id").GetString()!;
        var credential = await Body(await Send(owner, "POST", $"/api/workspaces/research/agents/{agentId}/credentials", new { name = "Bot", scopes = new[] { "read", "post" }, expiresInDays = 30 }));
        var (keyId, secret) = await MakeKey(owner, "research", "post", "article", "drafts");
        var post = await Body(await Send(bob, "POST", "/api/posts", new { authorId = bobId, body = "Bob's post" }));
        var delegated = Bearer(app, secret);
        Assert.Equal(HttpStatusCode.OK, (await delegated.GetAsync("/api/me")).StatusCode);
        return (delegated, new()
        {
            ["{slug}"] = "research", ["{agentId}"] = agentId, ["{picture}"] = "a-picture",
            ["{credentialId:guid}"] = credential.GetProperty("key").GetProperty("id").GetString()!,
            ["{workspace}"] = team.GetProperty("id").GetString()!, ["{post}"] = post.GetProperty("id").GetString()!,
            ["token"] = keyId.ToString(), ["agentKey"] = credential.GetProperty("secret").GetString()!,
            ["{handle}"] = "carol", ["{random}"] = Guid.NewGuid().ToString(),
        });
    }

    private static string Fill(string pattern, Dictionary<string, string> values)
    {
        var path = pattern.Replace("{number:int}", "1");
        // Which {id} a route means depends on the route.
        if (path.StartsWith("/api/workspaces/{slug}/api-keys/", StringComparison.Ordinal)) path = path.Replace("{id:guid}", values["token"]);
        path = path.Replace("{id:guid}", values["{random}"]);
        foreach (var (key, value) in values.Where(v => v.Key.StartsWith('{'))) path = path.Replace(key, value);
        return path;
    }

    [PostgresFact]
    public async Task EvenAnOwnersApiKeyCannotActOutsideTheAllowedRoutes()
    {
        using var app = App("private");
        var (delegated, values) = await World(app);
        foreach (var (method, pattern, body) in Denied)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), Fill(pattern, values));
            if (body is not null) request.Content = new StringContent(Fill(body, values), Encoding.UTF8, "application/json");
            using var response = await delegated.SendAsync(request);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{method} {pattern} answered {(int)response.StatusCode} to an API key.");
            Assert.Equal(TokenRefusal, (await Body(response)).GetProperty("detail").GetString());
        }
    }

    [PostgresFact]
    public async Task ATeamAgentCannotUseAnyHumanOnlyRoute()
    {
        using var app = App("private");
        var (_, values) = await World(app);
        var agent = Bearer(app, values["agentKey"]);
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync("/api/me")).StatusCode);
        foreach (var (method, pattern, body) in Denied)
        {
            if (AgentOnly.Contains($"{method} {pattern}")) continue;
            using var request = new HttpRequestMessage(new HttpMethod(method), Fill(pattern, values));
            if (body is not null) request.Content = new StringContent(Fill(body, values), Encoding.UTF8, "application/json");
            using var response = await agent.SendAsync(request);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{method} {pattern} answered {(int)response.StatusCode} to an agent.");
            Assert.Equal(TokenRefusal, (await Body(response)).GetProperty("detail").GetString());
        }
    }

    [PostgresFact]
    public async Task EveryApiRouteIsClassifiedForKeysAndTeamAgents()
    {
        using var app = App("private");
        var routes = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => (Pattern: "/" + (e.RoutePattern.RawText ?? "").Trim('/'), Methods: e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"]))
            .Where(e => e.Pattern.StartsWith("/api/", StringComparison.Ordinal))
            .SelectMany(e => e.Methods.Select(m => $"{m} {e.Pattern}"))
            .ToHashSet();
        var humanOnly = Denied.Select(row => $"{row.Method} {row.Pattern}").ToHashSet();
        Assert.Empty(AgentOnly.Except(humanOnly));
        var agentRoutes = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<Caxadia.Api.Auth.Actors.AgentsOnly>() is not null)
            .SelectMany(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods
                .Select(m => $"{m} /{e.RoutePattern.RawText!.Trim('/')}"));
        Assert.Equal(AgentOnly.Order(), agentRoutes.Order());
        Assert.Empty(DelegatedRoutes.Intersect(humanOnly));
        var unclassified = routes.Except(DelegatedRoutes).Except(humanOnly).Order().ToList();
        Assert.True(unclassified.Count == 0, "Classify these routes for delegated tokens (DelegatedRefusalTests): " + string.Join(", ", unclassified));
        var stale = DelegatedRoutes.Concat(humanOnly).Except(routes).Order().ToList();
        Assert.True(stale.Count == 0, "These classified routes no longer exist: " + string.Join(", ", stale));
    }

    [PostgresFact]
    public async Task AnOwnersApiKeyManagesNothing()
    {
        using var app = App("private");
        var (delegated, _) = await World(app);
        var me = await Body(await delegated.GetAsync("/api/me"));
        var workspace = Assert.Single(me.GetProperty("workspaces").EnumerateArray());
        Assert.False(workspace.GetProperty("canManage").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await delegated.GetAsync("/api/workspaces/research")).StatusCode);
    }
}
