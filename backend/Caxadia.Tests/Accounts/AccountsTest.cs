using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Caxadia.Tests.Accounts;

/// <summary>The app over HTTP with a clock that stands still, for tests of what Accounts tells it.</summary>
public abstract class AccountsTest : PostgresTest
{
    protected readonly TestClock clock;

    protected AccountsTest() : this(new TestClock()) { }

    private AccountsTest(TestClock clock) : base(clock) => this.clock = clock;

    /// <param name="settings">More configuration. The last of two equal keys counts.</param>
    protected TestApps.Oidc App(params (string Key, string Value)[] settings) => new(connection, accounts, "private", settings)
    {
        ConfigureServices = services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(clock);
        },
    };

    /// <summary>What the app remembers for ten minutes is old: it asks Accounts again about teams and people.</summary>
    protected static void TenMinutesPass(TestApps.Oidc app) => ((MemoryCache)app.Services.GetRequiredService<IMemoryCache>()).Clear();

    protected const string TeamPlan = """{ "caxadia": { "tier": "team", "features": ["paid_badge", "long_form", "team_publishing", "agent_members"], "limits": {}, "unlimited": ["storage_mb"] } }""";
    protected const string FreePlan = """{ "caxadia": { "tier": "free", "features": [], "limits": { "members": 3 }, "unlimited": ["storage_mb"] } }""";
    protected const string ProPlan = """{ "caxadia": { "tier": "pro", "features": ["paid_badge", "long_form"], "limits": { "members": 1 }, "unlimited": ["storage_mb"] } }""";

    protected static string Personal(string name = "ada", string plan = FreePlan, long v = 1, DateTimeOffset? until = null) =>
        Entry($"ws_{name}", name, "Personal", "personal", "owner", plan, v, until);

    protected static string Team(string role, string id = "ws_acme", string slug = "acme", string name = "Acme", long v = 1, string plan = TeamPlan) =>
        Entry(id, slug, name, "team", role, plan, v, null);

    private static string Entry(string id, string slug, string name, string kind, string role, string plan, long v, DateTimeOffset? until) =>
        $$"""{ "id": "{{id}}", "slug": "{{slug}}", "name": "{{name}}", "kind": "{{kind}}", "role": "{{role}}", "v": {{v}}, "validUntil": {{JsonSerializer.Serialize(until)}}, "products": {{plan}} }""";

    protected static string Claim(params string[] entries) => "[" + string.Join(",", entries) + "]";

    /// <summary>They have an account, for tests that make the tokens themselves: nobody acts before Accounts gave their profile.</summary>
    protected void HaveAccounts(params string[] names)
    {
        foreach (var name in names) accounts.Accounts["user|" + name] = Claim(Personal(name));
    }

    /// <summary>Someone who signs in with these workspaces, which Accounts knows too.</summary>
    protected HttpClient Person(TestApps.Oidc app, string name, params string[] workspaces)
    {
        var claim = Claim(workspaces.Length > 0 ? workspaces : [Personal(name)]);
        accounts.Accounts["user|" + name] = claim;
        // A token keeps the moment it was issued at, and this one is newer than any before it.
        clock.Advance(TimeSpan.FromSeconds(1));
        return app.TokenClient("user|" + name, claim, clock.Now.UtcDateTime);
    }

    /// <summary>Ada, the Owner of Acme.</summary>
    protected HttpClient Owner(TestApps.Oidc app)
    {
        accounts.Put(FakeAccounts.Team("ws_acme"));
        return Person(app, "ada", Personal(), Team("owner"));
    }

    protected static async Task<(string Id, string Token)> Agent(HttpClient owner, string handle = "scout", params string[] scopes)
    {
        var id = (await Created(await owner.PostAsJsonAsync("/api/workspaces/acme/agents", new { handle, name = "Scout" }))).GetProperty("id").GetString()!;
        var credential = await owner.PostAsJsonAsync($"/api/workspaces/acme/agents/{id}/credentials", new { name = "ci", scopes = (string[])["read", .. scopes], expiresInDays = 30 });
        Assert.True(credential.IsSuccessStatusCode, await credential.Content.ReadAsStringAsync());
        return (id, (await Json(credential)).GetProperty("secret").GetString()!);
    }

    protected static async Task<string> PersonalKey(HttpClient human)
    {
        var personal = (await Workspaces(human)).Single(w => w.GetProperty("kind").GetString() == "Personal");
        return (await MakeKey(human, personal.GetProperty("slug").GetString()!)).Secret;
    }

    protected static async Task<JsonElement> Me(HttpClient http) => (await http.GetFromJsonAsync<JsonElement>("/api/me")).GetProperty("profile");

    protected static async Task<string> MyId(HttpClient http) => (await Me(http)).GetProperty("id").GetString()!;

    protected static async Task<string> TeamId(HttpClient member, string handle = "acme") =>
        (await member.GetFromJsonAsync<JsonElement>($"/api/profiles/{handle}")).GetProperty("id").GetString()!;

    /// <summary>Posts, and answers the post's ID.</summary>
    protected static async Task<string> Post(HttpClient http, object post) => (await Created(await http.PostAsJsonAsync("/api/posts", post))).GetProperty("id").GetString()!;

    protected static async Task<JsonElement> Created(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await Json(response);
    }

    protected static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    protected static async Task AssertProblem(HttpResponseMessage response, HttpStatusCode status, string type)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"expected {(int)status} {type}, got {(int)response.StatusCode}: {body}");
        Assert.Equal(type, JsonDocument.Parse(body).RootElement.GetProperty("type").GetString());
    }

    /// <summary>A plain request to /mcp, for refusals that come before any tool runs.</summary>
    protected static Task<HttpResponseMessage> McpList(HttpClient http)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method = "tools/list" }) };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        return http.SendAsync(request);
    }

    protected static async Task<JsonElement[]> Workspaces(HttpClient http)
    {
        var response = await http.GetAsync("/api/workspaces");
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await Json(response)).EnumerateArray().ToArray();
    }

    protected static JsonElement ByExternalId(JsonElement[] workspaces, string externalId) =>
        workspaces.Single(w => w.GetProperty("externalId").GetString() == externalId);

    protected async Task<long> Scalar(string sql) => Convert.ToInt64(await Value(sql));

    protected async Task<string?> Text(string sql) => (await Value(sql))?.ToString();

    private async Task<object?> Value(string sql)
    {
        await using var c = new NpgsqlConnection(connection);
        await c.OpenAsync();
        await using var command = new NpgsqlCommand(sql, c);
        return await command.ExecuteScalarAsync();
    }
}
