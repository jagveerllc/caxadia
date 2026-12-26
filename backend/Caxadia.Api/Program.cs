using Caxadia.Api;
using Caxadia.Api.Auth;
using Caxadia.Api.Hosting;
using Caxadia.Api.Startup;
using Caxadia.Application.Chat;
using Caxadia.Application.Instance;
using Caxadia.Application.Media;
using Caxadia.Application.Notifications;
using Caxadia.Domain;
using Caxadia.Infrastructure;
using Jagveer.Platform.Runtime;
using Jagveer.Platform.Runtime.Ai;
using Jagveer.Platform.Runtime.Database;
using Jagveer.Platform.Runtime.Hosting;
using Jagveer.Platform.Runtime.Keys;
using Jagveer.Platform.Runtime.Problems;
using Jagveer.Platform.Runtime.Profiles;
using Jagveer.Platform.Runtime.Push;
using Jagveer.Platform.Runtime.RateLimits;
using Jagveer.Platform.Runtime.Reports;
using Jagveer.Platform.Runtime.Settings;
using Jagveer.Platform.Runtime.SignIn;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

// A refused startup (an invalid setting, an unreachable database) exits 1 with one line saying why, rather than as an
// unhandled exception, which aborts the process (and, as PID 1 in a container, exits 139).
if (args is ["--healthcheck" or "--wait-for-api", ..])
{
    return await ContainerProbe.RunAsync(args);
}

IConfiguration? configuration = null;
try
{
    var builder = WebApplication.CreateBuilder(args);
    configuration = builder.Configuration;

    // Optional free-form settings, loaded last so they override everything else. The Helm chart mounts
    // config.extraAppSettings here; it is how deployments supply nested values that are awkward as environment variables.
    builder.Configuration.AddJsonFile(
        Path.Combine(builder.Environment.ContentRootPath, "config", "appsettings.extra.json"),
        optional: true,
        reloadOnChange: false);

    // A process that only migrates has the database's settings and no others.
    builder.Services.AddDatabase<CaxadiaDbContext>(builder.Configuration);
    if (await builder.MigrateOnlyAsync()) return 0;

    // Request bodies stay small (posts, articles, chat); uploads raise it for themselves. 64 KB of headers leaves room for
    // large access tokens; the frontend's nginx allows 32k per header line.
    builder.WebHost.ConfigureKestrel(kestrel =>
    {
        kestrel.Limits.MaxRequestBodySize = 512 * 1024;
        kestrel.Limits.MaxRequestHeadersTotalSize = 64 * 1024;
    });
    var instance = InstanceConfigurationReader.ReadProduct(builder.Configuration, "caxadia", "apiKeys", "mcp", "connectors", "chat", "linkPreviews", NotificationPushJob.Feature);
    builder.Services.AddCaxadia(builder.Configuration, instance);
    var app = builder.Build();
    await app.MigrateAtStartAsync();

    var isPublic = !app.Services.GetRequiredService<IOptions<InstanceOptions>>().Value.IsPrivate;
    app.Logger.LogInformation("Anyone may read this instance: {Public}. Chat is on: {Chat}", isPublic, app.Services.GetRequiredService<AiModels>().Enabled);
    app.UseHosting();
    app.UseProblems();
    app.UseAccounts();
    app.UseActors();
    app.MapHealth();
    app.MapConnections();
    app.MapConfig(CaxadiaServices.Name, instance, services =>
    {
        var media = services.GetRequiredService<IOptions<MediaOptions>>().Value;
        return new
        {
            visibility = isPublic ? "public" : "private",
            ai = new { models = services.GetRequiredService<AiModels>().Offered },
            connections = services.GetRequiredService<ConnectionSettings>().Enabled,
            shortPostCharacters = Post.MaxShortCharacters,
            media = new { media.MaxImagesPerPost, media.MaxImageBytes, MediaObject.MaxAltTextCharacters, media.RequireAltText },
        };
    });
    // On a public instance anyone may read. A token that doesn't work is refused there too, not taken for nobody.
    void Readers(AuthorizationPolicyBuilder policy) => policy.RequireAssertion(request =>
        request.User.Identity?.IsAuthenticated == true ||
        isPublic && request.Resource is HttpContext { Request.Headers.Authorization.Count: 0 });
    // Not the pictures: a browser loads them without signing in.
    app.MapProfiles().RequireAuthorization(Readers);
    app.MapReports();
    app.MapSettings();
    app.MapApiKeys();
    app.MapPush();

    // Images authorize from their signed address alone. Reader pages show only what everyone may read.
    app.MapMediaContentEndpoint();
    app.MapReaderEndpoints();
    if (instance.Enabled("mcp")) app.MapMcp("/mcp").ForAgents();

    var api = app.MapGroup("/api").RequireAuthorization(Readers);
    if (isPublic) api.Limit("api", perMinute: 600);
    api.MapChatEndpoints();
    api.MapProfileEndpoints();
    api.MapPostEndpoints();
    api.MapWorkspaceEndpoints();
    api.MapAgentEndpoints();
    api.MapNotificationEndpoints();
    api.MapMediaEndpoints();
    api.MapArticleEndpoints();
    api.MapLifecycleEndpoints();
    api.MapTagEndpoints();
    api.MapSpaceEndpoints();

    app.Run();
    return 0;
}
catch (Exception ex) when (System.Reflection.Assembly.GetEntryAssembly() == typeof(Program).Assembly)
{
    // Only when this is the process: in tests, WebApplicationFactory runs this entry point and expects its failures.
    Console.Error.WriteLine($"Startup failed: {StartupFailure.Describe(ex, configuration)}");
    return 1;
}

public partial class Program;
