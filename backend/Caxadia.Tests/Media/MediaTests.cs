using Caxadia.Application;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Jobs;
using Caxadia.Application.Media;
using Caxadia.Application.Profiles;
using Caxadia.Domain;
using Caxadia.Infrastructure;
using Caxadia.Infrastructure.Jobs;
using Caxadia.Infrastructure.Media;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static Caxadia.Tests.Media.TestImages;

namespace Caxadia.Tests.Media;

// Uploads, attachments, alt text and the cleanup job through the application handlers.
public sealed class MediaTests : PostgresTest
{
    private Task<MediaDto> Upload(Actor actor, byte[]? content = null, string? altText = null, string? key = null, SocialHandlers? handlers = null) =>
        (handlers ?? social).Send(new UploadMediaCommand(actor, content ?? Png(), altText, key));

    private static async Task<int> Status(Func<Task> action) => (await Assert.ThrowsAsync<RuleException>(action)).Status;

    private SocialHandlers With(params (string Key, string Value)[] settings) =>
        new(db, accounts, configuration: new ConfigurationBuilder().AddInMemoryCollection(settings.Select(s => KeyValuePair.Create(s.Key, (string?)s.Value))).Build());

    [PostgresFact]
    public async Task UploadsNeedAPublisherAndAreProcessedStoredAndReplayable()
    {
        var alice = await Human("alice");
        await Assert.ThrowsAsync<RuleException>(() => Upload(Actor.Anonymous));
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        var agent = await social.CreateAgent(alice, team.Slug, new("research-bot", "Research bot"));
        var reader = (await social.AuthenticateAgent((await social.CreateCredential(alice, team.Slug, agent.Id, new("Read", ["read"]))).Token))!;
        Assert.Equal(403, await Status(() => Upload(reader)));
        var writer = (await social.AuthenticateAgent((await social.CreateCredential(alice, team.Slug, agent.Id, new("Article", ["read", "article"]))).Token))!;
        var agentUpload = await Upload(writer);
        Assert.Equal(agent.Id, (await db.MediaObjects.SingleAsync(m => m.Id == agentUpload.Id)).UploaderId);

        var uploaded = await Upload(alice, JpegWithExif(40, 20, 6), "  A red and blue square  ");
        Assert.Equal(("image/jpeg", 20, 40, "A red and blue square"), (uploaded.ContentType, uploaded.Width, uploaded.Height, uploaded.AltText));
        Assert.StartsWith($"/api/media/{uploaded.Id}/content?v={alice.Require()}&e=", uploaded.Url);
        var row = await db.MediaObjects.AsNoTracking().SingleAsync(m => m.Id == uploaded.Id);
        Assert.Null(row.PostId);
        Assert.Null(row.StorageKey);
        var stored = (await db.MediaBlobs.AsNoTracking().SingleAsync(b => b.MediaId == uploaded.Id)).Bytes;
        Assert.Equal(row.ByteLength, stored.Length);
        Assert.DoesNotContain(Marker, System.Text.Encoding.ASCII.GetString(stored));

        // Idempotency: the same key and bytes replay; other bytes under the key are a conflict.
        var key = Guid.NewGuid().ToString();
        var first = await Upload(alice, Png(), key: key);
        Assert.Equal(first.Id, (await Upload(alice, Png(), key: key)).Id);
        Assert.Equal(409, await Status(() => Upload(alice, Png(30, 30), key: key)));
        Assert.Equal(400, await Status(() => Upload(alice, Png(), key: "not-a-uuid")));

        // Limits: size (413 file-too-large), alt text length, and an unsupported file.
        using var small = With(("Media:MaxImageBytes", "100"));
        var tooLarge = await Assert.ThrowsAsync<FileTooLargeException>(() => Upload(alice, Png(), handlers: small));
        Assert.Equal((413, "file-too-large"), (tooLarge.Status, tooLarge.Code));
        Assert.Equal(400, await Status(() => Upload(alice, Png(), new string('a', 1501))));
        Assert.Equal("unsupported-image", (await Assert.ThrowsAsync<UnsupportedImageException>(() => Upload(alice, "<svg/>"u8.ToArray()))).Code);
    }

    [PostgresFact]
    public async Task AttachingTakesOnlyYourOwnUnattachedUploads()
    {
        var alice = await Human("alice"); var bob = await Human("bob");
        var mine = await Upload(alice, altText: "first");
        var second = await Upload(alice);
        var bobs = await Upload(bob);

        // An image post may have no text; without an image the 1-500 rule stands.
        var post = await social.CreatePost(alice, new(alice.Require(), "") { MediaIds = [mine.Id, second.Id] }, null);
        Assert.Equal([mine.Id, second.Id], post.Media.Select(m => m.Id));
        Assert.Equal("first", post.Media[0].AltText);
        Assert.Equal(400, await Status(() => social.CreatePost(alice, new(alice.Require(), ""), null)));

        // Someone else's upload, an image on another post and an unknown id all get the same refusal.
        var refusals = new List<string>();
        foreach (var id in new[] { bobs.Id, mine.Id, Guid.NewGuid() })
            refusals.Add((await Assert.ThrowsAsync<RuleException>(() => social.CreatePost(alice, new(alice.Require(), "Again") { MediaIds = [id] }, null))).Message);
        Assert.Single(refusals.Distinct());

        // At most four, each once.
        var five = new List<Guid>();
        for (var i = 0; i < 5; i++) five.Add((await Upload(alice)).Id);
        Assert.Equal(400, await Status(() => social.CreatePost(alice, new(alice.Require(), "Five") { MediaIds = five }, null)));
        Assert.Equal(400, await Status(() => social.CreatePost(alice, new(alice.Require(), "Twice") { MediaIds = [five[0], five[0]] }, null)));
        Assert.Equal(4, (await social.CreatePost(alice, new(alice.Require(), "Four") { MediaIds = five.Take(4).ToList() }, null)).Media.Count);

        // Replies and articles take images too; an article still needs its text.
        var reply = await social.CreatePost(bob, new(bob.Require(), "") { ReplyToId = post.Id, MediaIds = [bobs.Id] }, null);
        Assert.Single(reply.Media);
        var forArticle = await Upload(alice);
        Assert.Equal(400, await Status(() => social.CreatePost(alice, new(alice.Require(), "", "Title", "article") { MediaIds = [forArticle.Id] }, null)));
        Assert.Single((await social.CreatePost(alice, new(alice.Require(), "Text", "Title", "article", Status: "draft") { MediaIds = [forArticle.Id] }, null)).Media);
    }

    [PostgresFact]
    public async Task UpdatesReplaceTheSetAndDeletionTakesTheImages()
    {
        var alice = await Human("alice"); var carol = await Human("carol");
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        await social.Join(team, carol, "Member");
        var a = await Upload(alice); var b = await Upload(alice); var c = await Upload(alice);
        var post = await social.CreatePost(alice, new(team.ExternalId, "Team post", Audience: "team") { MediaIds = [a.Id, b.Id] }, null);

        // Null keeps them; a list replaces them in its order; images left out are deleted.
        Assert.Equal([a.Id, b.Id], (await social.EditPost(alice, post.Id, new("Edited"))).Media.Select(m => m.Id));
        var reordered = await social.EditPost(alice, post.Id, new("Edited") { MediaIds = [c.Id, a.Id] });
        Assert.Equal([c.Id, a.Id], reordered.Media.Select(m => m.Id));
        Assert.NotNull((await db.MediaObjects.AsNoTracking().SingleAsync(m => m.Id == b.Id)).DeletedAt);
        // The removed image can't come back.
        Assert.Equal(400, await Status(() => social.EditPost(alice, post.Id, new("Edited") { MediaIds = [b.Id] })));

        // A teammate who may edit the post keeps images someone else uploaded, but can't attach that person's other uploads.
        var aliceSpare = await Upload(alice);
        Assert.Equal([a.Id], (await social.EditPost(carol, post.Id, new("Carol's edit") { MediaIds = [a.Id] })).Media.Select(m => m.Id));
        Assert.Equal(400, await Status(() => social.EditPost(carol, post.Id, new("Carol's edit") { MediaIds = [a.Id, aliceSpare.Id] })));
        // [] removes every image, and then the text rule applies again.
        Assert.Equal(400, await Status(() => social.EditPost(carol, post.Id, new("") { MediaIds = [] })));
        Assert.Empty((await social.EditPost(carol, post.Id, new("No images") { MediaIds = [] })).Media);

        var other = await social.CreatePost(alice, new(alice.Require(), "Doomed") { MediaIds = [aliceSpare.Id] }, null);
        await social.Send(new Caxadia.Application.Posts.DeletePostCommand(alice, other.Id));
        Assert.NotNull((await db.MediaObjects.AsNoTracking().SingleAsync(m => m.Id == aliceSpare.Id)).DeletedAt);
    }

    [PostgresFact]
    public async Task AltTextIsRequiredOnlyWhenConfigured()
    {
        var alice = await Human("alice");
        using var strict = With(("Media:RequireAltText", "true"));
        var bare = await Upload(alice, handlers: strict);
        var required = await Assert.ThrowsAsync<AltTextRequiredException>(() => strict.CreatePost(alice, new(alice.Require(), "No alt") { MediaIds = [bare.Id] }, null));
        Assert.Equal((400, "alt-text-required"), (required.Status, required.Code));
        await strict.Send(new UpdateMediaCommand(alice, bare.Id, "Now described"));
        var post = await strict.CreatePost(alice, new(alice.Require(), "With alt") { MediaIds = [bare.Id] }, null);
        await Assert.ThrowsAsync<AltTextRequiredException>(() => strict.Send(new UpdateMediaCommand(alice, bare.Id, " ")));
        // Off (the default), an image is attached without alt text and alt text can be cleared.
        Assert.Null((await social.Send(new UpdateMediaCommand(alice, post.Media[0].Id, null))).AltText);
    }

    [PostgresFact]
    public async Task AltTextIsEditedByTheUploaderThenByThePostsEditors()
    {
        var alice = await Human("alice"); var bob = await Human("bob"); var carol = await Human("carol"); var mallory = await Human("mallory");
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        await social.Join(team, carol, "Member");
        await social.Join(team, bob, "Viewer");
        var unattached = await Upload(alice);
        Assert.Equal(404, await Status(() => social.Send(new UpdateMediaCommand(mallory, unattached.Id, "Not mine"))));
        Assert.Equal("Mine", (await social.Send(new UpdateMediaCommand(alice, unattached.Id, "Mine"))).AltText);

        var image = await Upload(alice);
        await social.CreatePost(alice, new(team.ExternalId, "Team", Audience: "team") { MediaIds = [image.Id] }, null);
        Assert.Equal("Carol's", (await social.Send(new UpdateMediaCommand(carol, image.Id, "Carol's"))).AltText);
        Assert.Equal(403, await Status(() => social.Send(new UpdateMediaCommand(bob, image.Id, "Viewer"))));
        Assert.Equal(404, await Status(() => social.Send(new UpdateMediaCommand(mallory, image.Id, "Outsider"))));
        var agent = await social.CreateAgent(alice, team.Slug, new("research-bot", "Research bot"));
        var reader = (await social.AuthenticateAgent((await social.CreateCredential(alice, team.Slug, agent.Id, new("Read", ["read"]))).Token))!;
        Assert.Equal(403, await Status(() => social.Send(new UpdateMediaCommand(reader, image.Id, "Agent"))));
    }

    [PostgresFact]
    public async Task CleanupWinsBeforeAStaleAttachmentAndRetriesObjectFailures()
    {
        var alice = await Human("alice");
        var stale = await Upload(alice);
        await Backdate(stale.Id, DateTimeOffset.UtcNow.AddDays(-2));
        await using var writer = NewDb();
        var pending = await writer.MediaObjects.SingleAsync(m => m.Id == stale.Id);
        var post = await social.CreatePost(alice, new(alice.Require(), "Existing post"), null);
        pending.PostId = post.Id;

        // Simulate an earlier S3 upload. With the store unavailable the tombstone must survive.
        var orphan = await Upload(alice);
        await db.MediaObjects.Where(m => m.Id == orphan.Id).ExecuteUpdateAsync(s => s
            .SetProperty(m => m.CreatedAt, DateTimeOffset.UtcNow.AddDays(-2))
            .SetProperty(m => m.StorageKey, "media/orphan"));
        Assert.True(await RunCleanup());
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => writer.SaveChangesAsync());
        Assert.Equal(400, await Status(() => social.CreatePost(alice, new(alice.Require(), "Rejected") { MediaIds = [stale.Id] }, null)));
        Assert.True(await RunCleanup());
        Assert.Equal("media/orphan", (await db.PendingMediaDeletions.SingleAsync()).StorageKey);
    }

    [PostgresFact]
    public async Task CleanupRemovesStaleUploadsAndDeletedImagesWithTheirBytes()
    {
        var alice = await Human("alice");
        var stale = await Upload(alice);
        var fresh = await Upload(alice);
        var attached = await Upload(alice);
        var removedLongAgo = await Upload(alice);
        var removedJustNow = await Upload(alice);
        await social.CreatePost(alice, new(alice.Require(), "Kept") { MediaIds = [attached.Id] }, null);
        var now = DateTimeOffset.UtcNow;
        await Backdate(stale.Id, createdAt: now.AddHours(-25));
        await Backdate(attached.Id, createdAt: now.AddHours(-25));
        await Backdate(removedLongAgo.Id, createdAt: now.AddHours(-2), deletedAt: now.AddMinutes(-61));
        await Backdate(removedJustNow.Id, createdAt: now.AddHours(-2), deletedAt: now.AddMinutes(-5));

        Assert.True(await RunCleanup());
        var left = await db.MediaObjects.AsNoTracking().Select(m => m.Id).ToListAsync();
        Assert.Equal(new[] { fresh.Id, attached.Id, removedJustNow.Id }.Order(), left.Order());
        Assert.Equal(left.Order(), (await db.MediaBlobs.AsNoTracking().Select(b => b.MediaId).ToListAsync()).Order());

        // Media:UnattachedHours=0 keeps unattached uploads however old.
        await Backdate(fresh.Id, createdAt: now.AddDays(-30));
        Assert.True(await RunCleanup(("Media:UnattachedHours", "0")));
        Assert.True(await db.MediaObjects.AnyAsync(m => m.Id == fresh.Id));
        Assert.True(await RunCleanup());
        Assert.False(await db.MediaObjects.AnyAsync(m => m.Id == fresh.Id));
    }

    private Task Backdate(Guid id, DateTimeOffset createdAt, DateTimeOffset? deletedAt = null) =>
        db.MediaObjects.Where(m => m.Id == id).ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAt, createdAt).SetProperty(m => m.DeletedAt, m => deletedAt ?? m.DeletedAt));

    // The cleanup job as the API runs it: through the job host, in its own scope and transaction.
    private async Task<bool> RunCleanup(params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings.Select(s => KeyValuePair.Create(s.Key, (string?)s.Value))).Build();
        await using var services = new ServiceCollection()
            .AddDbContext<CaxadiaDbContext>(o => o.UseNpgsql(connection)).AddScoped<ICaxadiaDbContext>(sp => sp.GetRequiredService<CaxadiaDbContext>())
            .AddCaxadia(accounts, configuration).BuildServiceProvider();
        var host = services.GetServices<IHostedService>().OfType<RecurringJobHost>().Single();
        return await host.TryRunAsync(services.GetServices<IRecurringJob>().OfType<MediaCleanupJob>().Single(), default);
    }

    [PostgresFact]
    public async Task OnlyOneHostRunsAJobAtATimeAndAFailureRollsBack()
    {
        var job = new BlockingJob();
        var (hostA, servicesA) = Host(job);
        var (hostB, servicesB) = Host(job);
        await using (servicesA)
        await using (servicesB)
        {
            var running = hostA.TryRunAsync(job, default);
            await job.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.False(await hostB.TryRunAsync(job, default), "the second host skips while the first holds the lock");
            job.Release.SetResult();
            Assert.True(await running);
            Assert.True(await hostB.TryRunAsync(job, default), "the lock is free once the first run commits");
            Assert.Equal(2, job.Runs);

            var failing = new FailingJob();
            Assert.False(await hostA.TryRunAsync(failing, default));
            Assert.True(await db.Database.SqlQueryRaw<bool>("SELECT to_regclass('job_rollback_probe') IS NULL AS \"Value\"").SingleAsync(),
                "the failed run's writes roll back");
            Assert.True(await hostA.TryRunAsync(new BlockingJob().Released(), default), "the host keeps working after a failure");
        }
    }

    [Fact]
    public async Task TheHostRunsNothingWhenJobsAreDisabled()
    {
        var job = new BlockingJob().Released();
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var host = new RecurringJobHost(services.GetRequiredService<IServiceScopeFactory>(), [job], Options.Create(new JobsOptions { Enabled = false }),
            TimeProvider.System, NullLogger<RecurringJobHost>.Instance);
        await host.StartAsync(default);
        await host.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await host.StopAsync(default);
        Assert.Equal(0, job.Runs);
    }

    [PostgresFact]
    public async Task ALongJobHoldsUpNoOther()
    {
        var (slow, quick) = (new BlockingJob("slow", TimeSpan.FromMilliseconds(20)), new BlockingJob("quick", TimeSpan.FromMilliseconds(20)).Released());
        var (host, services) = Host(slow, quick);
        await using (services)
        {
            await host.StartAsync(default);
            await slow.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
            var before = quick.Runs;
            for (var waited = 0; quick.Runs < before + 3 && waited < 300; waited++) await Task.Delay(100);
            Assert.True(quick.Runs >= before + 3);
            Assert.Equal(1, slow.Runs);
            slow.Released();
            await host.StopAsync(default);
        }
    }

    private (RecurringJobHost Host, ServiceProvider Services) Host(params IRecurringJob[] jobs)
    {
        var services = new ServiceCollection().AddLogging()
            .AddDbContext<CaxadiaDbContext>(o => o.UseNpgsql(connection)).AddScoped<ICaxadiaDbContext>(sp => sp.GetRequiredService<CaxadiaDbContext>())
            .BuildServiceProvider();
        return (new RecurringJobHost(services.GetRequiredService<IServiceScopeFactory>(), jobs, Options.Create(new JobsOptions()),
            TimeProvider.System, NullLogger<RecurringJobHost>.Instance), services);
    }

    private sealed class BlockingJob(string name = "test-lock", TimeSpan? interval = null) : IRecurringJob
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Runs;
        public string Name => name;
        public TimeSpan Interval => interval ?? TimeSpan.FromHours(1);

        public BlockingJob Released() { Release.TrySetResult(); return this; }

        public async Task RunAsync(IServiceProvider scope, CancellationToken ct)
        {
            Interlocked.Increment(ref Runs);
            Entered.TrySetResult();
            await Release.Task;
        }
    }

    private sealed class FailingJob : IRecurringJob
    {
        public string Name => "test-failing";
        public TimeSpan Interval => TimeSpan.FromHours(1);

        public async Task RunAsync(IServiceProvider scope, CancellationToken ct)
        {
            await scope.GetRequiredService<ICaxadiaDbContext>().Database.ExecuteSqlRawAsync("CREATE TABLE job_rollback_probe (id integer)", ct);
            throw new InvalidOperationException("The job failed after writing.");
        }
    }
}
