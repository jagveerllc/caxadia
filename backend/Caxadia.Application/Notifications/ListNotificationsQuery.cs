using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Posts;
using Caxadia.Application.Views;
using FluentValidation;
using Jagveer.Platform.Contracts.Notifications;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Notifications;

/// <summary>
/// An entry of the notifications page, with what a program needs beside it. <c>Actor</c> is who did it (for a reply, quote
/// or mention, the profile the post was published as); <c>AddresseeId</c> is the profile it was addressed to: the recipient
/// itself, or the team profile or team agent it was fanned out from, and <c>WorkspaceId</c> that team (null when addressed
/// to the recipient itself).
/// </summary>
public sealed record NotificationDto(Guid Id, string Text, DateTimeOffset CreatedAt, DateTimeOffset? ReadAt) : NotificationItem(Id, Text, CreatedAt, ReadAt)
{
    public required string Kind { get; init; }
    public required ProfileDto Actor { get; init; }
    public required string AddresseeId { get; init; }
    public Guid? WorkspaceId { get; init; }
    public Guid? PostId { get; init; }
    public PostDto? Post { get; init; }                                      // The post it is about, as this viewer reads it
    public NotificationGroupDto? Group { get; init; }                        // Several of what is grouped: likes, for example
}
public sealed record NotificationPageDto(IReadOnlyList<NotificationDto> Items, string? NextCursor);

/// <summary>
/// The likes, reposts or follows that one entry stands for. <c>Count</c> is how many there are (one per actor),
/// <c>Actors</c> the newest of them (up to <see cref="ListNotificationsQuery.GroupActors"/>, newest first, so the first is
/// the entry's <c>Actor</c>) and <c>Unread</c> how many of them are unread.
/// </summary>
public sealed record NotificationGroupDto(int Count, IReadOnlyList<ProfileDto> Actors, int Unread);

/// <summary>
/// A page of the actor's notifications, newest first (<c>GET /api/notifications</c>, MCP <c>read_notifications</c>):
/// <c>Limit</c> (default 30, at most 100) after the previous page's <c>Cursor</c>, optionally only some
/// <c>Kinds</c> (<see cref="KnownKinds"/>) or only unread ones. Notifications from blocked (either way) or muted
/// profiles, about posts the actor can no longer read, or for a team it has left are not shown. One about a post carries
/// that post's view. Each group of likes, reposts or follows (<c>Notification.GroupId</c>) is one entry, at its newest
/// notification; the group is made of the notifications the other filters keep, and an entry is unread while any of them is.
/// </summary>
public sealed record ListNotificationsQuery(Actor Actor, string? Cursor = null, int Limit = 30, IReadOnlyList<string>? Kinds = null, bool Unread = false) : IRequest<NotificationPageDto>
{
    public static readonly IReadOnlySet<string> KnownKinds = new HashSet<string> { "follow", "like", "repost", "coming", "reply", "conversation", "mention", "quote", "event_changed", "article", "waiting", "comment", "approved", "declined", "space_request", "space_accepted", "space_yours", "export_ready" };
    // How many of a group's actors an entry names.
    public const int GroupActors = 3;
}

public sealed class ListNotificationsQueryValidator : AbstractValidator<ListNotificationsQuery>
{
    public ListNotificationsQueryValidator()
    {
        RuleFor(x => x.Limit).InclusiveBetween(1, 100).WithMessage("Limit must be between 1 and 100.");
        RuleFor(x => x.Kinds).Must(kinds => kinds is null || kinds.Count is > 0 and <= 20 && kinds.All(ListNotificationsQuery.KnownKinds.Contains))
            .WithMessage($"Unknown notification kind; use {string.Join(", ", ListNotificationsQuery.KnownKinds)}.");
    }
}

public sealed class ListNotificationsQueryHandler(ICaxadiaDbContext db, ContentAccess access, ProfileViews profiles, PostViews posts) : IRequestHandler<ListNotificationsQuery, NotificationPageDto>
{
    public async Task<NotificationPageDto> Handle(ListNotificationsQuery request, CancellationToken ct)
    {
        var (actor, limit) = (request.Actor, request.Limit);
        var kept = NotificationAccess.Visible(db, access, actor);
        if (actor.ConnectorWorkspaceId is { } selected)
            kept = kept.Where(n => db.Workspaces.Any(w => w.Id == selected && w.ProfileId == n.AddresseeId));
        if (request.Kinds is { } kinds)
        {
            var wanted = kinds.Distinct().ToList();
            kept = kept.Where(n => wanted.Contains(n.Kind));
        }
        if (request.Unread) kept = kept.Where(n => n.ReadAt == null);
        // A group's entry is its newest kept notification.
        var notifications = NotificationAccess.GroupHeads(kept);
        if (FeedCursor.Parse(request.Cursor, "notification") is { } cursor)
        {
            var (at, cursorId) = cursor;
            notifications = notifications.Where(n => n.CreatedAt < at || n.CreatedAt == at && n.Id.CompareTo(cursorId) < 0);
        }
        var rows = await notifications.AsNoTracking().OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id).Take(limit + 1).ToListAsync(ct);
        var hasMore = rows.Count > limit;
        rows = rows.Take(limit).ToList();
        // Each group's size, unread rows and newest actors, as the same filters keep them (one query each per page).
        var groupIds = rows.Where(n => n.GroupId != null).Select(n => n.GroupId).Distinct().ToList();
        var stats = groupIds.Count == 0 ? [] : await kept.Where(n => groupIds.Contains(n.GroupId)).GroupBy(n => n.GroupId)
            .Select(g => new { Key = g.Key!.Value, Count = g.Count(), Unread = g.Count(n => n.ReadAt == null) }).ToListAsync(ct);
        var headIds = rows.Where(n => n.GroupId != null).Select(n => n.Id).ToList();
        var samples = groupIds.Count == 0 ? [] : await db.Notifications.Where(h => headIds.Contains(h.Id))
            .SelectMany(h => kept.Where(m => m.GroupId == h.GroupId).OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).Take(ListNotificationsQuery.GroupActors)
                .Select(m => new { Key = h.GroupId!.Value, m.ActorId, m.CreatedAt, m.Id }))
            .ToListAsync(ct);
        var sampleActors = samples.GroupBy(s => s.Key).ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id, GuidOrder.Instance).Select(s => s.ActorId).ToList());
        // One view per distinct actor profile on the page (every one passed VisibleProfiles above), and the names of the
        // reader, their teams and agents.
        var actorIds = rows.Select(r => r.ActorId).Concat(samples.Select(s => s.ActorId)).ToHashSet();
        var addresseeIds = rows.Select(r => r.AddresseeId).ToHashSet();
        var teamIds = rows.Where(r => r.WorkspaceId != null).Select(r => r.WorkspaceId!.Value).ToHashSet();
        var named = await db.Profiles.AsNoTracking().Where(p => actorIds.Contains(p.Id) || addresseeIds.Contains(p.Id)).ToListAsync(ct);
        var addressees = named.ToDictionary(p => p.Id);
        var spaceIds = rows.Where(r => r.SpaceId != null).Select(r => r.SpaceId!.Value).ToHashSet();
        var spaces = spaceIds.Count == 0 ? [] : await db.Spaces.AsNoTracking().Where(s => spaceIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
        var teams = teamIds.Count == 0 ? [] : await db.Workspaces.AsNoTracking().Where(w => teamIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, ct);
        var actors = (await profiles.Views(named.Where(p => actorIds.Contains(p.Id)).ToList(), actor, ct)).ToDictionary(p => p.Id);
        // The posts they are about, viewed as one batch. NotificationAccess already let only readable ones through, and what
        // was declined is for the agent that wrote it, while it is.
        var postIds = rows.Where(n => n.PostId != null).Select(n => n.PostId!.Value).Distinct().ToList();
        List<Domain.Post> readable = postIds.Count == 0 ? [] : [
            .. await access.VisiblePosts(actor).Where(p => postIds.Contains(p.Id)).ToListAsync(ct),
            .. await db.Posts.Where(p => postIds.Contains(p.Id) && p.Status == "declined" && p.HiddenAt == null && p.DeletedAt == null && (p.AgentId ?? p.AuthorId) == actor.ProfileId).ToListAsync(ct),
        ];
        var postViews = (await posts.Views(readable, actor, ct)).ToDictionary(p => p.Id);
        var groups = stats.ToDictionary(g => g.Key, g => new NotificationGroupDto(g.Count,
            sampleActors.GetValueOrDefault(g.Key, []).Where(actors.ContainsKey).Select(id => actors[id]).ToList(), g.Unread));
        var items = rows.Where(n => actors.ContainsKey(n.ActorId) && addressees.ContainsKey(n.AddresseeId)).Select(n =>
        {
            var group = n.GroupId is { } groupId ? groups.GetValueOrDefault(groupId) : null;
            var post = n.PostId is { } postId ? postViews.GetValueOrDefault(postId) : null;
            var said = NotificationText.Of(n, group is { Actors.Count: > 0 } ? group.Actors : [actors[n.ActorId]], group?.Count ?? 1, addressees[n.AddresseeId],
                n.WorkspaceId is { } team ? teams.GetValueOrDefault(team) : null, n.SpaceId is { } space ? spaces.GetValueOrDefault(space) : null, post);
            return new NotificationDto(n.Id, said.Text, n.CreatedAt, group is { Unread: > 0 } ? null : n.ReadAt)
            {
                By = n.Kind == "export_ready" ? null : actors[n.ActorId].Shown(), Quote = said.Quote, Place = said.Place, Url = said.Url,
                Kind = n.Kind, Actor = actors[n.ActorId], AddresseeId = n.AddresseeId, WorkspaceId = n.WorkspaceId, PostId = n.PostId, Post = post, Group = group,
            };
        }).ToList();
        return new(items, hasMore ? FeedCursor.Format(rows[^1].CreatedAt, rows[^1].Id) : null);
    }

    // PostgreSQL's uuid order (byte by byte), which Guid's own comparison doesn't follow, for ties broken in memory.
    private sealed class GuidOrder : IComparer<Guid>
    {
        public static readonly GuidOrder Instance = new();
        public int Compare(Guid x, Guid y) => string.CompareOrdinal(x.ToString("N"), y.ToString("N"));
    }
}

/// <summary>
/// How many entries of the actor's page are unread and came after they last opened it (<c>GET /api/notifications/count</c>),
/// counting at most <see cref="Cap"/> (the bar shows 99+ beyond 99).
/// </summary>
public sealed record CountNewNotificationsQuery(Actor Actor) : IRequest<int>
{
    public const int Cap = 100;
}

public sealed class CountNewNotificationsQueryHandler(ICaxadiaDbContext db, ContentAccess access) : IRequestHandler<CountNewNotificationsQuery, int>
{
    public Task<int> Handle(CountNewNotificationsQuery request, CancellationToken ct)
    {
        var self = request.Actor.Require();
        var fresh = NotificationAccess.Visible(db, access, request.Actor)
            .Where(n => n.ReadAt == null && !db.Authors.Any(p => p.Id == self && p.NotificationsSeenAt >= n.CreatedAt));
        return NotificationAccess.GroupHeads(fresh).Take(CountNewNotificationsQuery.Cap).CountAsync(ct);
    }
}
