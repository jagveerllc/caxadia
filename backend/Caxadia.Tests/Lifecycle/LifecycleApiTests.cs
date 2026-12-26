using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Caxadia.Application.Jobs;
using Caxadia.Application.Lifecycle;
using Caxadia.Infrastructure.Jobs;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Caxadia.Tests.Lifecycle;

// What only HTTP shows: a suspended person can still export their data, and downloads stream to the requester only and are
// never cached.
public sealed class LifecycleApiTests : PostgresTest
{
    private TestApps.Oidc App() => new(connection, accounts);

    private static async Task<(HttpClient Http, string Id)> SignIn(TestApps.Oidc app, string subject)
    {
        var http = app.Client(subject, subject);
        var profile = (await http.GetFromJsonAsync<JsonElement>("/api/me")).GetProperty("profile");
        return (http, profile.GetProperty("id").GetString()!);
    }

    private static async Task<bool> RunExports(TestApps.Oidc app)
    {
        var host = app.Services.GetServices<IHostedService>().OfType<RecurringJobHost>().Single();
        return await host.TryRunAsync(app.Services.GetServices<IRecurringJob>().OfType<ExportJob>().Single(), default);
    }

    [PostgresFact]
    public async Task ADownloadStreamsToItsRequesterOnlyAndIsNeverCached()
    {
        using var app = App();
        var (alice, _) = await SignIn(app, "alice");
        var (bob, _) = await SignIn(app, "bob");
        var requested = await alice.PostAsync("/api/me/exports", null);
        Assert.Equal(HttpStatusCode.Accepted, requested.StatusCode);
        var id = (await requested.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Conflict, (await alice.PostAsync("/api/me/exports", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await alice.GetAsync($"/api/me/exports/{id}/download")).StatusCode);
        Assert.True(await RunExports(app));

        var listed = (await alice.GetFromJsonAsync<JsonElement>("/api/me/exports")).GetProperty("items")[0];
        Assert.Equal(("ready", $"/api/me/exports/{id}/download"), (listed.GetProperty("state").GetString(), listed.GetProperty("downloadUrl").GetString()));
        var download = await alice.GetAsync($"/api/me/exports/{id}/download");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("application/zip", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Matches("^caxadia-account-alice-\\d{8}\\.zip$", download.Content.Headers.ContentDisposition?.FileName?.Trim('"') ?? "");
        Assert.Equal("no-store", download.Headers.CacheControl?.ToString());
        using (var zip = new ZipArchive(await download.Content.ReadAsStreamAsync()))
            Assert.NotNull(zip.GetEntry("posts.json"));

        var other = await bob.GetAsync($"/api/me/exports/{id}/download");
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync($"/api/me/exports/{Guid.NewGuid()}/download")).StatusCode);
        Assert.Equal(0, (await bob.GetFromJsonAsync<JsonElement>("/api/me/exports")).GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Client().GetAsync($"/api/me/exports/{id}/download")).StatusCode);
    }

    [PostgresFact]
    public async Task ASuspendedPersonStillExports()
    {
        using var app = App();
        var (alice, aliceId) = await SignIn(app, "alice");
        await db.Profiles.Where(p => p.Id == aliceId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Hidden, true));
        Assert.Equal(HttpStatusCode.Accepted, (await alice.PostAsync("/api/me/exports", null)).StatusCode);
        Assert.True(await RunExports(app));
        Assert.Equal(HttpStatusCode.OK, (await alice.GetAsync((await alice.GetFromJsonAsync<JsonElement>("/api/me/exports")).GetProperty("items")[0].GetProperty("downloadUrl").GetString())).StatusCode);
    }
}
