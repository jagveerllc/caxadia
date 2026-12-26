using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.Instance;
using Jagveer.Platform.Contracts.Formats;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Caxadia.Application.Articles;

/// <summary>
/// <c>/sitemap.xml</c> on a public instance: the page of every publicly readable article, newest first. Each replica
/// keeps the last one for <see cref="SitemapCache.Lifetime"/>, so an article that was hidden or deleted can stay listed
/// that long; its page is the 404 at once. Null on a private instance, which has no sitemap.
/// </summary>
public sealed record GetSitemapQuery : IRequest<Sitemap?>;

/// <summary>A sitemap and its weak ETag.</summary>
public sealed record Sitemap(string Xml, string ETag);

public sealed class GetSitemapQueryHandler(ContentAccess access, SitemapCache cache, Site site, IOptions<InstanceOptions> instance) : IRequestHandler<GetSitemapQuery, Sitemap?>
{
    public async Task<Sitemap?> Handle(GetSitemapQuery request, CancellationToken ct)
    {
        if (instance.Value.IsPrivate) return null;
        if (cache.Get() is { } kept) return kept;
        var anonymous = Actor.Anonymous;
        var rows = await access.VisiblePosts(anonymous).Where(p => p.Kind == "article" && p.Slug != null)
            .Join(access.VisibleProfiles(anonymous), p => p.AuthorId, a => a.Id, (p, a) => new { a.Handle, p.Slug, p.PublishedAt, p.UpdatedAt, p.Id })
            .OrderByDescending(r => r.PublishedAt).ThenByDescending(r => r.Id).Take(SearchFiles.MaxPages).ToListAsync(ct);
        var xml = SearchFiles.Sitemap(rows.Select(r => (site.Url(Site.ReadPath(r.Handle!, r.Slug!)), r.UpdatedAt)));
        return cache.Keep(new Sitemap(xml, ETags.Weak(xml)));
    }
}

/// <summary>
/// The last sitemap, for a few minutes: reading every article and writing the XML again for each crawler request would be
/// the most expensive anonymous request there is.
/// </summary>
public sealed class SitemapCache(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private sealed record Entry(Sitemap Sitemap, DateTimeOffset Until);

    private volatile Entry? entry;

    public Sitemap? Get() => entry is { } kept && time.GetUtcNow() < kept.Until ? kept.Sitemap : null;

    public Sitemap Keep(Sitemap sitemap)
    {
        entry = new(sitemap, time.GetUtcNow() + Lifetime);
        return sitemap;
    }
}
