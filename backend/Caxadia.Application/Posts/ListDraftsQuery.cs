using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Views;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Posts;

/// <summary>
/// A page of the drafts the actor can edit (<c>GET /api/drafts</c>), last edited first, each with the rest of its thread: its own
/// (an agent only while it is a publishing member) and its teams' (as a publishing member). Scheduled drafts are among them (with
/// their <c>publishAt</c>), except for a credential with only the drafts scope.
/// </summary>
public sealed record ListDraftsQuery(Actor Actor, string? Cursor = null, int Limit = 30) : IRequest<FeedDto>
{
    // Apply the requested ID before paging. A draft from an older page still needs the same access checks.
    public Guid? Id { get; init; }
}

public sealed class ListDraftsQueryValidator : AbstractValidator<ListDraftsQuery>
{
    public ListDraftsQueryValidator() => RuleFor(x => x.Limit).InclusiveBetween(1, 100).WithMessage("Limit must be between 1 and 100.");
}

public sealed class ListDraftsQueryHandler(ICaxadiaDbContext db, ContentAccess access, PostThreads threads) : IRequestHandler<ListDraftsQuery, FeedDto>
{
    public async Task<FeedDto> Handle(ListDraftsQuery request, CancellationToken ct)
    {
        var actor = request.Actor;
        var self = actor.Require();
        // A suspended actor edits nothing, and nobody edits as such a profile (CanEdit).
        if (await access.IsSuspended(self, ct)) return new([], null);
        var active = access.ActiveProfiles();
        var drafts = db.Posts.Where(p => p.ThreadPosition == 0);
        if (actor.IsScoped)
        {
            // A scheduled draft is publishing, which the drafts scope alone doesn't cover (CanEditPost).
            var (post, article, any) = (actor.Scopes.Contains("post"), actor.Scopes.Contains("article"), actor.Scopes.Contains("drafts"));
            drafts = drafts.Where(p => (p.Kind == "article" ? article : post) || any && p.PublishAt == null);
        }
        if (request.Id is { } id) drafts = drafts.Where(p => p.Id == id);
        if (actor.ConnectorWorkspaceId is { } selected) drafts = drafts.Where(p => p.WorkspaceId == selected);
        if (FeedCursor.Parse(request.Cursor, "drafts") is { } cursor)
            drafts = drafts.Where(p => p.UpdatedAt < cursor.At || p.UpdatedAt == cursor.At && p.Id.CompareTo(cursor.Id) < 0);
        var authors = access.EditableAuthors(actor);
        var rows = await drafts.Where(p => p.Status == "draft" && p.HiddenAt == null && p.DeletedAt == null &&
                active.Any(a => a.Id == p.AuthorId) && authors.Any(a => a.Id == p.AuthorId))
            .OrderByDescending(p => p.UpdatedAt).ThenByDescending(p => p.Id).Take(request.Limit + 1).ToListAsync(ct);
        var next = rows.Count > request.Limit ? FeedCursor.Format(rows[^2].UpdatedAt, rows[^2].Id) : null;
        rows = rows.Take(request.Limit).ToList();
        var editable = await access.CanEditPosts(actor, rows, ct);   // Not what somebody wrote for a team they left
        return new(await threads.Views(rows.Where(p => editable[p.Id]).ToList(), actor, ct), next);
    }
}
