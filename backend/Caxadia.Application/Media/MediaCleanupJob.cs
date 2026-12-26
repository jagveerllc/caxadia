using Caxadia.Application.Abstractions;
using Caxadia.Application.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Caxadia.Application.Media;

/// <summary>
/// Expires deleted images and abandoned uploads in a single statement. Only an earlier
/// committed deletion can remove a stored object, so a rollback never restores a row without its bytes.
/// </summary>
public sealed class MediaCleanupJob(IOptions<MediaOptions> options, TimeProvider time, ILogger<MediaCleanupJob> logger) : IRecurringJob
{
    public const int BatchSize = 500;
    public static readonly TimeSpan DeletedGrace = TimeSpan.FromHours(1);
    public bool ClaimsOwnWork => true;
    public string Name => "media-cleanup";
    public TimeSpan Interval => TimeSpan.FromMinutes(15);

    public async Task RunAsync(IServiceProvider scope, CancellationToken ct)
    {
        var db = scope.GetRequiredService<ICaxadiaDbContext>();
        var now = time.GetUtcNow();
        await Drain(db, scope.GetRequiredService<MediaStore>(), now, ct);

        // Selection locks the eligible version. A concurrent attachment that already has the
        // row wins. A later attachment cannot update a deleted row and its whole save rolls back.
        var hours = options.Value.UnattachedHours;
        var queued = await db.Database.ExecuteSqlAsync($"""
            WITH due AS (
                SELECT "Id" FROM "MediaObjects"
                WHERE ("DeletedAt" < {now - DeletedGrace})
                   OR ({hours} > 0 AND "DeletedAt" IS NULL AND "PostId" IS NULL
                       AND "CreatedAt" < {now.AddHours(-hours)})
                ORDER BY "CreatedAt", "Id"
                LIMIT {BatchSize} FOR UPDATE SKIP LOCKED
            ), removed AS (
                DELETE FROM "MediaObjects" m USING due WHERE m."Id" = due."Id"
                RETURNING m."StorageKey"
            )
            INSERT INTO "PendingMediaDeletions" ("StorageKey", "QueuedAt")
            SELECT "StorageKey", {now} FROM removed WHERE "StorageKey" IS NOT NULL
            ON CONFLICT DO NOTHING
            """, ct);
        // MediaBlobs are removed by the cascading foreign key in the same statement.
        if (queued > 0) logger.LogInformation("Queued {Count} orphaned media objects for deletion", queued);
    }

    private static async Task Drain(ICaxadiaDbContext db, MediaStore store, DateTimeOffset now, CancellationToken ct)
    {
        // Claim and commit before the first storage request. QueuedAt is the next eligible time,
        // so cancellation or a lost worker leaves the batch retryable without a transaction or connection.
        var lease = now.AddHours(1);
        var keys = await db.Database.SqlQuery<string>($"""
            WITH due AS (
                SELECT "StorageKey" FROM "PendingMediaDeletions"
                WHERE "QueuedAt" <= {now}
                ORDER BY "QueuedAt", "StorageKey"
                LIMIT {BatchSize} FOR UPDATE SKIP LOCKED
            )
            UPDATE "PendingMediaDeletions" p SET "QueuedAt" = {lease}
            FROM due WHERE p."StorageKey" = due."StorageKey"
            RETURNING p."StorageKey" AS "Value"
            """).ToListAsync(ct);
        if (keys.Count == 0) return;

        // Upload keys are immutable and unique to one server-generated image ID. Double-check
        // ownership anyway, including for an upload that lost an idempotency race.
        var owned = await db.MediaObjects.Where(m => m.StorageKey != null && keys.Contains(m.StorageKey))
            .Select(m => m.StorageKey).ToHashSetAsync(ct);
        var finished = new List<string>();
        foreach (var key in keys)
            if (owned.Contains(key) || await store.TryDeleteObjectAsync(key, ct))
                finished.Add(key);
        var claimed = db.PendingMediaDeletions.Where(d => d.QueuedAt == lease);
        await claimed.Where(d => finished.Contains(d.StorageKey)).ExecuteDeleteAsync(ct);
        // Rotate failed deletes to the back of the queue so other objects still make progress.
        if (finished.Count != keys.Count)
            await claimed.Where(d => keys.Contains(d.StorageKey)).ExecuteUpdateAsync(s => s.SetProperty(d => d.QueuedAt, now), ct);
    }
}
