using Caxadia.Application;
using Caxadia.Application.Media;
using Caxadia.Application.Posts;
using Caxadia.Application.Profiles;
using Caxadia.Tests.Lifecycle;
using Microsoft.EntityFrameworkCore;
using static Caxadia.Tests.Media.TestImages;

namespace Caxadia.Tests.Media;

// How much images may take (the plan's storage_mb, Media:MaxUnattachedImages), and how they reach an object store
// without leaving objects no row names (docs/api.md#media, docs/configuration.md#media-and-storage).
public sealed class ImageStorageTests : LifecycleTest
{
    private static readonly (string Key, string Value)[] Objects = [("Storage:Provider", "s3"), ("Storage:S3:Bucket", "images")];

    private SocialHandlers With(params (string Key, string Value)[] settings) => new(db, accounts, configuration: Settings(settings));

    private Task<long> Stored(Guid workspaceId) => db.MediaObjects.Where(m => m.WorkspaceId == workspaceId).SumAsync(m => m.ByteLength);

    // The images of a workspace take all of a plan of 1 MB but these bytes.
    private async Task LeaveRoom(Guid workspaceId, long bytes) =>
        await db.MediaObjects.Where(m => m.WorkspaceId == workspaceId).OrderBy(m => m.CreatedAt).Take(1)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.ByteLength, 1024 * 1024 - bytes));

    [PostgresFact]
    public async Task AWorkspacesImagesStopAtItsPlansStorageAndDeletedOnesCountUntilTheirBytesAreGone()
    {
        var (alice, bob) = (await Person("alice"), await Person("bob"));
        await Upload(alice);
        await PlanWith("storage_mb", 1);
        // Room for one more upload, not two.
        await LeaveRoom(await PersonalWorkspace(alice), Png().Length);
        var post = await PostWithImage(alice, alice.Require(), "One", (await Upload(alice)).Id);

        var full = await Assert.ThrowsAsync<LimitReachedException>(() => Upload(alice));
        Assert.Equal((402, "limit-reached"), (full.Status, full.Code));
        Assert.Equal(("storage_mb", 1), (full.Limit, full.Max));
        await Upload(bob);   // everyone has their own

        Assert.Equal(await Stored(await PersonalWorkspace(alice)), (await social.Send(new GetFilesUsageQuery(alice, "alice"))).StoredBytes);
        Assert.Equal(404, await Status(() => social.Send(new GetFilesUsageQuery(bob, "alice"))));

        // Deleting makes room only once the cleanup job has removed the bytes.
        await social.Send(new DeletePostCommand(alice, post.Id));
        await Assert.ThrowsAsync<LimitReachedException>(() => Upload(alice));
        await db.MediaObjects.Where(m => m.DeletedAt != null).ExecuteUpdateAsync(s => s.SetProperty(m => m.DeletedAt, DateTimeOffset.UtcNow.AddHours(-2)));
        Assert.True(await Run<MediaCleanupJob>());
        await Upload(alice);
        await PlanWith("storage_mb", null);
        await Upload(alice);
    }

    [PostgresFact]
    public async Task AnImageCountsWithWhatIsStoredOfItNotWithWhatWasUploaded()
    {
        var alice = await Person("alice");
        await Upload(alice);
        var (upload, workspace) = (Noise(400), await PersonalWorkspace(alice));
        await PlanWith("storage_mb", 1);
        await LeaveRoom(workspace, upload.Length + 100);
        await Assert.ThrowsAsync<LimitReachedException>(() => social.Send(new UploadMediaCommand(alice, upload, null, null)));
        db.ChangeTracker.Clear();
        Assert.Equal(1, await db.MediaObjects.CountAsync());

        await PlanWith("storage_mb", null);
        var size = upload.Length + 100;
        using var small = With(("Storage:MaxFileBytes", $"{size}"), ("Media:MaxImageBytes", $"{size}"));
        var large = await Assert.ThrowsAsync<FileTooLargeException>(() => small.Send(new UploadMediaCommand(alice, upload, null, null)));
        Assert.Equal((413, "file-too-large", (long)size), (large.Status, large.Code, large.Extensions!["max"]));
        db.ChangeTracker.Clear();
        await social.Send(new UploadMediaCommand(alice, upload, null, null));
        Assert.True(await db.MediaObjects.MaxAsync(m => m.ByteLength) > 2 * upload.Length);
    }

    [PostgresFact]
    public async Task AnImageOnATeamsPostCountsForTheTeam()
    {
        var (alice, bob, dave) = (await Person("alice"), await Person("bob"), await Person("dave"));
        var t = await Research(alice, bob, dave);
        var personal = await PersonalWorkspace(bob);
        var first = await Upload(bob);
        await PostWithImage(bob, t.ProfileId, "For the team", first.Id);
        var size = await Stored(t.Workspace.Id);
        Assert.True(size > 0);

        var image = await Upload(bob);
        await PlanWith("storage_mb", 1);
        await LeaveRoom(t.Workspace.Id, size - 1);
        var full = await Assert.ThrowsAsync<LimitReachedException>(() => PostWithImage(bob, t.ProfileId, "One more", image.Id));
        Assert.StartsWith("This team has", full.Message);
        db.ChangeTracker.Clear();
        Assert.Equal(size, await Stored(personal));

        await LeaveRoom(t.Workspace.Id, size);
        await PostWithImage(bob, t.ProfileId, "One more", image.Id);
        Assert.Equal((0L, 1024 * 1024L), (await Stored(personal), await Stored(t.Workspace.Id)));
        // Its members see what it uses, whatever their role.
        Assert.Equal(1024 * 1024, (await social.Send(new GetFilesUsageQuery(dave, t.Slug))).StoredBytes);
        Assert.Equal(403, await Status(() => social.Send(new GetFilesUsageQuery(t.Agent, t.Slug))));
    }

    [PostgresFact]
    public async Task UploadsNoPostUsesAreCapped()
    {
        var (alice, bob) = (await Person("alice"), await Person("bob"));
        using var few = With(("Media:MaxImagesPerPost", "2"), ("Media:MaxUnattachedImages", "2"));
        var first = await Upload(alice, handlers: few);
        var key = Guid.NewGuid().ToString();
        var second = await few.Send(new UploadMediaCommand(alice, Png(), null, key));
        var refused = await Assert.ThrowsAsync<TooManyUnattachedImagesException>(() => Upload(alice, handlers: few));
        Assert.Equal((409, "too-many-unattached-images"), (refused.Status, refused.Code));
        Assert.Equal(2, refused.Extensions!["max"]);
        // A retry of an upload that succeeded still answers with it, and others have their own.
        Assert.Equal(second.Id, (await few.Send(new UploadMediaCommand(alice, Png(), null, key))).Id);
        await Upload(bob, handlers: few);
        await PostWithImage(alice, alice.Require(), "Used", first.Id, handlers: few);
        await Upload(alice, handlers: few);
    }

    [PostgresFact]
    public async Task AnObjectWhoseUploadNeverCommittedIsDeletedLater()
    {
        var alice = await Person("alice");
        var store = new MemoryObjectStore();
        using var objects = new SocialHandlers(db, accounts, configuration: Settings(Objects), objects: store);
        var kept = await Upload(alice, handlers: objects);
        Assert.Equal([$"media/{kept.Id:N}"], store.Keys);
        Assert.False(await db.PendingMediaDeletions.AnyAsync(), "a saved upload leaves the queue");

        // The object is stored, then the row can't be saved (here: its uploader is gone).
        await Assert.ThrowsAsync<DbUpdateException>(async () =>
        {
            var orphan = new Caxadia.Domain.MediaObject { UploaderId = "ws_nobody", ContentType = "image/png", Width = 1, Height = 1 };
            await objects.Service<MediaStore>().StoreAsync(orphan, Png(), default);
            db.MediaObjects.Add(orphan);
            await db.SaveChangesAsync();
        });
        db.ChangeTracker.Clear();
        Assert.Equal(2, store.Objects.Count);
        // Not at once: a slow upload may still be saving its row.
        Assert.True(await Run<MediaCleanupJob>(store, Objects));
        Assert.Equal(2, store.Objects.Count);
        await db.PendingMediaDeletions.ExecuteUpdateAsync(s => s.SetProperty(d => d.QueuedAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        var claimed = false;
        store.BeforeDelete = async key =>
        {
            // Another connection can see the committed lease before storage deletion begins.
            await using var other = NewDb();
            claimed = await other.PendingMediaDeletions.AnyAsync(d => d.StorageKey == key && d.QueuedAt > DateTimeOffset.UtcNow);
        };
        Assert.True(await Run<MediaCleanupJob>(store, Objects));
        Assert.True(claimed);
        Assert.Equal([$"media/{kept.Id:N}"], store.Keys);
        Assert.False(await db.PendingMediaDeletions.AnyAsync());
    }
}
