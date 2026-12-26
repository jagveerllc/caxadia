using System.Text.RegularExpressions;
using Caxadia.Application.Articles;

namespace Caxadia.Tests.Articles;

// The one article renderer: raw HTML is text, only http, https, mailto and same-site relative
// URLs become links, images become links, and nothing can add attributes, scripts or styles.
public sealed partial class ArticleRendererTests
{
    private const string Rel = "rel=\"nofollow ugc noopener noreferrer\"";

    // Markup that must never come out as HTML, whatever the input.
    private static void AssertInert(string html)
    {
        Assert.DoesNotMatch(Tag("script|iframe|object|embed|style|img|svg|math|form|input|base|meta|link"), html);
        // Attribute names of every tag, with the (quoted, escaped) values taken out.
        foreach (Match tag in TagMarkup().Matches(html))
        {
            var names = QuotedValue().Replace(tag.Value, "\"\"");
            Assert.DoesNotMatch(EventAttribute(), names);
            Assert.DoesNotContain(" style=", names);
            Assert.DoesNotContain(" id=", names);
        }
        foreach (Match href in Href().Matches(html))
            Assert.Matches(new Regex("^(https?://[^\"]+|mailto:[^\"]+|/[^/\\\\][^\"]*|/|#[^\"]*|\\?[^\"]*|[a-z0-9._-]+(/[^\"]*)?)$", RegexOptions.IgnoreCase), href.Groups[1].Value);
    }

    private static Regex Tag(string names) => new($"<\\s*({names})\\b", RegexOptions.IgnoreCase);

    [GeneratedRegex(@"\son[a-z]+\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex EventAttribute();

    [GeneratedRegex("<[a-zA-Z][^>]*>")]
    private static partial Regex TagMarkup();

    [GeneratedRegex("\"[^\"]*\"")]
    private static partial Regex QuotedValue();

    [GeneratedRegex("href=\"([^\"]*)\"")]
    private static partial Regex Href();

    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<SCRIPT SRC=//evil.example/x.js></SCRIPT>")]
    [InlineData("<img src=x onerror=alert(1)>")]
    [InlineData("<svg/onload=alert(1)>")]
    [InlineData("<iframe src=\"javascript:alert(1)\"></iframe>")]
    [InlineData("<a href=\"javascript:alert(1)\">x</a>")]
    [InlineData("<style>body{display:none}</style>")]
    [InlineData("<div\nonmouseover=\"alert(1)\">block html</div>")]
    [InlineData("text <b onclick=alert(1)>inline</b> html")]
    [InlineData("<!-- comment --><?php echo 1 ?><![CDATA[x]]>")]
    public void RawHtmlIsText(string markdown)
    {
        var html = ArticleRenderer.Html(markdown);
        AssertInert(html);
        Assert.Contains("&lt;", html);
    }

    [Theory]
    [InlineData("[a](javascript:alert(1))")]
    [InlineData("[a](JavaScript:alert(1))")]
    [InlineData("[a](  javascript:alert(1))")]
    [InlineData("[a](<javascript:alert(1)>)")]
    [InlineData("[a](&#x6A;avascript:alert(1))")]
    [InlineData("[a](&#106;&#97;&#118;&#97;script:alert(1))")]
    [InlineData("[a](javascript&colon;alert(1))")]
    [InlineData("[a](java&#x09;script:alert(1))")]
    [InlineData("[a](java&#10;script:alert(1))")]
    [InlineData("[a](&#x01;javascript:alert(1))")]
    [InlineData("[a](javascript\\:alert(1))")]
    [InlineData("[a](vbscript:msgbox(1))")]
    [InlineData("[a](data:text/html;base64,PHNjcmlwdD5hbGVydCgxKTwvc2NyaXB0Pg==)")]
    [InlineData("[a](DATA:text/html,<script>alert(1)</script>)")]
    [InlineData("[a](file:///etc/passwd)")]
    [InlineData("[a](//evil.example/path)")]
    [InlineData("[a](/\\evil.example/path)")]
    [InlineData("[a](\\\\evil.example/path)")]
    [InlineData("[a](http:///no-host)")]
    [InlineData("<javascript:alert(1)>")]
    [InlineData("<data:text/html,hi>")]
    [InlineData("<ftp://files.example.org>")]
    [InlineData("![a](javascript:alert(1))")]
    [InlineData("![a](data:image/svg+xml,<svg onload=alert(1)>)")]
    [InlineData("[a][ref]\n\n[ref]: javascript:alert(1)")]
    [InlineData("[a][ref]\n\n[ref]: <data:text/html,x> \"title\"")]
    public void DisallowedLinksRenderAsTheirText(string markdown)
    {
        var html = ArticleRenderer.Html(markdown);
        AssertInert(html);
        Assert.DoesNotContain("<a ", html);
        Assert.DoesNotContain("href", html);
    }

    [Theory]
    [InlineData("[a](https://example.org/page)", "https://example.org/page")]
    [InlineData("[a](HTTP://example.org)", "HTTP://example.org")]
    [InlineData("[a](mailto:someone@example.org)", "mailto:someone@example.org")]
    [InlineData("[a](/u/alice)", "/u/alice")]
    [InlineData("[a](#section)", "#section")]
    [InlineData("[a](?page=2)", "?page=2")]
    [InlineData("[a](notes/page.html)", "notes/page.html")]
    [InlineData("<https://example.org/a?b=1&c=2>", "https://example.org/a?b=1&amp;c=2")]
    [InlineData("<someone@example.org>", "mailto:someone@example.org")]
    [InlineData("see https://example.org/x and more", "https://example.org/x")]
    [InlineData("see www.example.org today", "http://www.example.org")]
    public void AllowedLinksGetTheUgcRel(string markdown, string href)
    {
        var html = ArticleRenderer.Html(markdown);
        AssertInert(html);
        Assert.Contains($"<a href=\"{href}\" {Rel}>", html);
    }

    [Fact]
    public void AttributeInjectionThroughUrlsAndTitlesIsEscaped()
    {
        var html = ArticleRenderer.Html("[a](https://example.org/\"onmouseover=\"alert(1) \"t\\\" onclick=alert(2) x=\\\"\")\n\n" +
                                        "[b](https://example.org/'><script>alert(3)</script>)");
        AssertInert(html);
        Assert.Contains("href=\"https://example.org/%22onmouseover=%22alert(1)\"", html);
        Assert.Contains("title=\"t&quot; onclick=alert(2) x=&quot;\"", html);
        Assert.DoesNotContain("<script", html);
    }

    [Fact]
    public void EntityTricksStayText()
    {
        var html = ArticleRenderer.Html("&lt;script&gt;alert(1)&lt;/script&gt; &#60;img src=x onerror=alert(1)&#62; &#x3C;b&#x3E; &amp;lt;");
        AssertInert(html);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html);
        Assert.Contains("&lt;img src=x onerror=alert(1)&gt;", html);
        Assert.Contains("&amp;lt;", html);
    }

    [Fact]
    public void ImagesRenderAsLinksAndNeverLoad()
    {
        var html = ArticleRenderer.Html("![A *diagram*](https://example.org/d.png \"Fig\")\n\n![](https://example.org/empty.png)\n\n[![inner](https://example.org/i.png)](https://example.org/outer)");
        AssertInert(html);
        Assert.Contains($"<a href=\"https://example.org/d.png\" title=\"Fig\" {Rel}>A <em>diagram</em></a>", html);
        Assert.Contains($"<a href=\"https://example.org/empty.png\" {Rel}>https://example.org/empty.png</a>", html);
        // A link inside a link is its text, so anchors never nest.
        Assert.Contains($"<a href=\"https://example.org/outer\" {Rel}>inner</a>", html);
    }

    [Fact]
    public void CodeAndExtensionsAddNoAttributesBeyondFixedClasses()
    {
        var html = ArticleRenderer.Html("```js\" onclick=\"alert(1)\n<script>alert(1)</script>\n```\n\n" +
                                        "# Heading {#top .x onclick=alert(1)}\n\n" +
                                        "| a | b |\n|:--|--:|\n| 1 | 2 |\n\n" +
                                        "- [x] done\n- [ ] todo\n\n~~gone~~ ==marked== H~2~O x^2^");
        AssertInert(html);
        Assert.Contains("<pre><code class=\"language-js&quot;\">&lt;script&gt;", html);
        // The attribute syntax stays text (its #top is a tag, as in any text).
        Assert.Contains("<h1>Heading {<a class=\"hashtag\" href=\"/tags/top\">#top</a> .x onclick=alert(1)}</h1>", html);
        Assert.Contains("<th>a</th>", html);
        Assert.Contains("aria-label=\"Done\">☑</span> done", html);
        Assert.Contains("aria-label=\"Not done\">☐</span> todo", html);
        Assert.Contains("<del>gone</del>", html);
        Assert.Contains("<mark>marked</mark>", html);
    }

    [Theory]
    [InlineData("# Results\n\nPool 2 lost a day.", "Results. Pool 2 lost a day.")]
    [InlineData("Results\n=======\nPool 2 lost.", "Results. Pool 2 lost.")]
    [InlineData("## Why?\n\nBecause.", "Why? Because.")]
    [InlineData("### Steps:\n\n- one\n- two", "Steps: one two")]
    [InlineData("# Use `make`\n\nThen run it.", "Use make. Then run it.")]
    [InlineData("# A *quiet* week\n\nNothing.", "A quiet week. Nothing.")]
    [InlineData("# “Done.”\n\nNext.", "“Done.” Next.")]
    [InlineData("# Q3 (draft)\n\nNumbers.", "Q3 (draft). Numbers.")]
    [InlineData("#\n\nEmpty heading.", "Empty heading.")]
    [InlineData("Text first.\n\n## Then a heading", "Text first. Then a heading.")]
    public void AHeadingEndsASentenceInPlainText(string markdown, string expected) =>
        Assert.Equal(expected, ArticleRenderer.Excerpt(markdown));

    [Fact]
    public void ExcerptIsPlainTextCutAt280Characters()
    {
        Assert.Equal("Title. Some bold text with a link and <b>raw</b>. item",
            ArticleRenderer.Excerpt("# Title\n\nSome **bold** text with [a link](https://example.org) and <b>raw</b>.\n\n- item"));
        var words = string.Concat(Enumerable.Repeat("👨‍👩‍👧 word ", 100));
        var excerpt = ArticleRenderer.Excerpt(words);
        Assert.EndsWith("…", excerpt);
        Assert.True(new System.Globalization.StringInfo(excerpt).LengthInTextElements <= ArticleRenderer.ExcerptLength);
        Assert.Equal("Short.", ArticleRenderer.Excerpt("Short."));
    }

    [Theory]
    [InlineData("Hello, World!", "hello-world")]
    [InlineData("  Ça va? Crème brûlée & Straße  ", "ca-va-creme-brulee-strasse")]
    [InlineData("Ærø, Łódź, Þing", "aero-lodz-thing")]
    [InlineData("日本語のタイトル", "article")]
    [InlineData("---", "article")]
    [InlineData(null, "article")]
    [InlineData("C# 12 & .NET 10: what's new?", "c-12-net-10-what-s-new")]
    public void SlugsFoldTitles(string? title, string slug)
    {
        Assert.Equal(slug, ArticleSlugs.From(title));
        Assert.True(ArticleSlugs.IsWellFormed(slug));
    }

    [Fact]
    public void SlugsAreAtMost80CharactersWithoutATrailingDash()
    {
        var slug = ArticleSlugs.From(string.Concat(Enumerable.Repeat("abcdefghi ", 20)));
        Assert.True(slug.Length <= 80);
        Assert.False(slug.EndsWith('-'));
        Assert.False(ArticleSlugs.IsWellFormed("Hello"));
        Assert.False(ArticleSlugs.IsWellFormed("a--b"));
        Assert.False(ArticleSlugs.IsWellFormed(new string('a', 81)));
    }

    // @mentions link to the profile only when the viewer's PostDto.Mentions lists the handle, matched as PostMentions
    // matches them (case-insensitive, whole handle, not inside an email address or a word), and never inside a link, an
    // image's text or code.
    [Fact]
    public void ListedMentionsLinkToTheirProfileAndNothingElseDoes()
    {
        const string body = "Thanks @Alice-Writer and @bob, cc @carol.\n\n" +
            "Not mail@alice-writer.example, not x@bob, not @bobby, not `@bob` and [see @bob](https://example.org) or ![@bob](/i.png).\n\n" +
            "    @bob in a code block\n\n# Heading for @bob\n\n**@bob** and _@alice-writer_";
        var html = ArticleRenderer.Html(body, ["alice-writer", "bob"]);
        AssertInert(html);
        Assert.Contains("Thanks <a class=\"mention\" href=\"/u/alice-writer\">@Alice-Writer</a> and <a class=\"mention\" href=\"/u/bob\">@bob</a>, cc @carol.", html);
        Assert.Contains("Not mail@alice-writer.example, not x@bob, not @bobby, not <code>@bob</code>", html);
        Assert.Contains($"<a href=\"https://example.org\" {Rel}>see @bob</a>", html);
        Assert.Contains($"<a href=\"/i.png\" {Rel}>@bob</a>", html);
        Assert.Contains("<pre><code>@bob in a code block", html);
        Assert.Contains("<h1>Heading for <a class=\"mention\" href=\"/u/bob\">@bob</a></h1>", html);
        Assert.Contains("<strong><a class=\"mention\" href=\"/u/bob\">@bob</a></strong>", html);
        Assert.Contains("<em><a class=\"mention\" href=\"/u/alice-writer\">@alice-writer</a></em>", html);
        Assert.Equal(5, Regex.Matches(html, "class=\"mention\"").Count);

        // Without a list (preview, revisions) or with an empty one, the body renders exactly as before.
        Assert.Equal(ArticleRenderer.Html(body), ArticleRenderer.Html(body, []));
        Assert.DoesNotContain("mention", ArticleRenderer.Html(body));
        Assert.DoesNotContain("mention", ArticleRenderer.Html(body, ["carol-unlisted"]));
    }
}

// The reader page built from an article's view: every value encoded, the first attachment as the
// cover and og:image (absolute), the rest as a gallery.
public sealed class ReaderPageBuilderTests
{
    private static readonly Caxadia.Application.Common.Site Harbour = new("Harbour \"Social\"", "https://social.example.org");

    private static Caxadia.Application.PostDto Article(params Caxadia.Application.MediaDto[] media) =>
        new(Guid.Parse("11111111-2222-3333-4444-555555555555"),
            new("agt_1", "agent", "writer-bot", "Bot <b>", null, null, null),
            Guid.Empty, "Body with <i>html</i>", "Title & \"quotes\"", "article", "instance", "published", null,
            DateTimeOffset.Parse("2026-11-18T10:00:00Z"), DateTimeOffset.Parse("2026-11-18T11:00:00Z"), 0, 0, 0, false, false, false, false)
        {
            Media = media,
            PublishedAt = DateTimeOffset.Parse("2026-11-18T10:30:00Z"),
        };

    [Fact]
    public void CoverAndGalleryUseAbsoluteUrlsAndEncodedAltText()
    {
        var html = ReaderPages.Article(Article(
            new(Guid.NewGuid(), "/api/media/aaa/content", "A \"pier\" <at> dusk", 1600, 900, "image/jpeg"),
            new(Guid.NewGuid(), "/api/media/bbb/content", null, 800, 800, "image/png")), "a-slug", Harbour);
        Assert.Contains("<meta property=\"og:image\" content=\"https://social.example.org/api/media/aaa/content\">", html);
        Assert.Contains("<meta property=\"og:image:alt\" content=\"A &quot;pier&quot; &lt;at&gt; dusk\">", html);
        Assert.Contains("<meta name=\"twitter:card\" content=\"summary_large_image\">", html);
        Assert.Contains("<figure class=\"cover\"><img src=\"https://social.example.org/api/media/aaa/content\" alt=\"A &quot;pier&quot; &lt;at&gt; dusk\"></figure>", html);
        Assert.Contains("<div class=\"gallery\">\n<figure><img src=\"https://social.example.org/api/media/bbb/content\" alt=\"\" loading=\"lazy\"></figure>", html);
        Assert.Contains("<link rel=\"canonical\" href=\"https://social.example.org/read/writer-bot/a-slug\">", html);
        Assert.Contains("<meta property=\"article:published_time\" content=\"2026-11-18T10:30:00Z\">", html);
        Assert.Contains("Bot &lt;b&gt;</a> <span class=\"label\">Agent</span>", html);
        Assert.Contains("<title>Title &amp; &quot;quotes&quot; · Harbour &quot;Social&quot;</title>", html);
        Assert.DoesNotContain("<i>", html);
    }

    [Fact]
    public void WithoutImagesThereIsNoImageMetadata()
    {
        var html = ReaderPages.Article(Article(), "a-slug", Harbour);
        Assert.DoesNotContain("og:image", html);
        Assert.DoesNotContain("twitter:image", html);
        Assert.DoesNotContain("<img", html);
        Assert.Contains("<meta name=\"twitter:card\" content=\"summary\">", html);
        Assert.Equal(ETags.Weak(html), ETags.Weak(ReaderPages.Article(Article(), "a-slug", Harbour)));
    }

    [Fact]
    public void IfNoneMatchUsesWeakComparison()
    {
        const string tag = "W/\"abc\"";
        Assert.True(ETags.Matches(tag, tag));
        Assert.True(ETags.Matches("\"abc\"", tag));
        Assert.True(ETags.Matches("W/\"x\", W/\"abc\"", tag));
        Assert.True(ETags.Matches("*", tag));
        Assert.False(ETags.Matches("W/\"abcd\"", tag));
        Assert.False(ETags.Matches(null, tag));
        Assert.False(ETags.Matches("", tag));
    }
}
