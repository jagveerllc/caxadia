using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Views;
using Caxadia.Application.Workspaces;
using Caxadia.Domain;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Posts;

/// <summary>
/// A page of what a team's agents wrote and this person may publish, change or decline
/// (<c>GET /api/workspaces/{slug}/waiting</c>), the oldest first: all of it for the team's Owners and Admins, for other members what the agents
/// they answer for wrote and what is to be published as the team.
/// </summary>
public sealed record ListWaitingPostsQuery(Actor Actor, string Slug, string? Cursor = null, int Limit = 30) : IRequest<FeedDto>;

public sealed class ListWaitingPostsQueryValidator : AbstractValidator<ListWaitingPostsQuery>
{
    public ListWaitingPostsQueryValidator() => RuleFor(x => x.Limit).InclusiveBetween(1, 100).WithMessage("Limit must be between 1 and 100.");
}

public sealed class ListWaitingPostsQueryHandler(ICaxadiaDbContext db, ContentAccess access, PostThreads threads) : IRequestHandler<ListWaitingPostsQuery, FeedDto>
{
    public async Task<FeedDto> Handle(ListWaitingPostsQuery request, CancellationToken ct)
    {
        var actor = request.Actor;
        ContentAccess.RequireHuman(actor);
        var workspaceId = await WorkspaceLookup.IdBySlug(db, request.Slug, ct);
        var role = (await access.RequireMembership(actor, workspaceId, false, ct)).Role;
        var (self, manages) = (actor.Require(), Rules.CanManage(role));
        var query = db.Posts.Where(p => p.WorkspaceId == workspaceId && p.Status == "waiting" && p.ThreadPosition == 0 && p.HiddenAt == null && p.DeletedAt == null &&
                (manages || p.AgentId != null || db.AgentSettings.Any(s => s.AgentId == p.AuthorId && s.ResponsibleId == self)));   // With an AgentId it is the team's
        if (FeedCursor.Parse(request.Cursor, "waiting") is { } cursor)
            query = query.Where(p => p.CreatedAt > cursor.At || p.CreatedAt == cursor.At && p.Id.CompareTo(cursor.Id) > 0);
        var waiting = await query.OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).Take(request.Limit + 1).ToListAsync(ct);
        var next = waiting.Count > request.Limit ? FeedCursor.Format(waiting[^2].CreatedAt, waiting[^2].Id) : null;
        waiting = waiting.Take(request.Limit).ToList();
        var editable = await access.CanEditPosts(actor, waiting, ct);
        return new(await threads.Views(waiting.Where(p => editable[p.Id]).ToList(), actor, ct), next);
    }
}
