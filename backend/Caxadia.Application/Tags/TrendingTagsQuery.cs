using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Tags;

/// <summary>
/// The tags most people and teams used in the last 24 hours (<c>GET /api/tags/trending</c>, MCP
/// <c>list_trending_tags</c>), for Explore. Counted only from posts anyone signed in may read, whoever asks:
/// <c>ContentAccess.VisiblePosts</c> for an anonymous reader (published, not hidden or deleted, audience <c>instance</c>,
/// an active author), so a team-only post's tags never show. A tag is ranked by its distinct workspaces (a person, or a
/// team with its agents, counts once) and needs two of them; then by posts. The instance's list is computed at most once
/// a minute per process; the viewer's muted tags and single muted words are then left out.
/// </summary>
public sealed record TrendingTagsQuery(Actor Actor) : IRequest<IReadOnlyList<TrendingTagDto>>;

public sealed class TrendingTagsQueryHandler(ICaxadiaDbContext db, ContentAccess access, MutedWords muted, TrendingTagsCache cache, TimeProvider time)
    : IRequestHandler<TrendingTagsQuery, IReadOnlyList<TrendingTagDto>>
{
    public const int Shown = 10, MinimumAuthors = 2;
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    public async Task<IReadOnlyList<TrendingTagDto>> Handle(TrendingTagsQuery request, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var tags = cache.Get(now) ?? cache.Set(now, await Compute(now, ct));
        var mutes = await muted.For(request.Actor, ct);
        return tags.Where(t => !mutes.MutesTag(t.Tag)).Take(Shown).ToList();
    }

    // The ranking, with room for a viewer's mutes. Agents and humans alike see the instance's list.
    public async Task<IReadOnlyList<TrendingTagDto>> Compute(DateTimeOffset now, CancellationToken ct)
    {
        var since = now - Window;
        var readable = access.VisiblePosts(Actor.Anonymous).Where(p => p.PublishedAt >= since);
        return await db.PostTags.Join(readable, t => t.PostId, p => p.Id, (t, p) => new { t.Tag, p.WorkspaceId })
            .GroupBy(x => x.Tag)
            .Select(g => new { Tag = g.Key, Authors = g.Select(x => x.WorkspaceId).Distinct().Count(), Posts = g.Count() })
            .Where(g => g.Authors >= MinimumAuthors)
            .OrderByDescending(g => g.Authors).ThenByDescending(g => g.Posts).ThenBy(g => g.Tag)
            .Take(Shown * 3)
            .Select(g => new TrendingTagDto(g.Tag, g.Authors, g.Posts))
            .ToListAsync(ct);
    }
}

/// <summary>The instance's trending tags, kept for a minute (a singleton: one per process).</summary>
public sealed class TrendingTagsCache
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);
    private (DateTimeOffset At, IReadOnlyList<TrendingTagDto> Tags)? entry;
    private readonly Lock gate = new();

    public IReadOnlyList<TrendingTagDto>? Get(DateTimeOffset now)
    {
        lock (gate) return entry is { } e && now - e.At < Lifetime && now >= e.At ? e.Tags : null;
    }

    public IReadOnlyList<TrendingTagDto> Set(DateTimeOffset now, IReadOnlyList<TrendingTagDto> tags)
    {
        lock (gate) entry = (now, tags);
        return tags;
    }
}
