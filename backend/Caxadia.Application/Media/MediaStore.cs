using Caxadia.Application.Abstractions;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Caxadia.Application.Media;

/// <summary>
/// Stores media bytes with the configured provider and reads them back from wherever they are:
/// an image keeps its place when the provider changes later (a <see cref="MediaBlob"/> is always
/// readable; an object needs the store).
/// </summary>
public sealed class MediaStore(ICaxadiaDbContext db, IOptions<StorageOptions> options, IObjectStore objects, TimeProvider time, ILogger<MediaStore> logger)
{
    /// <summary>How long an upload has to save its row before the cleanup job may delete the object it stored.</summary>
    public static readonly TimeSpan UploadGrace = TimeSpan.FromHours(1);

    /// <summary>Where a new image's object goes, named by its id.</summary>
    public static string KeyFor(MediaObject media) => $"media/{media.Id:N}";

    /// <summary>
    /// Stores the bytes: an object now, or a blob row saved with the caller's SaveChanges (database). Call it outside a
    /// transaction. An object is first queued for deletion, committed at once and due after <see cref="UploadGrace"/>; the
    /// caller's SaveChanges takes it off the queue with the row that names it. So when the save never comes (a failure, a
    /// client that went away, a process that died) the cleanup job deletes the object.
    /// </summary>
    /// <exception cref="FileTooLargeException">The image takes more than <c>Storage:MaxFileBytes</c>.</exception>
    public async Task StoreAsync(MediaObject media, byte[] content, CancellationToken cancellationToken)
    {
        if (content.LongLength > options.Value.MaxFileBytes) throw new FileTooLargeException(options.Value.MaxFileBytes, "The image, once it is ready to store,");
        media.ByteLength = content.LongLength;
        if (options.Value.UsesObjects)
        {
            var key = KeyFor(media);
            var due = time.GetUtcNow() + UploadGrace;
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "PendingMediaDeletions" ("StorageKey", "QueuedAt") VALUES ({key}, {due}) ON CONFLICT ("StorageKey") DO UPDATE SET "QueuedAt" = {due}
                """, cancellationToken);
            await PutAsync(key, content, media.ContentType, cancellationToken);
            media.StorageKey = key;
            db.PendingMediaDeletions.Entry(new PendingMediaDeletion { StorageKey = key, QueuedAt = due }).State = EntityState.Deleted;
        }
        else
        {
            media.StorageKey = null;
            db.MediaBlobs.Add(new MediaBlob { MediaId = media.Id, Bytes = content });
        }
    }

    public async Task<Stream> OpenReadAsync(MediaObject media, CancellationToken cancellationToken)
    {
        if (media.StorageKey is { } key)
            return await objects.OpenReadAsync(key, cancellationToken);
        var bytes = await db.MediaBlobs.AsNoTracking().Where(b => b.MediaId == media.Id).Select(b => b.Bytes).SingleOrDefaultAsync(cancellationToken);
        return bytes is null
            ? throw new StorageUnavailableException("The image's content is missing.")
            : new MemoryStream(bytes, writable: false);
    }

    private async Task PutAsync(string key, byte[] content, string contentType, CancellationToken cancellationToken)
    {
        using var body = new MemoryStream(content, writable: false);
        await objects.PutAsync(key, body, contentType, cancellationToken);
    }

    /// <summary>
    /// Deletes a stored object. Best effort: false (logged) when the store fails, so the caller keeps the row and
    /// tries again later. Deleting a missing object succeeds.
    /// </summary>
    public async Task<bool> TryDeleteObjectAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            await objects.DeleteAsync(key, cancellationToken);
            return true;
        }
        catch (StorageUnavailableException ex)
        {
            logger.LogWarning("Couldn't delete stored media {StorageKey}; trying again at the next cleanup: {Message}", key, ex.Message);
            return false;
        }
    }
}
