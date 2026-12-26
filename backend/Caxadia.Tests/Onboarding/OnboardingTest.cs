using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Caxadia.Application;
using Caxadia.Application.Authorization;
using Jagveer.Platform.Runtime.Keys;

namespace Caxadia.Tests.Onboarding;

public sealed class PostgresTheoryAttribute : TheoryAttribute
{
    public PostgresTheoryAttribute() { if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CAXADIA_TEST_POSTGRES"))) Skip = "Set CAXADIA_TEST_POSTGRES to run PostgreSQL integration tests."; }
}

// Helpers for the onboarding tests: API keys and the delegated actors they stand for, and
// signed-in HTTP clients.
public abstract class OnboardingTest : Social.SocialTest
{
    protected async Task<(ApiKey Key, Actor Delegated)> Token(Actor human, params string[] scopes) =>
        await IssueKey(human, await PersonalWorkspace(human), scopes);

    protected TestApps.Oidc App(string visibility = "private", params (string Key, string Value)[] settings) =>
        new(connection, accounts, visibility, settings);

    // Signs a human in once (creating the profile) and returns its client and profile id.
    protected static async Task<(HttpClient Http, string Id, string Handle)> SignIn(TestApps.Oidc app, string subject)
    {
        var http = app.Client(subject, subject);
        var me = await http.GetFromJsonAsync<JsonElement>("/api/me");
        var profile = me.GetProperty("profile");
        return (http, profile.GetProperty("id").GetString()!, profile.GetProperty("handle").GetString()!);
    }

    // A client that sends the given bearer token (a caxk_ or cax_ credential).
    protected static HttpClient Bearer(TestApps.Oidc app, string token)
    {
        var http = app.Client();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    protected static Task<HttpResponseMessage> Send(HttpClient http, string method, string path, object? body = null) =>
        http.SendAsync(new HttpRequestMessage(new HttpMethod(method), path) { Content = body is null ? null : JsonContent.Create(body) });

    protected static async Task<JsonElement> Body(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    protected static async Task<string?> ProblemType(HttpResponseMessage response) =>
        (await Body(response)).TryGetProperty("type", out var type) ? type.GetString() : null;
}
