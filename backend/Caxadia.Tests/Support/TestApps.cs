using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Client;

namespace Caxadia.Tests;

/// <summary>The app over a test database, with the tests' own Accounts.</summary>
public static class TestApps
{
    public const string PublicUrl = "https://social.example.org";
    public const string AccountsUrl = "https://account.example.org";

    /// <summary>What the app needs to start, for tests that need no more: a refused setting, a page without sign-in.</summary>
    public static readonly IReadOnlyDictionary<string, string> Required = new Dictionary<string, string>
    {
        ["App:PublicUrl"] = PublicUrl, ["Accounts:Url"] = AccountsUrl, ["Accounts:ApiUrl"] = "http://accounts-api.test",
        ["Accounts:Issuer"] = FakeAccounts.Issuer, ["Accounts:ClientSecret"] = "test-secret",
        ["App:SigningSecret"] = "0123456789abcdef0123456789abcdef",
    };

    // The SDK's five-second discovery probe can expire while a cold in-process server starts under load.
    public static Task<McpClient> ConnectMcp(HttpClient http, CancellationToken token = default) =>
        McpClient.CreateAsync(
            new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, "/mcp") }, http),
            new McpClientOptions { DiscoverProbeTimeout = TimeSpan.FromSeconds(30) }, cancellationToken: token);

    /// <summary>Every call to Accounts goes to the test's.</summary>
    public static IServiceCollection UseAccounts(this IServiceCollection services, FakeAccounts accounts)
    {
        // Its timer would keep each stopped app in memory for two minutes.
        services.ConfigureHttpClientDefaults(http => http.SetHandlerLifetime(Timeout.InfiniteTimeSpan));
        services.AddHttpClient("accounts").ConfigurePrimaryHttpMessageHandler(() => accounts);
        return services;
    }

    // Every rate limit off, so tests can write in bulk. A test's own settings can set them again.
    private static void RateLimitsOff(IWebHostBuilder b)
    {
        foreach (var key in new[] { "Actor:WritesPerMinute", "Actor:PostsPerHour", "Team:WritesPerMinute", "Team:PostsPerHour" })
            b.UseSetting($"RateLimits:{key}", "0");
        foreach (var key in new[] { "Address", "Agent", "Sensitive" }) b.UseSetting($"RateLimits:{key}", "100000");
    }

    /// <param name="settings">More configuration for the test, such as <c>Media:*</c> or <c>Storage:*</c>.</param>
    public sealed class Oidc(string connection, FakeAccounts accounts, string visibility = "private", params (string Key, string Value)[] settings) : IDisposable
    {
        private WebApplicationFactory<Program>? factory;

        /// <summary>More services for the test, such as its clock, applied after the app's own.</summary>
        public Action<IServiceCollection>? ConfigureServices { get; init; }

        private WebApplicationFactory<Program> Factory => factory ??= new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");
            foreach (var (requiredKey, value) in Required) b.UseSetting(requiredKey, value);
            b.UseSetting("Instance:Visibility", visibility);
            b.UseSetting("ConnectionStrings:Database", connection); b.UseSetting("Database:Migrate", "skip");
            b.UseSetting("Jobs:Enabled", "false");
            RateLimitsOff(b);
            foreach (var (settingKey, value) in settings) b.UseSetting(settingKey, value);
            b.ConfigureServices(services =>
            {
                services.UseAccounts(accounts);
                services.RemoveAccountsJobs();
            });
            if (ConfigureServices is { } configure) b.ConfigureServices(configure);
        });

        /// <summary>
        /// Someone signed in, with the workspaces they have in Accounts now, or nobody when <paramref name="subject"/> is null.
        /// </summary>
        /// <param name="extra">More claims, for a test that a token can't make itself something else.</param>
        public HttpClient Client(string? subject = null, string? name = null, params (string Type, object Value)[] extra)
        {
            if (subject is null) return Factory.CreateClient();
            var clock = Services.GetRequiredService<TimeProvider>();
            return WithFreshToken(() => Mint(subject, name, accounts.Claim(subject), clock.GetUtcNow().UtcDateTime, extra));
        }

        /// <summary>A client that shows redirects instead of following them.</summary>
        public HttpClient WithoutRedirects() => Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        /// <summary>Someone whose token has these workspaces, whatever Accounts says.</summary>
        /// <param name="workspacesJson">The claim. Null leaves it out.</param>
        /// <param name="issuedAt">5 seconds before the app's clock when null. The token expires on the real clock.</param>
        public HttpClient TokenClient(string subject, string? workspacesJson, DateTime? issuedAt = null, string? name = null)
        {
            var clock = Services.GetRequiredService<TimeProvider>();
            return WithFreshToken(() => Mint(subject, name ?? subject, workspacesJson, issuedAt ?? clock.GetUtcNow().UtcDateTime.AddSeconds(-5), []));
        }

        // Minted for each request, so a client made before a pause (a loaded machine, a laptop that slept) never sends an
        // expired token.
        private static string Mint(string subject, string? name, string? workspacesJson, DateTime issuedAt, (string Type, object Value)[] extra)
        {
            var claims = new Dictionary<string, object> { ["sub"] = subject, ["typ"] = "Bearer", ["azp"] = "caxadia" };
            if (name is not null) claims["name"] = name;
            if (workspacesJson is not null) claims["workspaces"] = JsonSerializer.Deserialize<JsonElement>(workspacesJson);
            foreach (var (type, value) in extra) claims[type] = value;
            var now = DateTime.UtcNow;
            return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = FakeAccounts.Issuer, Audience = "caxadia", Claims = claims,
                IssuedAt = issuedAt, NotBefore = (issuedAt < now ? issuedAt : now).AddMinutes(-1), Expires = now.AddMinutes(5),
                SigningCredentials = new SigningCredentials(FakeAccounts.SigningKey, SecurityAlgorithms.RsaSha256),
            });
        }

        // A client like CreateClient()'s (redirects, cookies) that adds a newly minted bearer token to every request that
        // doesn't carry an Authorization header of its own (a test may set another one on the client).
        private HttpClient WithFreshToken(Func<string> mint) =>
            Factory.CreateDefaultClient(Factory.ClientOptions.BaseAddress,
                new Microsoft.AspNetCore.Mvc.Testing.Handlers.RedirectHandler(Factory.ClientOptions.MaxAutomaticRedirections),
                new Microsoft.AspNetCore.Mvc.Testing.Handlers.CookieContainerHandler(), new FreshToken(mint));

        private sealed class FreshToken(Func<string> mint) : DelegatingHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                request.Headers.Authorization ??= new AuthenticationHeaderValue("Bearer", mint());
                return base.SendAsync(request, ct);
            }
        }

        /// <summary>An agent (<c>cax_</c>), an API key (<c>caxk_</c>) or a connected assistant.</summary>
        public HttpClient BearerClient(string bearer)
        {
            var http = Factory.CreateClient();
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            return http;
        }

        /// <summary>The app's services, for tests that sign media URLs or run a job as the app would.</summary>
        public IServiceProvider Services => Factory.Services;

        public void Dispose() => factory?.Dispose();
    }
}
