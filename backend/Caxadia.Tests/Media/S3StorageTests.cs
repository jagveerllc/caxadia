using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Amazon.Runtime;
using Amazon.S3;
using Caxadia.Application.Jobs;
using Caxadia.Application.Media;
using Caxadia.Domain;
using Caxadia.Infrastructure.Jobs;
using Jagveer.Platform.Runtime.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using static Caxadia.Tests.Media.TestImages;

namespace Caxadia.Tests.Media;

/// <summary>
/// Runs only when <c>CAXADIA_TEST_S3</c> names an S3-compatible store, as
/// <c>ServiceUrl=http://127.0.0.1:9000;AccessKeyId=…;SecretAccessKey=…</c> (MinIO works), the way the PostgreSQL tests
/// need <c>CAXADIA_TEST_POSTGRES</c>. Tests that also use the database need both.
/// </summary>
public sealed class S3FactAttribute : FactAttribute
{
    public const string EnvironmentVariable = "CAXADIA_TEST_S3";

    public S3FactAttribute(bool database = false)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EnvironmentVariable)))
            Skip = $"Set {EnvironmentVariable} to run S3 tests.";
        else if (database && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CAXADIA_TEST_POSTGRES")))
            Skip = "Set CAXADIA_TEST_POSTGRES to run PostgreSQL integration tests.";
    }
}

/// <summary>The S3 provider against a real S3-compatible store: a bucket made for each test and removed after.</summary>
public sealed class S3StorageTests : PostgresTest, IAsyncLifetime
{
    private readonly string bucket = $"caxadia-test-{Guid.NewGuid():N}"[..40];
    private S3StorageOptions settings = null!;
    private AmazonS3Client? admin;

    async Task IAsyncLifetime.InitializeAsync()
    {
        await InitializeAsync();
        var raw = Environment.GetEnvironmentVariable(S3FactAttribute.EnvironmentVariable);
        if (string.IsNullOrWhiteSpace(raw))
            return;
        var parts = new DbConnectionStringBuilder { ConnectionString = raw };
        settings = new S3StorageOptions
        {
            ServiceUrl = (string)parts["ServiceUrl"],
            AccessKeyId = (string)parts["AccessKeyId"],
            SecretAccessKey = (string)parts["SecretAccessKey"],
            Bucket = bucket,
            ForcePathStyle = true
        };
        admin = new AmazonS3Client(new BasicAWSCredentials(settings.AccessKeyId, settings.SecretAccessKey),
            new AmazonS3Config { ServiceURL = settings.ServiceUrl, ForcePathStyle = true, AuthenticationRegion = "us-east-1" });
        await admin.PutBucketAsync(bucket);
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        if (admin is not null)
        {
            foreach (var item in (await admin.ListObjectsV2Async(new() { BucketName = bucket })).S3Objects ?? [])
                await admin.DeleteObjectAsync(bucket, item.Key);
            await admin.DeleteBucketAsync(bucket);
            admin.Dispose();
        }
        await DisposeAsync();
    }

    [S3Fact(database: true)]
    public async Task WithTheS3ProviderUploadsServeAndCleanUpThroughTheStore()
    {
        using var app = new TestApps.Oidc(connection, accounts, "public",
            ("Storage:Provider", "s3"), ("Storage:S3:ServiceUrl", settings.ServiceUrl!), ("Storage:S3:Bucket", bucket), ("Storage:S3:ForcePathStyle", "true"),
            ("Storage:S3:AccessKeyId", settings.AccessKeyId!), ("Storage:S3:SecretAccessKey", settings.SecretAccessKey!));
        using var alice = app.Client("alice", "Alice");
        using var anonymous = app.Client();
        var created = await alice.PostAsync("/api/media", new MultipartFormDataContent { { new ByteArrayContent(Png(60, 30)), "file", "a.png" } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var media = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = media.GetProperty("id").GetGuid();
        var row = await db.MediaObjects.AsNoTracking().SingleAsync(m => m.Id == id);
        var key = $"media/{id:N}";
        Assert.Equal(key, row.StorageKey);
        Assert.False(await db.MediaBlobs.AnyAsync(b => b.MediaId == id), "no bytes in the database with s3");
        var stored = await admin!.GetObjectAsync(bucket, row.StorageKey);
        Assert.Equal("image/png", stored.Headers.ContentType);

        var content = await anonymous.GetAsync(media.GetProperty("url").GetString());
        Assert.Equal(HttpStatusCode.OK, content.StatusCode);
        Assert.Equal(row.ByteLength, (await content.Content.ReadAsByteArrayAsync()).Length);

        var host = app.Services.GetServices<IHostedService>().OfType<RecurringJobHost>().Single();
        var cleanup = app.Services.GetServices<IRecurringJob>().OfType<MediaCleanupJob>().Single();

        // A replay can leave a second object behind. Only its unowned key should be erased.
        var store = app.Services.GetRequiredService<IObjectStore>();
        var retry = $"media/{Guid.NewGuid():N}";
        await store.PutAsync(retry, new MemoryStream(Png(60, 30)), "image/png", default);
        db.PendingMediaDeletions.AddRange(new PendingMediaDeletion { StorageKey = retry }, new PendingMediaDeletion { StorageKey = key });
        await db.SaveChangesAsync();
        Assert.True(await host.TryRunAsync(cleanup, default));
        Assert.False(await db.PendingMediaDeletions.AnyAsync());
        Assert.Equal(row.StorageKey, Assert.Single((await admin.ListObjectsV2Async(new() { BucketName = bucket })).S3Objects ?? []).Key);

        // A stale upload's object goes with its row.
        await db.MediaObjects.Where(m => m.Id == id).ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAt, DateTimeOffset.UtcNow.AddDays(-2)));
        Assert.True(await host.TryRunAsync(cleanup, default));
        Assert.False(await db.MediaObjects.AnyAsync(m => m.Id == id));
        Assert.True(await db.PendingMediaDeletions.AnyAsync(d => d.StorageKey == row.StorageKey));
        Assert.Single((await admin.ListObjectsV2Async(new() { BucketName = bucket })).S3Objects ?? []);

        // Only the next run may act on the committed tombstone.
        Assert.True(await host.TryRunAsync(cleanup, default));
        Assert.False(await db.PendingMediaDeletions.AnyAsync());
        Assert.Empty((await admin.ListObjectsV2Async(new() { BucketName = bucket })).S3Objects ?? []);
    }
}
