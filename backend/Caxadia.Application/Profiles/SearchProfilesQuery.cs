using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Search;
using Caxadia.Application.Views;
using FluentValidation;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Profiles;

/// <summary>
/// Up to 30 profiles with a page here (<c>GET /api/profiles</c>, MCP <c>search_profiles</c>): those whose handle or name contains
/// the query, with or without its @, the closest handles first. Without a query, profiles the caller may want to follow.
/// </summary>
public sealed record SearchProfilesQuery(Actor Actor, string? Query, string? Kind = null) : IRequest<ProfileDto[]>;

public sealed class SearchProfilesQueryValidator : AbstractValidator<SearchProfilesQuery>
{
    public SearchProfilesQueryValidator()
    {
        RuleFor(x => x.Query).Must(q => (q ?? "").Trim().ToLowerInvariant().Length <= 100).WithMessage("Search is at most 100 characters.");
        RuleFor(x => x.Kind).Must(kind => kind is null or ProfileKinds.Person or ProfileKinds.Team or ProfileKinds.Agent).WithMessage("Choose person, team or agent.");
    }
}

public sealed class SearchProfilesQueryHandler(ICaxadiaDbContext db, ContentAccess access, ProfileViews profiles) : IRequestHandler<SearchProfilesQuery, ProfileDto[]>
{
    private const int Page = 30;
    // How far suggestions look: they need no more, and the work stays the same however large the network is.
    private const int RecentFollows = 200;
    private const int RecentPosts = 300;

    public async Task<ProfileDto[]> Handle(SearchProfilesQuery request, CancellationToken ct)
    {
        var pages = access.Pages(request.Actor).Where(p => p.Handle != null && (request.Kind == null || p.Kind == request.Kind));
        var q = (request.Query ?? "").Trim().TrimStart('@').ToLowerInvariant();
        if (q.Length == 0) return await Suggest(request, pages, ct);
        // LIKE '%q%' rather than Contains (strpos), so the trigram indexes on Handle and lower(Name) apply.
        var (pattern, start) = (SearchQueries.Containing(q), SearchQueries.StartingWith(q));
        var rows = await pages.Where(p => EF.Functions.Like(p.Handle!, pattern, @"\") || EF.Functions.Like(p.Name!.ToLower(), pattern, @"\"))
            .OrderByDescending(p => p.Handle == q).ThenByDescending(p => EF.Functions.Like(p.Handle!, start, @"\")).ThenBy(p => p.Handle)
            .Take(Page).ToListAsync(ct);
        return await profiles.Views(rows, request.Actor, ct);
    }

    // Followed by the most profiles the caller follows, then whoever posted last, then the newest. Never the caller, nor whom
    // they already follow or muted.
    private async Task<ProfileDto[]> Suggest(SearchProfilesQuery request, IQueryable<Profile> pages, CancellationToken ct)
    {
        var known = new Dictionary<string, int>();
        if (request.Actor.ProfileId is { } self)
        {
            pages = pages.Where(p => p.Id != self && !db.ProfileRelations.Any(r => r.SourceId == self && r.TargetId == p.Id) && !db.Mutes.Any(m => m.SourceId == self && m.TargetId == p.Id));
            var seen = access.VisibleProfiles(request.Actor);
            var follows = db.ProfileRelations.Where(r => r.SourceId == self && r.Kind == RelationKinds.Follow && seen.Any(p => p.Id == r.TargetId))
                .OrderByDescending(r => r.Since).Take(RecentFollows).Select(r => r.TargetId);
            var candidates = pages;
            known = await db.ProfileRelations.Where(r => r.Kind == RelationKinds.Follow && follows.Contains(r.SourceId) && candidates.Any(p => p.Id == r.TargetId))
                .GroupBy(r => r.TargetId).Select(g => new { g.Key, Count = g.Count() })
                .OrderByDescending(g => g.Count).ThenBy(g => g.Key).Take(Page).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        }
        var posts = access.VisiblePosts(request.Actor);
        if (request.Kind is { } kind) posts = posts.Where(p => db.Authors.Any(a => a.Id == p.AuthorId && a.Kind == kind));
        var active = (await posts.OrderByDescending(p => p.PublishedAt).Take(RecentPosts).Select(p => new { p.AuthorId, p.PublishedAt }).ToListAsync(ct))
            .GroupBy(p => p.AuthorId).ToDictionary(g => g.Key, g => g.Max(p => p.PublishedAt));

        var ids = known.Keys.Union(active.Keys).ToList();
        var rows = await pages.Where(p => ids.Contains(p.Id)).ToListAsync(ct);
        rows = rows.OrderByDescending(p => known.GetValueOrDefault(p.Id)).ThenByDescending(p => active.GetValueOrDefault(p.Id)).ThenBy(p => p.Handle).Take(Page).ToList();
        if (rows.Count < Page)
            rows.AddRange(await pages.Where(p => !ids.Contains(p.Id)).OrderByDescending(p => db.Authors.Where(a => a.Id == p.Id).Max(a => (DateTimeOffset?)a.CreatedAt)).ThenBy(p => p.Handle).Take(Page - rows.Count).ToListAsync(ct));
        var views = await profiles.Views(rows, request.Actor, ct);
        return views.Select(view => known.TryGetValue(view.Id, out var count) ? view with { KnownFollowers = count } : view).ToArray();
    }
}
