using System.Globalization;
using System.Text;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.Instance;
using Caxadia.Application.Views;
using Caxadia.Domain;
using Jagveer.Platform.Contracts.Formats;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Caxadia.Application.Articles;

public enum ReaderOutcome { Found, NotModified, NotFound, Moved }

/// <summary>A reader page: the HTML and its weak ETag when found; only the ETag when the client's copy is current; the
/// path it moved to when its author changed their handle.</summary>
public sealed record ReaderPageResult(ReaderOutcome Outcome, string? Html, string? ETag)
{
    public static ReaderPageResult NotFound { get; } = new(ReaderOutcome.NotFound, null, null);
    public string? Location { get; init; }
    public static ReaderPageResult MovedTo(string path) => new(ReaderOutcome.Moved, null, null) { Location = path };
}

/// <summary>
/// The server-rendered page of a public article (<c>GET /read/{handle}/{slug}</c>) or short post (its id in place of the
/// slug), which is also what a link's preview shows. Always as an anonymous reader, whoever asks: the author must be in
/// <c>VisibleProfiles(anonymous)</c> and the post in <c>VisiblePosts(anonymous)</c> (published, instance audience, not hidden
/// or deleted). Anything else, and every request on a private instance, is <see cref="ReaderPageResult.NotFound"/>, the one
/// 404 page.
/// </summary>
public sealed record GetReaderPageQuery(string Handle, string Slug, string? IfNoneMatch) : IRequest<ReaderPageResult>;

public sealed class GetReaderPageQueryHandler(ContentAccess access, PostViews views, Site site, IOptions<InstanceOptions> instance)
    : IRequestHandler<GetReaderPageQuery, ReaderPageResult>
{
    public async Task<ReaderPageResult> Handle(GetReaderPageQuery request, CancellationToken ct)
    {
        if (instance.Value.IsPrivate) return ReaderPageResult.NotFound;
        var (handle, slug) = (request.Handle.ToLowerInvariant(), request.Slug.ToLowerInvariant());
        Guid? shortPost = Guid.TryParseExact(slug, "D", out var id) ? id : null;
        if (!ReaderPages.IsHandle(handle) || shortPost is null && !ArticleSlugs.IsWellFormed(slug)) return ReaderPageResult.NotFound;

        var anonymous = Actor.Anonymous;
        var author = await access.FindPage(anonymous, handle, ct);
        if (author is null) return ReaderPageResult.NotFound;
        var post = await access.VisiblePosts(anonymous).Where(p => p.AuthorId == author.Id)
            .SingleOrDefaultAsync(p => shortPost != null ? p.Id == shortPost && p.Kind == "post" : p.Kind == "article" && p.Slug == slug, ct);
        if (post is null) return ReaderPageResult.NotFound;
        if (author.Handle != handle) return ReaderPageResult.MovedTo(Site.ReadPath(author.Handle!, slug));   // It was their handle before

        var view = await views.View(post, anonymous, ct);
        var html = shortPost is null ? ReaderPages.Article(view, post.Slug!, site) : ReaderPages.ShortPost(view, site);
        var etag = ETags.Weak(html);
        return ETags.Matches(request.IfNoneMatch, etag)
            ? new ReaderPageResult(ReaderOutcome.NotModified, null, etag)
            : new ReaderPageResult(ReaderOutcome.Found, html, etag);
    }
}

/// <summary>The HTML and stylesheet of the reader pages. Every value from users is HTML-encoded.</summary>
public static class ReaderPages
{
    public const string StylesheetPath = "/read/reader.css";

    /// <summary>
    /// The reader pages' Content-Security-Policy: no scripts, styles only from the backend's stylesheet, images only from
    /// this site (attachments are served by the API), no forms, frames or base changes.
    /// </summary>
    public const string ContentSecurityPolicy =
        "default-src 'none'; style-src 'self'; img-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    public static bool IsHandle(string handle) => handle.Length is >= 3 and <= 40 && handle.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');

    public static string Article(PostDto article, string slug, Site site)
    {
        var (author, title, name) = (article.Author, article.Title ?? "", Html(site.Name));
        var published = article.PublishedAt ?? article.CreatedAt;
        var cover = article.Media.FirstOrDefault();
        var minutes = Math.Max(1, (int)Math.Ceiling(ArticleRenderer.PlainText(article.Body).Split(' ', StringSplitOptions.RemoveEmptyEntries).Length / 220.0));
        var page = new PublicPage(title, article.Excerpt ?? ArticleRenderer.Excerpt(article.Body), site.Url(Site.ReadPath(author.Handle!, slug)))
        {
            Image = cover is null ? null : site.Url(cover.Url), ImageText = cover?.AltText, PublishedAt = published, UpdatedAt = article.UpdatedAt,
        };
        var byline = Byline(article, published);
        if (article.EditedAt is { } edited) byline.Append(" · Updated ").Append(Date(edited));   // After its first publication
        byline.Append(CultureInfo.InvariantCulture, $" · {minutes} min read");

        // The first image is the cover, the others a gallery after the text.
        return $"""
            {Head(page.HeadTags(site.Name) +
                $"<link rel=\"alternate\" type=\"application/atom+xml\" title=\"{Html(author.Shown())}\" href=\"{Html(site.Url(AtomFeeds.ProfilePath(author.Handle!)))}\">\n")}
            <body>
            <header class="site"><a href="/">{name}</a></header>
            <main>
            <article>
            <header class="article-head">
            <h1>{Html(title)}</h1>
            <p class="byline">{byline}</p>
            </header>
            {(cover is null ? "" : Figure(site, cover, "", " class=\"cover\"") + "\n")}<div class="prose">
            {ArticleRenderer.Html(article.Body, article.Mentions)}</div>
            {Gallery(site, article.Media.Skip(1))}<footer class="article-foot"><a class="open" href="/articles/{article.Id:D}">Open in {name}</a></footer>
            </article>
            </main>
            </body>
            </html>

            """;
    }

    /// <summary>A short post: its text as written, the post it quotes and its images. The conversation is in the app.</summary>
    public static string ShortPost(PostDto post, Site site)
    {
        var (author, name) = (post.Author, Html(site.Name));
        var image = post.Media.FirstOrDefault();
        var page = new PublicPage($"{author.Shown()} (@{author.Handle})", post.Body, site.Url(Site.ReadPath(author.Handle!, post.Id.ToString("D"))))
        {
            Image = image is null ? null : site.Url(image.Url), ImageText = image?.AltText, PublishedAt = post.CreatedAt, UpdatedAt = post.UpdatedAt,
        };
        var quote = post.Quote?.Post is { } quoted
            ? $"<blockquote><p class=\"byline\">{Byline(quoted, quoted.CreatedAt)}</p>\n<p class=\"short\">{Html(quoted.Title ?? quoted.Body)}</p></blockquote>\n"
            : "";
        return $"""
            {Head(page.HeadTags(site.Name))}
            <body>
            <header class="site"><a href="/">{name}</a></header>
            <main>
            <article>
            <h1 class="byline">{Byline(post, post.CreatedAt)}{(post.EditedAt is null ? "" : " · Edited")}</h1>
            <div class="prose">
            {(post.Body.Length == 0 ? "" : $"<p class=\"short\">{Html(post.Body)}</p>\n")}{quote}</div>
            {Gallery(site, post.Media)}<footer class="article-foot"><a class="open" href="/posts/{post.Id:D}">Open the conversation in {name}</a></footer>
            </article>
            </main>
            </body>
            </html>

            """;
    }

    /// <summary>The one page for every post that can't be shown here: no title, author or metadata, never indexed.</summary>
    public static string NotFound(Site site)
    {
        var name = Html(site.Name);
        return $"""
            {Head($"<meta name=\"robots\" content=\"noindex\">\n<title>Not found · {name}</title>\n")}
            <body>
            <header class="site"><a href="/">{name}</a></header>
            <main>
            <article class="missing">
            <h1>Not found</h1>
            <p>This page doesn't exist, or it isn't public.</p>
            <p><a class="open" href="/">Go to {name}</a></p>
            </article>
            </main>
            </body>
            </html>

            """;
    }

    private static string Head(string tags) => $"""
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        {tags}<link rel="stylesheet" href="{StylesheetPath}">
        </head>
        """;

    private static string Person(ProfileDto profile)
    {
        var label = profile.Kind switch { "agent" => "Agent", "team" => "Team", _ => null };
        return $"<a href=\"/u/{Html(Uri.EscapeDataString(profile.Handle!))}\">{Html(profile.Shown())}</a>{(label is null ? "" : $" <span class=\"label\">{label}</span>")}";
    }

    // Who, the agent that wrote or changed it for a team, and when.
    private static StringBuilder Byline(PostDto post, DateTimeOffset at)
    {
        var byline = new StringBuilder(Person(post.Author)).Append(CultureInfo.InvariantCulture, $" <span class=\"handle\">@{Html(post.Author.Handle)}</span>");
        if (post.ViaAgent is { } via) byline.Append(" · via ").Append(via.Agent is { } agent ? Person(agent) : "an agent");
        return byline.Append(" · ").Append(Date(at));
    }

    private static string Gallery(Site site, IEnumerable<MediaDto> images)
    {
        var figures = string.Concat(images.Select(image => $"{Figure(site, image, " loading=\"lazy\"")}\n"));
        return figures.Length == 0 ? "" : $"<div class=\"gallery\">\n{figures}</div>\n";
    }

    private static string Date(DateTimeOffset time) =>
        $"<time datetime=\"{ReaderText.Iso(time)}\">{time.UtcDateTime.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture)}</time>";

    private static string Figure(Site site, MediaDto image, string attributes, string figure = "") =>
        $"<figure{figure}><img src=\"{Html(site.Url(image.Url))}\" alt=\"{Html(image.AltText)}\"{attributes}></figure>";

    private static string Html(string? text) => ReaderText.Html(text);

    /// <summary>The reader pages' stylesheet (<c>reader.css</c>): the app's dark reading layout with system fonts, so no external requests.</summary>
    public static string Stylesheet { get; } = ReadStylesheet();

    private static string ReadStylesheet()
    {
        using var stream = typeof(ReaderPages).Assembly.GetManifestResourceStream("Caxadia.Application.Articles.reader.css")
            ?? throw new InvalidOperationException("The reader stylesheet isn't embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
