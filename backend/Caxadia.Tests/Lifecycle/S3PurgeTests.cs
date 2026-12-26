using System.Data.Common;
using System.IO.Compression;
using Amazon.Runtime;
using Amazon.S3;
using Caxadia.Application.Lifecycle;
using Caxadia.Application.Media;
using Caxadia.Tests.Media;
using Jagveer.Platform.Runtime.Accounts;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Lifecycle;

// Exports and the purge with Storage:Provider=s3, against a real S3-compatible store (MinIO; CAXADIA_TEST_S3) and
// PostgreSQL: an export is an object, and the purge deletes each object before its row, keeping every row whose object
// the store wouldn't delete.
public sealed class S3PurgeTests : LifecycleTest, IAsyncLifetime
{
    private readonly string bucket = $"caxadia-test-{Guid.NewGuid():N}"[..40];
    private (string Key, string Value)[] s3 = [];
    private AmazonS3Client? admin;

    async Task IAsyncLifetime.InitializeAsync()
    {
        await InitializeAsync();
        var raw = Environment.GetEnvironmentVariable(S3FactAttribute.EnvironmentVariable);
        if (string.IsNullOrWhiteSpace(raw)) return;
        var parts = new DbConnectionStringBuilder { ConnectionString = raw };
        var (url, key, secret) = ((string)parts["ServiceUrl"], (string)parts["AccessKeyId"], (string)parts["SecretAccessKey"]);
        s3 = [("Storage:Provider", "s3"), ("Storage:S3:ServiceUrl", url), ("Storage:S3:Bucket", bucket), ("Storage:S3:ForcePathStyle", "true"),
              ("Storage:S3:AccessKeyId", key), ("Storage:S3:SecretAccessKey", secret)];
        admin = new AmazonS3Client(new BasicAWSCredentials(key, secret), new AmazonS3Config { ServiceURL = url, ForcePathStyle = true, AuthenticationRegion = "us-east-1" });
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

    private async Task<HashSet<string>> Objects() =>
        ((await admin!.ListObjectsV2Async(new() { BucketName = bucket })).S3Objects ?? []).Select(o => o.Key).ToHashSet();

    [S3Fact(database: true)]
    public async Task ExportsAndThePurgeUseTheObjectStoreObjectFirst()
    {
        using var store = new SocialHandlers(db, accounts, configuration: Settings(s3));
        var (alice, carol, dave) = (await Person("alice"), await Person("carol"), await Person("dave"));
        var t = await Research(carol, alice, dave);
        var image = await Upload(alice, "A cat", store);
        await PostWithImage(alice, alice.Require(), "Alice and her cat", image.Id, handlers: store);
        var teamImage = await Upload(alice, "Team chart", store);
        await PostWithImage(alice, t.ProfileId, "For the team", teamImage.Id, "team", store);
        Assert.False(await db.MediaBlobs.AnyAsync(), "no bytes in the database with s3");

        var export = await store.Send(new RequestAccountExportCommand(alice));
        Assert.True(await Run<ExportJob>(s3));
        Assert.False(await db.ExportBlobs.AnyAsync());
        Assert.Equal(new HashSet<string> { $"media/{image.Id:N}", $"media/{teamImage.Id:N}", $"exports/{export.Id:N}/00000" }, await Objects());
        using (var file = await store.Send(new DownloadExportQuery(alice, export.Id)))
        using (var bytes = new MemoryStream())
        {
            await file.Content.CopyToAsync(bytes);
            using var zip = new ZipArchive(bytes, ZipArchiveMode.Read);
            Assert.NotNull(zip.GetEntry($"media/{image.Id:N}.png"));
        }

        // The store refuses every delete: nothing whose object remains is erased, and the account waits.
        var refused = s3.Select(s => s.Key == "Storage:S3:SecretAccessKey" ? (s.Key, "wrong") : s).ToArray();
        using (var stuck = new SocialHandlers(db, accounts, Settings(refused)))
            await Assert.ThrowsAsync<InvalidOperationException>(() => stuck.Service<IAccountEraser>().EraseAsync(alice.Subject!, default));
        Assert.True(await db.Authors.AnyAsync(p => p.Id == alice.Require()));
        Assert.Equal(2, await db.MediaObjects.CountAsync());
        Assert.Equal(3, (await Objects()).Count);

        await store.Service<IAccountEraser>().EraseAsync(alice.Subject!, default);
        db.ChangeTracker.Clear();
        Assert.False(await db.Authors.AnyAsync(p => p.Id == alice.Require()));
        Assert.False(await db.Exports.AnyAsync());
        Assert.Equal([teamImage.Id], await db.MediaObjects.Select(m => m.Id).ToListAsync());
        Assert.Equal(new HashSet<string> { $"media/{teamImage.Id:N}" }, await Objects());
    }
}
