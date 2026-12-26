using System.Text;
using Caxadia.Application.Articles;
using Caxadia.Application.Common;
using Caxadia.Application.Instance;
using Jagveer.Platform.Contracts.Formats;
using Jagveer.Platform.Runtime.RateLimits;
using MediatR;
using Microsoft.Extensions.Options;

namespace Caxadia.Api;

/// <summary>
/// Reader pages, Atom feeds, <c>/sitemap.xml</c> and <c>/robots.txt</c>, for browsers and search engines without a token.
/// On a private instance they never touch the database: a reader URL redirects into the app, which asks for sign-in, the
/// sitemap is 404 and robots disallows everything. On a public instance they read as an anonymous visitor through
/// ContentAccess, whoever asks. Every article that can't be shown gets the same 404 page with <c>no-store</c>; a shown one
/// is <c>public, no-cache</c> with an ETag, so a cache revalidates it on every request.
/// </summary>
public static class ReaderEndpoints
{
    private static readonly string[] GetOrHead = [HttpMethods.Get, HttpMethods.Head];

    public static WebApplication MapReaderEndpoints(this WebApplication app)
    {
        var pages = app.MapGroup("").AllowAnonymous().Limit("reader", perMinute: 300);
        var instance = app.Services.GetRequiredService<IOptions<InstanceOptions>>().Value;
        var site = app.Services.GetRequiredService<Site>();
        var notFound = ReaderPages.NotFound(site);
        var robots = instance.IsPrivate ? SearchFiles.RobotsForNone : SearchFiles.Robots(site.Url("/sitemap.xml"), "/read/");
        var stylesheetETag = ETags.Weak(ReaderPages.Stylesheet);

        pages.MapMethods("/read/{handle}/{slug}", GetOrHead, async (HttpContext http, string handle, string slug, CancellationToken ct) =>
        {
            if (instance.IsPrivate)
            {
                // No lookup at all: the app asks for sign-in and reads the post with normal access. Only a post's id, or a
                // well-formed handle and slug, go into the Location; anything else can't be a post anyway.
                var (h, s) = (handle.ToLowerInvariant(), slug.ToLowerInvariant());
                if (ReaderPages.IsHandle(h) && Guid.TryParseExact(s, "D", out var id))
                {
                    http.Response.Headers.CacheControl = "no-store";
                    return Results.Redirect($"/posts/{id:D}");
                }
                if (!ReaderPages.IsHandle(h) || !ArticleSlugs.IsWellFormed(s)) return NotFound(http, notFound);
                http.Response.Headers.CacheControl = "no-store";
                return Results.Redirect($"/a/{h}/{s}");
            }
            var sender = http.RequestServices.GetRequiredService<ISender>();
            var page = await sender.Send(new GetReaderPageQuery(handle, slug, http.Request.Headers.IfNoneMatch.ToString()), ct);
            if (page.Outcome == ReaderOutcome.NotFound) return NotFound(http, notFound);
            if (page.Outcome == ReaderOutcome.Moved) return Moved(http, page.Location!);
            http.Response.Headers.CacheControl = "public, no-cache";
            http.Response.Headers.ETag = page.ETag;
            Security(http);
            return page.Outcome == ReaderOutcome.NotModified
                ? Results.StatusCode(StatusCodes.Status304NotModified)
                : Results.Text(page.Html!, "text/html; charset=utf-8", Encoding.UTF8);
        });

        // The stylesheet holds nothing from users, so private instances serve it too.
        pages.MapMethods(ReaderPages.StylesheetPath, GetOrHead, (HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "public, no-cache";
            http.Response.Headers.ETag = stylesheetETag;
            if (ETags.Matches(http.Request.Headers.IfNoneMatch.ToString(), stylesheetETag)) return Results.StatusCode(StatusCodes.Status304NotModified);
            return Results.Text(ReaderPages.Stylesheet, "text/css; charset=utf-8", Encoding.UTF8);
        });

        // Atom feeds of the public articles, the instance's and each profile's (literal segments win over the routes above
        // and below). A private instance has none, without a lookup.
        pages.MapMethods(AtomFeeds.InstancePath, GetOrHead, (HttpContext http, CancellationToken ct) => Feed(http, null, ct));
        pages.MapMethods("/read/{handle}/feed.atom", GetOrHead, (HttpContext http, string handle, CancellationToken ct) => Feed(http, handle, ct));
        async Task<IResult> Feed(HttpContext http, string? handle, CancellationToken ct)
        {
            if (instance.IsPrivate) return NotFound(http, notFound);
            var feed = await http.RequestServices.GetRequiredService<ISender>().Send(new GetAtomFeedQuery(handle, http.Request.Headers.IfNoneMatch.ToString()), ct);
            if (feed.Outcome == ReaderOutcome.NotFound) return NotFound(http, notFound);
            if (feed.Outcome == ReaderOutcome.Moved) return Moved(http, feed.Location!);
            http.Response.Headers.CacheControl = "public, no-cache";
            http.Response.Headers.ETag = feed.ETag;
            Security(http);
            return feed.Outcome == ReaderOutcome.NotModified
                ? Results.StatusCode(StatusCodes.Status304NotModified)
                : Results.Text(feed.Html!, "application/atom+xml; charset=utf-8", Encoding.UTF8);
        }

        // Any other path under /read/ is the same 404 page.
        pages.MapMethods("/read/{**rest}", GetOrHead, (HttpContext http) => NotFound(http, notFound));

        pages.MapMethods("/sitemap.xml", GetOrHead, async (HttpContext http, CancellationToken ct) =>
        {
            if (instance.IsPrivate) return NotFound(http, notFound);
            var sitemap = await http.RequestServices.GetRequiredService<ISender>().Send(new GetSitemapQuery(), ct);
            if (sitemap is null) return NotFound(http, notFound);
            http.Response.Headers.CacheControl = "public, no-cache";
            http.Response.Headers.ETag = sitemap.ETag;
            if (ETags.Matches(http.Request.Headers.IfNoneMatch.ToString(), sitemap.ETag)) return Results.StatusCode(StatusCodes.Status304NotModified);
            return Results.Text(sitemap.Xml, "application/xml; charset=utf-8", Encoding.UTF8);
        });

        pages.MapMethods("/robots.txt", GetOrHead, (HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "public, no-cache";
            return Results.Text(robots, "text/plain; charset=utf-8", Encoding.UTF8);
        });

        return app;
    }

    // An author's old handle. Permanent for search engines, but revalidated (no-cache): once someone else takes
    // the handle, it leads to them instead. The location is a path built from the current handle and a checked slug.
    private static IResult Moved(HttpContext http, string path)
    {
        http.Response.Headers.CacheControl = "public, no-cache";
        return Results.Redirect(path, permanent: true);
    }

    private static void Security(HttpContext http)
    {
        http.Response.Headers.ContentSecurityPolicy = ReaderPages.ContentSecurityPolicy;
        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
    }

    private static IResult NotFound(HttpContext http, string page)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["X-Robots-Tag"] = "noindex";
        Security(http);
        return Results.Content(page, "text/html; charset=utf-8", Encoding.UTF8, StatusCodes.Status404NotFound);
    }
}
