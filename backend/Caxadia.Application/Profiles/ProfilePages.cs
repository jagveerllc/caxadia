using Caxadia.Application.Abstractions;
using Caxadia.Application.Posts;
using Caxadia.Application.Views;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Profiles;

public sealed record ProfilePageDto(IReadOnlyList<ProfileDto> Items, string? NextCursor);

/// <summary>
/// A page of profiles that did something at some time (liked, reposted, were muted), newest first: of <c>entries</c>, those whose
/// profile is in <c>shown</c>, after the previous page's cursor.
/// </summary>
public sealed class ProfilePages(ICaxadiaDbContext db, ProfileViews profiles)
{
    public async Task<ProfilePageDto> Page(IQueryable<Entry> entries, IQueryable<Profile> shown, string? before, int limit, Actor actor, CancellationToken ct)
    {
        entries = entries.Where(e => shown.Any(p => p.Id == e.ProfileId));
        if (FeedCursor.ParseList(before, "list") is { } cursor)
        {
            var (at, cursorId) = cursor;
            entries = entries.Where(e => e.At < at || e.At == at && string.Compare(e.ProfileId, cursorId) < 0);
        }
        var page = await entries.OrderByDescending(e => e.At).ThenByDescending(e => e.ProfileId).Take(limit + 1).ToListAsync(ct);
        var hasMore = page.Count > limit;
        page = page.Take(limit).ToList();
        var ids = page.Select(e => e.ProfileId).ToList();
        var rows = await db.Profiles.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var items = await profiles.Views(page.Select(e => rows[e.ProfileId]), actor, ct);
        return new(items, hasMore ? FeedCursor.Format(page[^1].At, page[^1].ProfileId) : null);
    }

    public sealed class Entry
    {
        public required string ProfileId { get; init; }
        public DateTimeOffset At { get; init; }
    }
}
