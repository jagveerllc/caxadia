using System.Text;
using System.Xml;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.Instance;
using Caxadia.Application.Views;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Profiles;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Caxadia.Application.Articles;

/// <summary>
/// The Atom feed of a profile's public articles (<c>GET /read/{handle}/feed.atom</c>), or of the instance's
/// (<c>GET /read/feed.atom</c>, <see cref="Handle"/> null): the newest <see cref="GetAtomFeedQueryHandler.MaxEntries"/>,
/// read as an anonymous visitor like the reader pages, each with its reader URL and rendered text.
/// A private instance has no feeds, and an unknown, hidden or malformed handle is the reader surface's one 404.
/// </summary>
public sealed record GetAtomFeedQuery(string? Handle, string? IfNoneMatch) : IRequest<ReaderPageResult>;

public sealed class GetAtomFeedQueryHandler(ContentAccess access, PostViews views, Site site, IOptions<InstanceOptions> instance)
    : IRequestHandler<GetAtomFeedQuery, ReaderPageResult>
{
    public const int MaxEntries = 20;

    public async Task<ReaderPageResult> Handle(GetAtomFeedQuery request, CancellationToken ct)
    {
        if (instance.Value.IsPrivate) return ReaderPageResult.NotFound;
        var anonymous = Actor.Anonymous;
        var articles = access.VisiblePosts(anonymous).Where(p => p.Kind == "article" && p.Slug != null);
        Profile? author = null;
        if (request.Handle is { } raw)
        {
            var handle = raw.ToLowerInvariant();
            if (!ReaderPages.IsHandle(handle)) return ReaderPageResult.NotFound;
            author = await access.FindPage(anonymous, handle, ct);
            if (author is null) return ReaderPageResult.NotFound;
            if (author.Handle != handle) return ReaderPageResult.MovedTo(AtomFeeds.ProfilePath(author.Handle!));   // It was their handle before
            articles = articles.Where(p => p.AuthorId == author.Id);
        }

        var newest = await articles.OrderByDescending(p => p.PublishedAt).ThenByDescending(p => p.Id).Take(MaxEntries).ToListAsync(ct);
        var entries = await views.Views(newest, anonymous, ct);
        var xml = AtomFeeds.Feed(author is null ? null : (author.Handle!, author.Shown(), author.Bio), entries, site);
        var etag = ETags.Weak(xml);
        return ETags.Matches(request.IfNoneMatch, etag)
            ? new ReaderPageResult(ReaderOutcome.NotModified, null, etag)
            : new ReaderPageResult(ReaderOutcome.Found, xml, etag);
    }
}

/// <summary>Atom 1.0 (RFC 4287) for the reader surface. XmlWriter escapes every value and refuses what XML can't hold, so names
/// and bios, which come from Accounts, are cleaned first (<see cref="Rules.Clean"/>); posts are when they are written. Article bodies are the
/// renderer's HTML (raw HTML off, link allowlist), carried as escaped text in <c>type="html"</c>.</summary>
public static class AtomFeeds
{
    public const string InstancePath = "/read/feed.atom";

    public static string ProfilePath(string handle) => $"/read/{Uri.EscapeDataString(handle)}/feed.atom";

    public static string Feed((string Handle, string Name, string? Bio)? author, IReadOnlyList<PostDto> articles, Site site)
    {
        const string Atom = "http://www.w3.org/2005/Atom";
        var self = site.Url(author is { } a ? ProfilePath(a.Handle) : InstancePath);
        var home = site.Url(author is { } p ? $"/u/{Uri.EscapeDataString(p.Handle)}" : "/");
        var updated = articles.Count > 0 ? articles.Max(Updated) : DateTimeOffset.UnixEpoch;

        using var stream = new MemoryStream();
        using (var xml = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true }))
        {
            xml.WriteStartDocument();
            xml.WriteStartElement("feed", Atom);
            xml.WriteElementString("id", Atom, self);
            xml.WriteElementString("title", Atom, author is { } t ? $"{Rules.Clean(t.Name)} · {site.Name}" : site.Name);
            if (author is { Bio: { Length: > 0 } bio }) xml.WriteElementString("subtitle", Atom, Rules.Clean(bio));
            Link(xml, "self", "application/atom+xml", self);
            Link(xml, "alternate", "text/html", home);
            xml.WriteElementString("updated", Atom, ReaderText.Iso(updated));
            foreach (var article in articles)
            {
                var url = site.Url(Site.ReadPath(article.Author.Handle!, article.Slug!));
                xml.WriteStartElement("entry", Atom);
                xml.WriteElementString("id", Atom, $"urn:uuid:{article.Id:D}");
                xml.WriteElementString("title", Atom, article.Title ?? "");
                Link(xml, "alternate", "text/html", url);
                xml.WriteElementString("published", Atom, ReaderText.Iso(article.PublishedAt ?? article.CreatedAt));
                xml.WriteElementString("updated", Atom, ReaderText.Iso(Updated(article)));
                Person(xml, "author", article.Author.Shown(), site.Url($"/u/{Uri.EscapeDataString(article.Author.Handle!)}"));
                if (article.ViaAgent?.Agent is { } agent)   // The agent that wrote or changed a team's article
                    Person(xml, "contributor", agent.Shown(), site.Url($"/u/{Uri.EscapeDataString(agent.Handle!)}"));
                xml.WriteStartElement("summary", Atom);
                xml.WriteAttributeString("type", "text");
                xml.WriteString(article.Excerpt ?? ArticleRenderer.Excerpt(article.Body));
                xml.WriteEndElement();
                xml.WriteStartElement("content", Atom);
                xml.WriteAttributeString("type", "html");
                xml.WriteString(Content(article, site));
                xml.WriteEndElement();
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
            xml.WriteEndDocument();
        }
        return Encoding.UTF8.GetString(stream.ToArray());

        static void Link(XmlWriter xml, string rel, string type, string href)
        {
            xml.WriteStartElement("link", Atom);
            xml.WriteAttributeString("rel", rel);
            xml.WriteAttributeString("type", type);
            xml.WriteAttributeString("href", href);
            xml.WriteEndElement();
        }

        static void Person(XmlWriter xml, string element, string name, string uri)
        {
            xml.WriteStartElement(element, Atom);
            xml.WriteElementString("name", Atom, Rules.Clean(name));
            xml.WriteElementString("uri", Atom, uri);
            xml.WriteEndElement();
        }
    }

    // The article as its reader page shows it: the cover, the text, then the other images (unsigned URLs for anonymous
    // readers, so they stay valid in a feed reader's cache).
    private static string Content(PostDto article, Site site)
    {
        var html = new StringBuilder();
        if (article.Media.FirstOrDefault() is { } cover) Image(html, cover);
        html.Append(ArticleRenderer.Html(article.Body, article.Mentions));
        foreach (var image in article.Media.Skip(1)) Image(html, image);
        return html.ToString();

        void Image(StringBuilder to, MediaDto image) => to.Append("<p><img src=\"").Append(ReaderText.Html(site.Url(image.Url))).Append("\" alt=\"")
            .Append(ReaderText.Html(image.AltText)).Append("\"></p>\n");
    }

    private static DateTimeOffset Updated(PostDto article) => article.EditedAt ?? article.PublishedAt ?? article.CreatedAt;
}
