using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Caxadia.Application;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Jobs;
using Caxadia.Application.Lifecycle;
using Caxadia.Application.Media;
using Caxadia.Infrastructure;
using Caxadia.Infrastructure.Jobs;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using static Caxadia.Tests.Media.TestImages;

namespace Caxadia.Tests.Lifecycle;

// Helpers for the data lifecycle tests: jobs run as the API runs them, exports read back as ZIPs, and
// clocks moved by backdating rows.
public abstract class LifecycleTest : Social.SocialTest
{
    // A job through the job host, in its own scope, DbContext and transaction, as the API runs it. Settings are Retention:*,
    // Storage:* and the like. The test's own DbContext drops what it was tracking afterwards.
    protected Task<bool> Run<TJob>(params (string Key, string Value)[] settings) where TJob : IRecurringJob => Run<TJob>(null, settings);

    // The same with an object store of the test's (Storage:Provider set to one in the settings).
    protected async Task<bool> Run<TJob>(IObjectStore? objects, params (string Key, string Value)[] settings) where TJob : IRecurringJob
    {
        await using var services = new ServiceCollection()
            .AddDbContext<CaxadiaDbContext>(o => o.UseNpgsql(connection)).AddScoped<ICaxadiaDbContext>(sp => sp.GetRequiredService<CaxadiaDbContext>())
            .AddCaxadia(accounts, Settings(settings), objects).BuildServiceProvider();
        var host = services.GetServices<IHostedService>().OfType<RecurringJobHost>().Single();
        var ran = await host.TryRunAsync(services.GetServices<IRecurringJob>().OfType<TJob>().Single(), default);
        db.ChangeTracker.Clear();
        return ran;
    }

    protected static IConfiguration Settings(params (string Key, string Value)[] settings) =>
        new ConfigurationBuilder().AddInMemoryCollection(settings.Select(s => KeyValuePair.Create(s.Key, (string?)s.Value))).Build();

    protected Task<MediaDto> Upload(Actor actor, string? altText = null, SocialHandlers? handlers = null) =>
        (handlers ?? social).Send(new UploadMediaCommand(actor, Png(), altText, null));

    protected Task<PostDto> PostWithImage(Actor actor, string authorId, string body, Guid mediaId, string audience = "instance", SocialHandlers? handlers = null) =>
        (handlers ?? social).CreatePost(actor, new CreatePost(authorId, body, Audience: audience) { MediaIds = [mediaId] }, null);

    protected Task<PostDto> Article(Actor actor, string authorId, string title, string body, string status = "published", string audience = "instance") =>
        social.CreatePost(actor, new CreatePost(authorId, body, title, "article", audience, status), null);

    // The export, built by the export job and read back as its requester downloads it.
    protected async Task<ZipArchive> Exported(Actor requester, ExportDto export, params (string Key, string Value)[] settings)
    {
        Assert.True(await Run<ExportJob>(settings));
        Assert.Equal("ready", (await db.Exports.AsNoTracking().SingleAsync(e => e.Id == export.Id)).State);
        using var file = await social.Send(new DownloadExportQuery(requester, export.Id));
        var copy = new MemoryStream();
        await file.Content.CopyToAsync(copy);
        Assert.Equal(file.Length, copy.Length);
        copy.Position = 0;
        return new ZipArchive(copy, ZipArchiveMode.Read);
    }

    protected static JsonElement Json(ZipArchive zip, string name)
    {
        using var stream = zip.GetEntry(name)!.Open();
        return JsonDocument.Parse(stream).RootElement.Clone();
    }

    // Every text file in the export, for "this never appears anywhere" checks.
    protected static string AllText(ZipArchive zip)
    {
        var text = new StringBuilder();
        foreach (var entry in zip.Entries.Where(e => e.Name.EndsWith(".json")))
        {
            using var reader = new StreamReader(entry.Open());
            text.Append(reader.ReadToEnd());
        }
        return text.ToString();
    }

    protected static byte[] Bytes(ZipArchive zip, string name)
    {
        using var stream = zip.GetEntry(name)!.Open();
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    protected static HashSet<Guid> Ids(JsonElement array, string property = "id") =>
        array.EnumerateArray().Select(e => e.GetProperty(property).GetGuid()).ToHashSet();

    protected async Task<string> HandleOf(Actor actor) => (await social.Me(actor)).Profile.Handle!;

    // Erases them as the app does once Accounts has said that they deleted their account.
    protected async Task DeleteAccount(Actor person)
    {
        await DeletionPending(person.Subject!);
        await social.Service<IAccountEraser>().EraseAsync(person.Subject!, default);
        await DeleteAccount(person.Require());
    }

    protected async Task DeleteTeam(Team team)
    {
        await social.Service<ITeamEraser>().EraseAsync(team.ProfileId, 1, default);
        foreach (var gone in new[] { team.ProfileId, team.AgentProfile.Id }) await DeleteAccount(gone);
    }
}
