using Caxadia.Application.Abstractions;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Posts;

/// <summary>Everyone who changes a post, and the scheduled job, take turns on its row.</summary>
internal static class PostVersion
{
    public static async Task Lock(ICaxadiaDbContext db, Guid id, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"""
            SELECT "Id" FROM "Posts" WHERE "Id" = {id} FOR UPDATE
            """, ct);
        // A caller such as Chat can have read the post before taking the lock.
        var entry = db.ChangeTracker.Entries<Post>().FirstOrDefault(e => e.Entity.Id == id);
        if (entry is not null) await entry.ReloadAsync(ct);
    }

    public static void Check(Post post, DateTimeOffset? expected)
    {
        if (expected is { } version && Microseconds(version) != Microseconds(post.UpdatedAt))
            throw new RuleException(409, "It changed in the meantime. Review the latest version before saving.");
    }

    // PostgreSQL stores microseconds. Even two edits in a single clock tick need distinct versions.
    public static DateTimeOffset Next(Post post, DateTimeOffset now) =>
        Microseconds(now) > Microseconds(post.UpdatedAt) ? now : post.UpdatedAt.AddTicks(10);

    private static long Microseconds(DateTimeOffset value) => value.UtcTicks / 10;
}
