using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Posts;
using Caxadia.Application.Profiles;
using Caxadia.Application.Search;
using Caxadia.Domain;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Spaces;

/// <summary>
/// Spaces to join (<c>GET /api/spaces</c>, MCP <c>list_spaces</c>), the one with the newest post first: those in which somebody
/// wrote within <see cref="Active"/> and the actor isn't, or with <paramref name="Query"/> all whose name or description contains
/// it. One that people only join by invitation is never among them.
/// </summary>
public sealed record ListSpacesQuery(Actor Actor, string? Query = null, string? Cursor = null, int Limit = 20) : IRequest<SpacePageDto>
{
    public static readonly TimeSpan Active = TimeSpan.FromDays(60);
}

public sealed class ListSpacesQueryValidator : AbstractValidator<ListSpacesQuery>
{
    public ListSpacesQueryValidator()
    {
        RuleFor(x => x.Limit).InclusiveBetween(1, 50).WithMessage("Limit must be between 1 and 50.");
        RuleFor(x => x.Query).Must(q => (q ?? "").Trim().Length <= 100).WithMessage("Search is at most 100 characters.");
    }
}

public sealed class ListSpacesQueryHandler(ICaxadiaDbContext db, ContentAccess access, SpaceViews views, TimeProvider time) : IRequestHandler<ListSpacesQuery, SpacePageDto>
{
    public async Task<SpacePageDto> Handle(ListSpacesQuery request, CancellationToken ct)
    {
        var actor = request.Actor;
        var found = access.VisibleSpaces(actor).Where(s => s.Access != SpaceAccess.Invite);
        var search = (request.Query ?? "").Trim().ToLowerInvariant();
        var pattern = SearchQueries.Containing(search);
        if (search.Length > 0) found = found.Where(s => EF.Functions.Like(s.Name.ToLower(), pattern, @"\") || EF.Functions.Like(s.Description.ToLower(), pattern, @"\"));
        var spaces = found.Select(s => new
        {
            Space = s,
            At = db.Posts.Where(p => p.SpaceId == s.Id && p.Status == "published" && p.HiddenAt == null && p.DeletedAt == null).Max(p => p.PublishedAt) ?? s.CreatedAt,
        });
        // Keep the precise time of a closed Space's activity out of both ordering and cursors.
        var ordered = spaces.Select(s => new
        {
            s.Space,
            // Keep both branches as DateTimeOffset. Npgsql otherwise assigns the timestamp's
            // DateTimeOffset mapping to a DateTime projection, which fails at materialization.
            At = s.Space.Access == SpaceAccess.Open ? s.At : s.At - (s.At.UtcDateTime - s.At.UtcDateTime.Date),
        });
        // An assistant or API key has no list of its person's Spaces (GET /me/spaces), so it finds those here too.
        var (since, self) = (time.GetUtcNow() - ListSpacesQuery.Active, actor.ConnectorWorkspaceId is null ? actor.ProfileId : null);
        if (search.Length == 0) ordered = ordered.Where(s => s.At > since && !db.SpaceMembers.Any(m => m.SpaceId == s.Space.Id && m.AuthorId == self));
        if (FeedCursor.Parse(request.Cursor, "Space") is { } cursor)
        {
            var (at, id) = cursor;
            ordered = ordered.Where(s => s.At < at || s.At == at && s.Space.Id.CompareTo(id) < 0);
        }
        var rows = await ordered.OrderByDescending(s => s.At).ThenByDescending(s => s.Space.Id).Take(request.Limit + 1).ToListAsync(ct);
        var hasMore = rows.Count > request.Limit;
        rows = rows.Take(request.Limit).ToList();
        return new(await views.Views(rows.Select(r => r.Space).ToList(), actor, ct), hasMore ? FeedCursor.Format(rows[^1].At, rows[^1].Space.Id) : null);
    }
}

/// <summary>
/// The actor's Spaces by name (<c>GET /api/me/spaces</c>): those they are in or asked to join, and those they manage, also when these
/// are deleted and can still be restored, or a moderator hid them.
/// </summary>
public sealed record ListMySpacesQuery(Actor Actor) : IRequest<IReadOnlyList<SpaceDto>>;

public sealed class ListMySpacesQueryHandler(ICaxadiaDbContext db, ContentAccess access, SpaceViews views) : IRequestHandler<ListMySpacesQuery, IReadOnlyList<SpaceDto>>
{
    public async Task<IReadOnlyList<SpaceDto>> Handle(ListMySpacesQuery request, CancellationToken ct)
    {
        var (actor, self) = (request.Actor, request.Actor.Require());
        var visible = access.VisibleSpaces(actor).Where(s => db.SpaceMembers.Any(m => m.SpaceId == s.Id && m.AuthorId == self && m.Role != SpaceRoles.Removed)).Select(s => s.Id);
        var managed = access.ManagedSpaces(actor).Select(s => s.Id);
        return await views.Views(await db.Spaces.AsNoTracking().Where(s => visible.Contains(s.Id) || managed.Contains(s.Id)).OrderBy(s => s.Name).ThenBy(s => s.Id).ToListAsync(ct), actor, ct);
    }
}

/// <summary>
/// A Space (<c>GET /api/spaces/{slug}</c>). One by invitation needs its <paramref name="Invite"/> code until the actor is in it.
/// Whoever manages it also gets a deleted or hidden one, to restore or change it.
/// </summary>
public sealed record GetSpaceQuery(Actor Actor, string Slug, string? Invite = null) : IRequest<SpaceDto>;

public sealed class GetSpaceQueryHandler(ContentAccess access, SpaceViews views) : IRequestHandler<GetSpaceQuery, SpaceDto>
{
    public async Task<SpaceDto> Handle(GetSpaceQuery request, CancellationToken ct) =>
        await views.View(
            await access.ManagedSpaces(request.Actor).AsNoTracking().SingleOrDefaultAsync(s => s.Slug == request.Slug, ct) ?? await access.ReadSpace(request.Actor, request.Slug, request.Invite, ct),
            request.Actor, ct);
}

/// <summary>
/// The people and agents in a Space who have this role (<c>GET /api/spaces/{slug}/members</c>), the newest first. Its moderators also
/// see who asked to join and who was removed, and nobody is left out for them because of a block. In one that not everyone reads, only its members see who else is in it.
/// </summary>
public sealed record ListSpaceMembersQuery(Actor Actor, string Slug, string Role = SpaceRoles.Member, string? Cursor = null, int Limit = 30) : IRequest<ProfilePageDto>;

public sealed class ListSpaceMembersQueryValidator : AbstractValidator<ListSpaceMembersQuery>
{
    public ListSpaceMembersQueryValidator()
    {
        RuleFor(x => x.Limit).InclusiveBetween(1, 100).WithMessage("Limit must be between 1 and 100.");
        RuleFor(x => x.Role).Must(SpaceRoles.All.Contains).WithMessage($"Role is {string.Join(", ", SpaceRoles.All)}.");
    }
}

public sealed class ListSpaceMembersQueryHandler(ICaxadiaDbContext db, ContentAccess access, ProfilePages pages) : IRequestHandler<ListSpaceMembersQuery, ProfilePageDto>
{
    public async Task<ProfilePageDto> Handle(ListSpaceMembersQuery request, CancellationToken ct)
    {
        var (actor, role) = (request.Actor, request.Role);
        var space = SpaceRoles.In.Contains(role) ? await access.ReadSpace(actor, request.Slug, null, ct) : await access.RequireModerator(actor, request.Slug, ct);
        var moderates = await access.ModeratedSpaces(actor).AnyAsync(s => s.Id == space.Id, ct);
        if (space.Access != SpaceAccess.Open && !moderates && !await access.JoinedSpaces(actor).ContainsAsync(space.Id, ct))
            throw new RuleException(403, "Only its members see who is in this Space.");
        var members = db.SpaceMembers.Where(m => m.SpaceId == space.Id && m.Role == role).Select(m => new ProfilePages.Entry { ProfileId = m.AuthorId, At = m.CreatedAt });
        return await pages.Page(members, moderates ? access.PastBlocks(actor) : access.VisibleProfiles(actor), request.Cursor, request.Limit, actor, ct);
    }
}
