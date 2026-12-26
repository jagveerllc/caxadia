using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Caxadia.Api.Chat;
using Caxadia.Application.Chat;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Caxadia.Tests.Platform;

// Startup refusals, the public configuration, health endpoints and the private-instance gate.
// None of these need PostgreSQL: the database is unreachable on purpose, so a test that
// touched it would fail.
public sealed class PlatformTests
{
    private const string NoDatabase = "Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none;Timeout=1";

    private static WebApplicationFactory<Program> App(string environment, params (string Key, string? Value)[] settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment(environment);
            b.UseSetting("ConnectionStrings:Database", NoDatabase);
            b.UseSetting("Database:Migrate", "skip");
            foreach (var (key, value) in settings) b.UseSetting(key, value);
        });

    /// <summary>What an instance needs outside Development: the baseline each refusal changes one setting of.</summary>
    private static (string, string?)[] Required(params (string, string?)[] overrides) =>
        [.. TestApps.Required.Select(s => (s.Key, (string?)s.Value)), .. overrides];

    private static string StartupFailure(WebApplicationFactory<Program> factory)
    {
        using (factory)
        {
            var exception = Record.Exception(() => factory.CreateClient());
            Assert.NotNull(exception);
            return string.Join(" | ", Messages(exception));
        }

        static IEnumerable<string> Messages(Exception exception)
        {
            yield return exception.Message;
            var inner = exception is AggregateException aggregate ? [.. aggregate.InnerExceptions] : new List<Exception>();
            if (exception is not AggregateException && exception.InnerException is { } cause) inner.Add(cause);
            foreach (var next in inner)
                foreach (var message in Messages(next))
                    yield return message;
        }
    }

    [Fact]
    public async Task VertexStartsWithoutReadingCredentialsOrExposingProviderSettings()
    {
        using var app = App("Production", Required(("Ai:Provider", "vertex"), ("Ai:Model", "gemini-example"), ("Ai:ProjectId", "test-project")));
        var config = await app.CreateClient().GetFromJsonAsync<JsonElement>("/api/config");
        Assert.Equal("gemini-example", Assert.Single(config.GetProperty("settings").GetProperty("ai").GetProperty("models").EnumerateArray()).GetProperty("id").GetString());
        Assert.DoesNotContain("test-project", config.ToString());
    }

    [Theory]
    [InlineData("Accounts:ApiUrl", "", "Accounts:ApiUrl must be an http or https URL")]
    [InlineData("Instance:Visibility", "open", "Instance:Visibility")]
    [InlineData("Instance:Visibility", "5", "Instance:Visibility must be private or public")]
    [InlineData("Ai:Provider", "gemini", "Ai:ApiKey is required")]
    [InlineData("RateLimits:Actor:PostsPerHour", "-1", "RateLimits:Actor:PostsPerHour must be between 0 (off) and 1,000,000")]
    [InlineData("Features:communities", "true", "communities")]
    public void InvalidSettingsRefuseStartupNamingTheKey(string key, string value, string message) =>
        Assert.Contains(message, StartupFailure(App("Production", Required((key, value)))));

    [Fact]
    public async Task TheBrowserGetsWhatItNeedsAndNoSecrets()
    {
        using var factory = App("Production", Required(
            ("Ai:Provider", "gemini"), ("Ai:Model", "test-model"), ("Ai:ApiKey", "secret-provider-key"), ("App:SigningSecret", "secret-signing-key-of-32-bytes-or-more"),
            ("Accounts:ClientSecret", "secret-of-the-service"), ("Instance:Visibility", "public"), ("Instance:Name", "Studio"), ("Features:connectors", "false")));
        var body = await factory.CreateClient().GetStringAsync("/api/config");
        Assert.DoesNotContain("secret", body);
        var config = JsonDocument.Parse(body).RootElement;
        Assert.Equal("Studio", config.GetProperty("app").GetProperty("name").GetString());
        var settings = config.GetProperty("settings");
        Assert.Equal(["visibility", "ai", "connections", "shortPostCharacters", "media"], settings.EnumerateObject().Select(p => p.Name));
        Assert.Equal("public", settings.GetProperty("visibility").GetString());
        Assert.Equal(1, settings.GetProperty("ai").GetProperty("models").GetArrayLength());
        Assert.False(settings.GetProperty("connections").GetBoolean());
        Assert.Equal(500, settings.GetProperty("shortPostCharacters").GetInt32());
        Assert.Equal("""{"maxImagesPerPost":4,"maxImageBytes":8388608,"maxAltTextCharacters":1500,"requireAltText":false}""", settings.GetProperty("media").GetRawText());
    }

    [Fact]
    public async Task PrivateInstanceGateCoversEveryApiRouteExceptConfig()
    {
        using var factory = App("Production", Required());
        using var http = factory.CreateClient();
        var routes = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => (Pattern: e.RoutePattern.RawText ?? "", Methods: e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"]))
            .Where(e => e.Pattern.TrimStart('/').StartsWith("api/", StringComparison.Ordinal) && e.Pattern.TrimStart('/') != "api/config")
            // The media content route is outside the gate by design: it authorizes from its signed URL,
            // and an unsigned request on a private instance is the standard not-found, checked below.
            .Where(e => e.Pattern.TrimStart('/') != "api/media/{id:guid}/content")
            // Pictures too: a browser loads them without signing in, and their names can't be guessed.
            .Where(e => e.Pattern.TrimStart('/') != "api/pictures/{picture}")
            // The app's name and icons: a browser reads it without signing in.
            .Where(e => e.Pattern.TrimStart('/') != "api/manifest.webmanifest")
            .ToList();
        Assert.True(routes.Count > 20, $"Expected the API's routes, found {routes.Count}.");
        foreach (var (pattern, methods) in routes)
        {
            var path = "/" + Regex.Replace(Regex.Replace(pattern.TrimStart('/'), "\\{[^}]+:int\\}", "1"), "\\{[^}]+\\}", Guid.NewGuid().ToString());
            foreach (var method in methods)
            {
                using var request = new HttpRequestMessage(new HttpMethod(method), path);
                if (method is "POST" or "PUT" or "PATCH") request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
                var response = await http.SendAsync(request);
                Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{method} {pattern} answered {(int)response.StatusCode} to an anonymous request on a private instance.");
                Assert.DoesNotContain("\"id\"", await response.Content.ReadAsStringAsync());
            }
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/list" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/config")).StatusCode);
        var media = await http.GetAsync($"/api/media/{Guid.NewGuid()}/content");
        Assert.Equal(HttpStatusCode.NotFound, media.StatusCode);
        Assert.Equal("no-store", media.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task HealthEndpointsAreAnonymousAndRevealOnlyStatuses()
    {
        using var factory = App("Production", Required());
        using var http = factory.CreateClient();
        var live = await http.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal("Healthy", await live.Content.ReadAsStringAsync());
        // The database is unreachable here: the probe fails, and says nothing about why.
        var ready = await http.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.Equal("Unhealthy", await ready.Content.ReadAsStringAsync());
    }

    [PostgresFact]
    public async Task ReadinessIsHealthyWithTheDatabase()
    {
        using var factory = App("Production", Required(("ConnectionStrings:Database", Environment.GetEnvironmentVariable("CAXADIA_TEST_POSTGRES"))));
        var response = await factory.CreateClient().GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }
}
