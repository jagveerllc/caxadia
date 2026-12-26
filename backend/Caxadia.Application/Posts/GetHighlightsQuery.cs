using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Tags;
using Caxadia.Application.Views;
using Caxadia.Domain;
using FluentValidation;
using Jagveer.Platform.Contracts.Accounts;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Posts;

/// <summary>
/// What a person missed in their Home feed (<c>GET /api/feed/highlights</c>, and the summary by email): of the first posts that
/// the profiles they follow published since then, and those of their Spaces and their teams' conversations, the ones with the most replies,
/// likes and reposts. Nothing of their own, and nothing by someone or with a word they muted.
/// </summary>
public sealed record GetHighlightsQuery(Actor Actor, DateTimeOffset Since, DateTimeOffset? Until = null, int Limit = 3) : IRequest<IReadOnlyList<PostDto>>
{
    /// <summary>Nobody reads up on more, however long they were away.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromDays(14);
}

public sealed class GetHighlightsQueryValidator : AbstractValidator<GetHighlightsQuery>
{
    public GetHighlightsQueryValidator() => RuleFor(x => x.Limit).InclusiveBetween(1, 10).WithMessage("Limit must be between 1 and 10.");
}

public sealed class GetHighlightsQueryHandler(ICaxadiaDbContext db, ContentAccess access, PostViews views, MutedWords muted, TimeProvider time) : IRequestHandler<GetHighlightsQuery, IReadOnlyList<PostDto>>
{
    public async Task<IReadOnlyList<PostDto>> Handle(GetHighlightsQuery request, CancellationToken ct)
    {
        var (actor, self) = (request.Actor, request.Actor.Require());
        var until = request.Until ?? time.GetUtcNow();
        var since = request.Since > until - GetHighlightsQuery.Longest ? request.Since : until - GetHighlightsQuery.Longest;
        var candidates = db.Posts.Where(p => p.ReplyToId == null && p.Status == "published" && p.HiddenAt == null && p.DeletedAt == null && p.PublishedAt >= since && p.PublishedAt < until);
        var followed = db.ProfileRelations.Where(r => r.SourceId == self && r.Kind == RelationKinds.Follow).Select(r => r.TargetId);
        var teams = db.Memberships.Where(m => m.ProfileId == self).Select(m => m.WorkspaceId);
        var spaces = db.SpaceMembers.Where(m => m.AuthorId == self && SpaceRoles.In.Contains(m.Role)).Select(m => m.SpaceId);
        // Three sets, each from its own index, as in the Following feed.
        var fresh = candidates.Where(p => followed.Contains(p.AuthorId)).Select(p => p.Id)
            .Union(candidates.Where(p => p.Audience == "team" && teams.Contains(p.WorkspaceId)).Select(p => p.Id))
            .Union(candidates.Where(p => p.SpaceId != null && spaces.Contains(p.SpaceId.Value)).Select(p => p.Id));
        var most = await access.VisiblePosts(actor)
            .Where(p => fresh.Contains(p.Id) && p.AuthorId != self && !db.Mutes.Any(m => m.SourceId == self && m.TargetId == p.AuthorId))
            .OrderByDescending(p => db.Posts.Count(r => r.ReplyToId == p.Id && r.Status == "published" && r.HiddenAt == null && r.DeletedAt == null) +
                db.Reactions.Count(r => r.PostId == p.Id && (r.Kind == "like" || r.Kind == "repost")))
            .ThenByDescending(p => p.PublishedAt).ThenByDescending(p => p.Id)
            .Take(request.Limit * 2).ToListAsync(ct);   // More than asked for: some may have a muted word
        var shown = await muted.Mark(await views.Views(most, actor, ct), actor, ct);
        return shown.Where(p => p.MutedWords is not { Count: > 0 }).Take(request.Limit).ToList();
    }
}
