using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Views;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Posts;

/// <summary>The comments on a team's draft, the oldest first (<c>GET /api/posts/{id}/comments</c>).</summary>
public sealed record ListDraftCommentsQuery(Actor Actor, Guid PostId, string? Cursor = null, int Limit = 50) : IRequest<DraftCommentPageDto>;

public sealed class ListDraftCommentsQueryValidator : AbstractValidator<ListDraftCommentsQuery>
{
    public ListDraftCommentsQueryValidator() => RuleFor(x => x.Limit).InclusiveBetween(1, 100).WithMessage("Limit must be between 1 and 100.");
}

public sealed class ListDraftCommentsQueryHandler(ICaxadiaDbContext db, DraftComments comments, ProfileViews profiles) : IRequestHandler<ListDraftCommentsQuery, DraftCommentPageDto>
{
    public async Task<DraftCommentPageDto> Handle(ListDraftCommentsQuery request, CancellationToken ct)
    {
        var (actor, limit) = (request.Actor, request.Limit);
        await comments.Draft(actor, request.PostId, ct);
        var query = comments.On(actor, [request.PostId]);
        if (FeedCursor.Parse(request.Cursor, "comment") is { } cursor)
        {
            var (at, cursorId) = cursor;
            query = query.Where(c => c.CreatedAt > at || c.CreatedAt == at && c.Id.CompareTo(cursorId) > 0);
        }
        var rows = await query.AsNoTracking().OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).Take(limit + 1).ToListAsync(ct);
        var more = rows.Count > limit;
        if (more) rows.RemoveAt(limit);
        var writers = rows.Select(c => c.AuthorId).Distinct().ToList();
        var authors = (await profiles.Views(await db.Profiles.Where(p => writers.Contains(p.Id)).ToListAsync(ct), actor, ct)).ToDictionary(p => p.Id);
        return new([.. rows.Select(c => new DraftCommentDto(c.Id, authors[c.AuthorId], c.Body, c.CreatedAt, c.AuthorId == actor.ProfileId))],
            more ? FeedCursor.Format(rows[^1].CreatedAt, rows[^1].Id) : null);
    }
}
