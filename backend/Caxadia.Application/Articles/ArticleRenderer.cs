using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Caxadia.Application.Mentions;
using Caxadia.Application.Tags;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Renderers.Html.Inlines;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Caxadia.Application.Articles;

/// <summary>
/// The one article renderer: reader pages, <c>PostDto.Html</c> and the editor preview all use it,
/// so what an author previews is what readers get. CommonMark plus pipe tables, autolinks, emphasis extras and task
/// lists; raw HTML is text, there are no generic attributes or heading ids, and every link (including images, which
/// render as links, and autolinks) goes through <see cref="SafeUrl"/>: only http, https, mailto and same-site relative
/// URLs become links, with <c>rel="nofollow ugc noopener noreferrer"</c>. Anything else is shown as its text.
/// An <c>@handle</c> becomes a link to <c>/u/{handle}</c> only when it is in the viewer's <c>PostDto.Mentions</c>,
/// matched exactly as <see cref="PostMentions"/> finds mentions, and never inside a link or code. A <c>#tag</c> becomes
/// a link to <c>/tags/{tag}</c>, matched exactly as <see cref="PostTags"/> finds tags, never inside a link or code.
/// </summary>
public static partial class ArticleRenderer
{
    public const int ExcerptLength = 280;
    public const string LinkRel = "nofollow ugc noopener noreferrer";

    // Listed one by one: UseAdvancedExtensions would bring generic attributes ({#id .class onclick=...}) with it.
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseAutoLinks()
        .UseEmphasisExtras()
        .UseTaskLists()
        .DisableHtml()
        .Build();

    /// <summary>
    /// The article body as HTML, safe to place in a page as is. <paramref name="mentions"/> are the handles this viewer
    /// may see as links (<c>PostDto.Mentions</c>); every other <c>@handle</c> stays text.
    /// </summary>
    public static string Html(string markdown, IReadOnlyCollection<string>? mentions = null)
    {
        var document = Markdown.Parse(markdown, Pipeline);
        WithoutInlineStyles(document);
        LinkMentionsAndTags(document, mentions ?? []);
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        var renderer = new HtmlRenderer(writer);
        Pipeline.Setup(renderer);
        var links = new SafeLinkRenderer();
        renderer.ObjectRenderers.Replace<LinkInlineRenderer>(links);
        renderer.ObjectRenderers.Replace<AutolinkInlineRenderer>(new SafeAutolinkRenderer(links));
        renderer.ObjectRenderers.Replace<HtmlTaskListRenderer>(new TaskCheckRenderer());
        renderer.ObjectRenderers.Add(new MentionRenderer());
        renderer.ObjectRenderers.Add(new TagRenderer());
        renderer.Render(document);
        writer.Flush();
        return writer.ToString();
    }

    // Pipe tables write column alignment as style attributes, which the reader page's CSP (no inline styles) and the
    // SPA's sanitizer would both drop with a warning; columns use the stylesheet's alignment instead.
    private static void WithoutInlineStyles(MarkdownDocument document)
    {
        foreach (var table in document.Descendants<Table>())
            foreach (var column in table.ColumnDefinitions)
                column.Alignment = null;
    }

    // Replaces each run of adjacent text nodes outside links with the same text where its listed @handles are mention
    // nodes and its #tags tag nodes. Runs, not single nodes: the parser can split a handle's text (an underscore is a
    // possible emphasis delimiter), and the lookbehind must see the character before the @ or # as the post-text pattern
    // does.
    private static void LinkMentionsAndTags(MarkdownDocument document, IReadOnlyCollection<string> mentions)
    {
        var linkable = new HashSet<string>(mentions, StringComparer.OrdinalIgnoreCase);
        foreach (var run in TextRuns(document)) ReplaceMentionsAndTags(run, linkable);
    }

    /// <summary>
    /// The tags in an article's text outside code and links, as <see cref="PostTags"/> finds them in a short post.
    /// </summary>
    public static List<string> Tags(string markdown) =>
        PostTags.InTexts(TextRuns(Markdown.Parse(markdown, Pipeline)).Select(run => string.Concat(run.Select(l => l.Content.ToString()))));

    // Each run of adjacent text nodes outside links (code spans and code blocks aren't text nodes).
    private static List<List<LiteralInline>> TextRuns(MarkdownDocument document)
    {
        var runs = new List<List<LiteralInline>>();
        var containers = document.Descendants<LeafBlock>().Where(b => b.Inline is not null)
            .SelectMany(b => b.Inline!.Descendants<ContainerInline>().Prepend(b.Inline!)).ToList();
        foreach (var container in containers)
        {
            if (InsideLink(container)) continue;
            var run = new List<LiteralInline>();
            foreach (var child in container.ToList())
            {
                if (child is LiteralInline literal)
                {
                    run.Add(literal);
                    continue;
                }
                if (run.Count > 0) runs.Add(run);
                run = [];
            }
            if (run.Count > 0) runs.Add(run);
        }
        return runs;
    }

    private static bool InsideLink(Inline inline)
    {
        for (Inline? node = inline; node is not null; node = node.Parent)
            if (node is LinkInline) return true;
        return false;
    }

    private static void ReplaceMentionsAndTags(List<LiteralInline> run, HashSet<string> linkable)
    {
        if (run.Count == 0) return;
        var text = string.Concat(run.Select(l => l.Content.ToString()));
        var mentions = linkable.Count == 0 || !text.Contains('@') ? []
            : PostMentions.HandlePattern().Matches(text).Where(m => linkable.Contains(m.Groups[1].Value))
                .Select(m => (m.Index, m.Length, Node: (Inline)new MentionInline(m.Groups[1].Value.ToLowerInvariant(), m.Value)));
        var tags = !text.Contains('#') ? [] : PostTags.TagPattern().Matches(text)
            .Select(m => (Match: m, Tag: PostTags.Normalize(m.Groups[1].Value)))
            .Where(m => m.Tag is not null)
            .Select(m => (m.Match.Index, m.Match.Length, Node: (Inline)new TagInline(m.Tag!, m.Match.Value)));
        var matches = mentions.Concat(tags).OrderBy(m => m.Index).ToList();
        if (matches.Count == 0) return;
        var first = run[0];
        var cursor = 0;
        foreach (var (index, length, node) in matches)
        {
            if (index < cursor) continue;
            if (index > cursor) first.InsertBefore(new LiteralInline(text[cursor..index]));
            first.InsertBefore(node);
            cursor = index + length;
        }
        if (cursor < text.Length) first.InsertBefore(new LiteralInline(text[cursor..]));
        foreach (var literal in run) literal.Remove();
    }

    /// <summary>A <c>#tag</c>, linked to its tag page.</summary>
    private sealed class TagInline(string tag, string text) : LeafInline
    {
        public string Tag { get; } = tag;
        public string Text { get; } = text;
    }

    /// <summary>A tag as an in-app link: the path is the normalized tag, percent-encoded (only unreserved ASCII stays as is).</summary>
    private sealed class TagRenderer : HtmlObjectRenderer<TagInline>
    {
        protected override void Write(HtmlRenderer renderer, TagInline tag) =>
            renderer.Write("<a class=\"hashtag\" href=\"/tags/").Write(Uri.EscapeDataString(tag.Tag)).Write("\">").WriteEscape(tag.Text).Write("</a>");
    }

    /// <summary>An <c>@handle</c> the viewer may see as a link (<see cref="LinkMentionsAndTags"/>).</summary>
    private sealed class MentionInline(string handle, string text) : LeafInline
    {
        public string Handle { get; } = handle;
        public string Text { get; } = text;
    }

    /// <summary>A mention as an in-app link: the handle matched the handle pattern, so the path needs no escaping.</summary>
    private sealed class MentionRenderer : HtmlObjectRenderer<MentionInline>
    {
        protected override void Write(HtmlRenderer renderer, MentionInline mention) =>
            renderer.Write("<a class=\"mention\" href=\"/u/").WriteEscapeUrl(mention.Handle).Write("\">").WriteEscape(mention.Text).Write("</a>");
    }

    /// <summary>
    /// The body as plain text with whitespace collapsed (no markup), for excerpts, descriptions and reading time. A
    /// heading ends a sentence: without sentence punctuation of its own it gets a period, so it doesn't run into the
    /// text after it ("Results. Pool 2 lost", not "Results Pool 2 lost").
    /// </summary>
    public static string PlainText(string markdown)
    {
        var document = Markdown.Parse(markdown, Pipeline);
        foreach (var heading in document.Descendants<HeadingBlock>())
            if (heading.Inline is { } inline && NeedsStop(inline)) inline.AppendChild(new LiteralInline("."));
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        // As Markdown.ToPlainText renders: no tags, no escaping.
        var renderer = new HtmlRenderer(writer) { EnableHtmlForBlock = false, EnableHtmlForInline = false, EnableHtmlEscape = false };
        Pipeline.Setup(renderer);
        renderer.Render(document);
        writer.Flush();
        return Whitespace().Replace(writer.ToString(), " ").Trim();
    }

    // A heading's last text (literal or code), after closing quotes and brackets, isn't already a sentence's end.
    private static bool NeedsStop(ContainerInline heading)
    {
        var last = heading.Descendants().LastOrDefault(i => i is LiteralInline or CodeInline) switch
        {
            LiteralInline literal => literal.Content.ToString(),
            CodeInline code => code.Content,
            _ => null
        };
        var text = last?.TrimEnd().TrimEnd('"', '\'', '’', '”', '»', ')', ']', '}', '*', '_');
        return !string.IsNullOrEmpty(text) && !SentenceEnd.Contains(text[^1]);
    }

    private static readonly char[] SentenceEnd = ['.', '!', '?', ':', ';', '…', '。', '！', '？', '：', '；'];

    /// <summary>
    /// The first <see cref="ExcerptLength"/> characters of the plain text (grapheme clusters, as the post limit counts
    /// them), ending in an ellipsis when it was cut.
    /// </summary>
    public static string Excerpt(string markdown)
    {
        var text = PlainText(markdown);
        var info = new StringInfo(text);
        if (info.LengthInTextElements <= ExcerptLength) return text;
        return info.SubstringByTextElements(0, ExcerptLength - 1).TrimEnd() + "…";
    }

    /// <summary>
    /// The URL to link to, or null when it must not become a link. Allowed: <c>http</c> and <c>https</c> with a host,
    /// <c>mailto</c>, and relative references that stay on this site (a path, <c>?query</c> or <c>#fragment</c>).
    /// Refused: every other scheme (<c>javascript:</c>, <c>data:</c>, <c>vbscript:</c>, <c>file:</c>, ...) and
    /// protocol-relative <c>//host</c>. The check runs on the URL as a browser would read it: Markdig has already
    /// decoded entities and backslash escapes, and browsers drop tabs and newlines anywhere and control characters and
    /// spaces at either end, so those are removed first and the cleaned URL is what gets written.
    /// </summary>
    public static string? SafeUrl(string? url)
    {
        if (url is null) return null;
        var clean = new StringBuilder(url.Length);
        foreach (var c in url)
            if (c is not ('\t' or '\n' or '\r')) clean.Append(c);
        var value = clean.ToString().Trim(ControlOrSpace);
        if (value.Length == 0) return null;
        // Browsers read a backslash as a slash in web URLs, so /\host and \\host are protocol-relative too.
        if (value[0] == '\\' || value.Length > 1 && value[0] == '/' && value[1] is '/' or '\\') return null;
        if (value[0] is '/' or '?' or '#') return value;
        var end = value.IndexOfAny(['/', '?', '#']);
        var head = end < 0 ? value : value[..end];
        var colon = head.IndexOf(':');
        if (colon < 0) return value; // a relative path
        return head[..colon].ToLowerInvariant() switch
        {
            "http" or "https" => Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? value : null,
            "mailto" => value,
            _ => null
        };
    }

    private static readonly char[] ControlOrSpace = Enumerable.Range(0, 0x21).Select(i => (char)i).ToArray();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    /// <summary>
    /// Links and images. An image renders as a link to its URL with its description as the text (inline images
    /// aren't loaded; attachments are). A link inside a link renders as its text, so anchors never nest.
    /// </summary>
    private sealed class SafeLinkRenderer : HtmlObjectRenderer<LinkInline>
    {
        private int depth;

        protected override void Write(HtmlRenderer renderer, LinkInline link) =>
            WriteLink(renderer, link.GetDynamicUrl?.Invoke() ?? link.Url, link.Title, () =>
            {
                if (link.FirstChild is not null) renderer.WriteChildren(link);
                else renderer.WriteEscape(link.Url ?? "");
            });

        public void WriteLink(HtmlRenderer renderer, string? url, string? title, Action writeText)
        {
            var safe = depth == 0 ? SafeUrl(url) : null;
            if (safe is null)
            {
                depth++;
                try { writeText(); }
                finally { depth--; }
                return;
            }
            renderer.Write("<a href=\"").WriteEscapeUrl(safe).Write('"');
            if (!string.IsNullOrEmpty(title)) renderer.Write(" title=\"").WriteEscape(title).Write('"');
            renderer.Write(" rel=\"").Write(LinkRel).Write("\">");
            depth++;
            try { writeText(); }
            finally { depth--; }
            renderer.Write("</a>");
        }
    }

    /// <summary><c>&lt;https://...&gt;</c> and <c>&lt;name@example.org&gt;</c>, through the same check as links.</summary>
    private sealed class SafeAutolinkRenderer(SafeLinkRenderer links) : HtmlObjectRenderer<AutolinkInline>
    {
        protected override void Write(HtmlRenderer renderer, AutolinkInline link) =>
            links.WriteLink(renderer, link.IsEmail ? "mailto:" + link.Url : link.Url, null, () => renderer.WriteEscape(link.Url));
    }

    /// <summary>Task list items as a symbol rather than a form control, so they read the same in every page.</summary>
    private sealed class TaskCheckRenderer : HtmlObjectRenderer<TaskList>
    {
        protected override void Write(HtmlRenderer renderer, TaskList task) =>
            renderer.Write(task.Checked
                ? "<span class=\"task-check\" role=\"img\" aria-label=\"Done\">☑</span>"
                : "<span class=\"task-check\" role=\"img\" aria-label=\"Not done\">☐</span>");
    }
}
