using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Views;
using Caxadia.Application.Workspaces;
using Caxadia.Domain;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Posts;

/// <summary>What the posts of a period got together.</summary>
public sealed record TeamTotalsDto(int Posts, long Reads, int Likes, int Reposts, int Replies, int Quotes);

/// <summary>A page of a team's posts, the newest first. The first page has the totals of all of them.</summary>
public sealed record TeamResultsDto(TeamTotalsDto? Totals, IReadOnlyList<PostDto> Items, string? NextCursor);

/// <summary>
/// How the posts and articles that a team and its agents published in the last <paramref name="Days"/> days did
/// (<c>GET /api/workspaces/{slug}/results</c>), for the people who may publish as the team. What they answered to others isn't
/// among them, and the numbers are the ones this person sees under each post.
/// </summary>
public sealed record GetTeamResultsQuery(Actor Actor, string Slug, int Days = 30, string? Cursor = null, int Limit = 20) : IRequest<TeamResultsDto>;

public sealed class GetTeamResultsQueryValidator : AbstractValidator<GetTeamResultsQuery>
{
    public GetTeamResultsQueryValidator()
    {
        RuleFor(x => x.Days).InclusiveBetween(1, 365).WithMessage("Days must be between 1 and 365.");
        RuleFor(x => x.Limit).InclusiveBetween(1, 50).WithMessage("Limit must be between 1 and 50.");
    }
}

public sealed class GetTeamResultsQueryHandler(ICaxadiaDbContext db, ContentAccess access, PostViews views, TimeProvider time) : IRequestHandler<GetTeamResultsQuery, TeamResultsDto>
{
    public async Task<TeamResultsDto> Handle(GetTeamResultsQuery request, CancellationToken ct)
    {
        var actor = request.Actor;
        ContentAccess.RequireHuman(actor);
        var workspaceId = await WorkspaceLookup.IdBySlug(db, request.Slug, ct);
        if (!Rules.CanPublish((await access.RequireMembership(actor, workspaceId, false, ct)).Role))
            throw new RuleException(403, "Only those who can publish as the team see its results.");

        var since = time.GetUtcNow().AddDays(-request.Days);
        var posts = access.VisiblePosts(actor).Where(p => p.WorkspaceId == workspaceId && p.ReplyToId == null && p.PublishedAt >= since &&
            db.Authors.Any(a => a.Id == p.AuthorId && a.WorkspaceId == workspaceId));   // Not what a member wrote under their own name
        var page = posts;
        if (FeedCursor.Parse(request.Cursor, "results") is { } cursor)
        {
            var (at, id) = cursor;
            page = page.Where(p => p.PublishedAt < at || p.PublishedAt == at && p.Id.CompareTo(id) < 0);
        }
        var rows = await page.OrderByDescending(p => p.PublishedAt).ThenByDescending(p => p.Id).Take(request.Limit + 1).ToListAsync(ct);
        var more = rows.Count > request.Limit;
        rows = rows.Take(request.Limit).ToList();
        return new(request.Cursor is null ? await Totals(posts, actor, ct) : null, await views.Views(rows, actor, ct),
            more ? FeedCursor.Format(rows[^1].PublishedAt!.Value, rows[^1].Id) : null);
    }

    // Counted as PostViews counts them for one post.
    private async Task<TeamTotalsDto> Totals(IQueryable<Post> posts, Actor actor, CancellationToken ct)
    {
        var ids = posts.Select(p => p.Id);
        var (suspended, visible) = (access.Suspended(), access.VisiblePosts(actor));
        var reactions = await db.Reactions.Where(r => (r.Kind == "like" || r.Kind == "repost") && ids.Contains(r.PostId) && !suspended.Any(i => i.Id == r.ProfileId))
            .GroupBy(r => r.Kind).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        return new(await posts.CountAsync(ct), await db.PostReads.Where(r => ids.Contains(r.PostId)).SumAsync(r => (long)r.Count, ct),
            reactions.GetValueOrDefault("like"), reactions.GetValueOrDefault("repost"),
            await visible.CountAsync(r => r.ReplyToId != null && r.ThreadPosition == 0 && ids.Contains(r.ReplyToId.Value), ct),
            await visible.CountAsync(q => q.QuoteOfId != null && ids.Contains(q.QuoteOfId.Value), ct));
    }
}
