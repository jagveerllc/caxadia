using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Caxadia.Application.Common;
using Caxadia.Domain;

namespace Caxadia.Application.Links;

/// <summary>
/// What a page says about itself for a link's card, from the <c>meta</c> tags and the title in its head. The page is
/// anybody's: this reads text and an address, never markup, and each pattern takes time in proportion to the page.
/// </summary>
/// <param name="Image">The address of its picture as written, which may be relative to the page's.</param>
public sealed record PageSummary(string Title, string Description, string? Image)
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking | RegexOptions.Singleline;
    private const int MaxTags = 200;

    private static readonly Regex MetaTag = new(@"<meta\s(?:[^>""']|""[^""]*""|'[^']*')*>", Options);
    private static readonly Regex LinkTag = new(@"<link\s(?:[^>""']|""[^""]*""|'[^']*')*>", Options);
    private static readonly Regex TitleTag = new(@"<title(?:\s[^>]*)?>(.*?)</title", Options);
    private static readonly Regex Attribute = new(@"([^\s""'=<>/]+)\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s""'>]+))", Options);

    /// <summary>Null when the page has no title, or none that can be read.</summary>
    public static PageSummary? Of(string html)
    {
        var head = Head(html);
        var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match tag in MetaTag.Matches(head).Take(MaxTags))
        {
            var attributes = Attributes(tag);
            foreach (var name in new[] { "property", "name" })
                if (attributes.TryGetValue(name, out var key) && attributes.TryGetValue("content", out var content) && !string.IsNullOrWhiteSpace(content))
                    meta.TryAdd(key.Trim(), content);
        }
        string? First(params string[] names) => names.Select(name => meta.GetValueOrDefault(name)).FirstOrDefault(value => value is not null);

        var title = Text(First("og:title", "twitter:title") ?? TitleTag.Match(head).Groups[1].Value, PostLink.MaxTitle);
        return title.Length == 0 ? null : new(title,
            Text(First("og:description", "twitter:description", "description") ?? "", PostLink.MaxDescription),
            First("og:image", "og:image:url", "og:image:secure_url", "twitter:image") is { } image ? WebUtility.HtmlDecode(image).Trim() : null);
    }

    /// <summary>The address of the first feed that a page names, as written, or null.</summary>
    public static string? FeedOf(string html) =>
        LinkTag.Matches(Head(html)).Take(MaxTags).Select(Attributes)
            .Where(link => link.GetValueOrDefault("type")?.Trim().ToLowerInvariant() is "application/rss+xml" or "application/atom+xml")
            .Select(link => link.GetValueOrDefault("href")).Where(href => !string.IsNullOrWhiteSpace(href)).Select(href => WebUtility.HtmlDecode(href)!.Trim()).FirstOrDefault();

    private static string Head(string html)
    {
        var end = html.IndexOf("</head", StringComparison.OrdinalIgnoreCase);
        return end < 0 ? html : html[..end];
    }

    private static Dictionary<string, string> Attributes(Match tag)
    {
        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match attribute in Attribute.Matches(tag.Value))
            attributes.TryAdd(attribute.Groups[1].Value, string.Concat(attribute.Groups[2].Value, attribute.Groups[3].Value, attribute.Groups[4].Value));
        return attributes;
    }

    // One line of plain text. Empty when the page's encoding isn't the one it was sent with, so nothing garbled is shown.
    private static string Text(string html, int length)
    {
        var text = new StringBuilder();
        foreach (var c in WebUtility.HtmlDecode(html))
        {
            if (c == '\uFFFD') return "";
            if (c is (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069')) continue;   // These turn the text around them
            if (!char.IsWhiteSpace(c) && !char.IsControl(c)) text.Append(c);
            else if (text.Length > 0 && text[^1] != ' ') text.Append(' ');
        }
        return TextRules.Shorten(text.ToString().TrimEnd(), length);
    }
}
