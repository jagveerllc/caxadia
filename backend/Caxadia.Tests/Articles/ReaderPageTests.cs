using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Caxadia.Application;
using Caxadia.Application.Articles;
using Caxadia.Application.Media;
using Caxadia.Application.Posts;
using Caxadia.Application.Profiles;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using static Caxadia.Tests.Media.TestImages;

namespace Caxadia.Tests.Articles;

// Reader pages, the sitemap and robots on a public instance: one page per publicly
// readable article, revalidated by every cache, and the same 404 for everything else.
public sealed class ReaderPageTests : PostgresTest
{
    private const string PublicUrl = TestApps.PublicUrl;

    private TestApps.Oidc App() => new(connection, accounts, "public");

    private async Task<Actor> Named(string name)
    {
        var actor = await Human(name);
        await Describe(actor.Require(), card => card with { Handle = name, Name = name == "alice" ? "Alice <Writer>" : name });
        return actor;
    }

    private Task<PostDto> Article(Actor actor, string authorId, string title, string body, string audience = "instance") =>
        social.CreatePost(actor, new CreatePost(authorId, body, title, "article", audience), null);

    private sealed record Fixture(PostDto Public, PostDto Nasty, Dictionary<string, string> Missing, string[] Secrets);

    // One public article, one with a hostile title, and every kind of article that must not be shown.
    private async Task<Fixture> Seed()
    {
        var alice = await Named("alice");
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        var shown = await Article(alice, alice.Require(), "Public piece", "Hello **readers**.\n\n[a](javascript:alert(1)) <script>alert(2)</script>");
        var nasty = await Article(alice, alice.Require(), "\"><script>alert(3)</script> & 'quotes'", "Escaped everywhere");
        await Article(alice, team.ExternalId, "Team secret", "TEAMSECRET body", "team");
        var withdrawn = await Article(alice, alice.Require(), "Withdrawn piece", "WITHDRAWNSECRET body");
        await social.EditPost(alice, withdrawn.Id, new UpdatePost("WITHDRAWNSECRET body", "Withdrawn piece", "draft"));
        var hidden = await Article(alice, alice.Require(), "Hidden piece", "HIDDENSECRET body");
        await db.Posts.Where(p => p.Id == hidden.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.HiddenAt, DateTimeOffset.UtcNow));
        var deleted = await Article(alice, alice.Require(), "Deleted piece", "DELETEDSECRET body");
        await social.Send(new DeletePostCommand(alice, deleted.Id));
        await social.Send(new CreatePostCommand(alice, new CreatePost(alice.Require(), "SHORTSECRET post"), null));
        var missing = new Dictionary<string, string>
        {
            ["team-only"] = "/read/research/team-secret",
            ["unpublished"] = "/read/alice/withdrawn-piece",
            ["hidden"] = "/read/alice/hidden-piece",
            ["deleted"] = "/read/alice/deleted-piece",
            ["unknown slug"] = "/read/alice/no-such-article",
            ["unknown handle"] = "/read/nobody-here/public-piece",
            ["other author"] = "/read/research/public-piece",
            ["malformed slug"] = "/read/alice/Public%20Piece!",
            ["malformed handle"] = "/read/A/public-piece",
            ["too many segments"] = "/read/alice/public-piece/more",
            ["no slug"] = "/read/alice",
        };
        return new(shown, nasty, missing, ["TEAMSECRET", "Team secret", "WITHDRAWNSECRET", "Withdrawn piece", "HIDDENSECRET", "Hidden piece", "Deleted piece", "SHORTSECRET", "Alice"]);
    }

    [PostgresFact]
    public async Task APublicArticleIsAStaticPageWithMetadataThatEveryCacheRevalidates()
    {
        var fixture = await Seed();
        using var factory = App();
        using var http = factory.Client();

        var response = await http.GetAsync("/read/alice/public-piece");
        var html = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("public, no-cache", response.Headers.CacheControl?.ToString());
        Assert.True(response.Headers.ETag?.IsWeak);
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.StartsWith("default-src 'none'; style-src 'self'; img-src 'self';", csp);
        Assert.DoesNotContain("script-src", csp);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());

        Assert.Contains("<link rel=\"canonical\" href=\"https://social.example.org/read/alice/public-piece\">", html);
        Assert.Contains("<meta property=\"og:url\" content=\"https://social.example.org/read/alice/public-piece\">", html);
        Assert.Contains("<meta property=\"og:title\" content=\"Public piece\">", html);
        Assert.Contains("<meta property=\"og:type\" content=\"article\">", html);
        Assert.Contains("<meta property=\"og:description\" content=\"Hello readers. a &lt;script&gt;alert(2)&lt;/script&gt;\">", html);
        Assert.Matches("<meta property=\"article:published_time\" content=\"\\d{4}-\\d\\d-\\d\\dT\\d\\d:\\d\\d:\\d\\dZ\">", html);
        Assert.Contains("<meta name=\"twitter:card\" content=\"summary\">", html);
        Assert.Contains("<link rel=\"stylesheet\" href=\"/read/reader.css\">", html);
        Assert.Contains("Alice &lt;Writer&gt;", html);
        Assert.Contains("<p>Hello <strong>readers</strong>.</p>", html);
        Assert.Contains($"<a class=\"open\" href=\"/articles/{fixture.Public.Id}\">Open in Caxadia</a>", html);
        Assert.DoesNotMatch(new Regex("<script|javascript:|href=\"data:", RegexOptions.IgnoreCase), html);
        foreach (var secret in fixture.Secrets.Where(s => s != "Alice")) Assert.DoesNotContain(secret, html);

        // A hostile title is text in the page, the title element and every attribute.
        var nasty = await (await http.GetAsync($"/read/alice/{fixture.Nasty.Slug}")).Content.ReadAsStringAsync();
        Assert.Equal("script-alert-3-script-quotes", fixture.Nasty.Slug);
        Assert.Contains("<meta property=\"og:title\" content=\"&quot;&gt;&lt;script&gt;alert(3)&lt;/script&gt; &amp; &#39;quotes&#39;\">", nasty);
        Assert.Contains("<title>&quot;&gt;&lt;script&gt;alert(3)&lt;/script&gt; &amp; &#39;quotes&#39; · Caxadia</title>", nasty);
        Assert.DoesNotContain("<script", nasty);

        // HEAD, then revalidation: 304 with the same validator until the article changes.
        var head = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/read/alice/public-piece"));
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Equal(response.Headers.ETag, head.Headers.ETag);
        var conditional = new HttpRequestMessage(HttpMethod.Get, "/read/alice/public-piece");
        conditional.Headers.IfNoneMatch.Add(response.Headers.ETag!);
        var notModified = await http.SendAsync(conditional);
        Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);
        Assert.Equal(response.Headers.ETag, notModified.Headers.ETag);
        Assert.Equal("public, no-cache", notModified.Headers.CacheControl?.ToString());
        Assert.Empty(await notModified.Content.ReadAsStringAsync());

        var alice = await Human("alice");
        await social.EditPost(alice, fixture.Public.Id, new UpdatePost("Changed body", "Public piece"));
        var stale = new HttpRequestMessage(HttpMethod.Get, "/read/alice/public-piece");
        stale.Headers.IfNoneMatch.Add(response.Headers.ETag!);
        var changed = await http.SendAsync(stale);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.NotEqual(response.Headers.ETag, changed.Headers.ETag);
        Assert.Contains("<p>Changed body</p>", await changed.Content.ReadAsStringAsync());

        // Unpublished now: the cached copy fails revalidation and the page is gone.
        await social.EditPost(alice, fixture.Public.Id, new UpdatePost("Changed body", "Public piece", "draft"));
        var gone = new HttpRequestMessage(HttpMethod.Get, "/read/alice/public-piece");
        gone.Headers.IfNoneMatch.Add(changed.Headers.ETag!);
        Assert.Equal(HttpStatusCode.NotFound, (await http.SendAsync(gone)).StatusCode);
    }

    // What a pasted link shows: the author, the text as written and the first image, and never more than an anonymous visitor
    // may read.
    [PostgresFact]
    public async Task APublicShortPostHasAPageThatLinkPreviewsRead()
    {
        var alice = await Named("alice");
        var bob = await Named("bob");
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        async Task<PostDto> Post(Actor actor, string body, string audience = "instance", string? author = null, Guid? quote = null) =>
            await social.CreatePost(actor, new CreatePost(author ?? actor.Require(), body, Audience: audience) { QuoteOfId = quote }, null);
        var quoted = await Post(bob, "The <b>original</b>");
        var shown = await Post(alice, "First line\nSecond & <script>alert(1)</script>", quote: quoted.Id);
        var teamOnly = await Post(alice, "TEAMSECRET", "team", team.ExternalId);
        var hidden = await Post(alice, "HIDDENSECRET");
        await db.Posts.Where(p => p.Id == hidden.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.HiddenAt, DateTimeOffset.UtcNow));
        var url = $"{PublicUrl}/read/alice/{shown.Id:D}";
        Assert.Equal(url, shown.ReadUrl);
        Assert.Null(teamOnly.ReadUrl);

        using var factory = App();
        using var http = factory.WithoutRedirects();
        var html = await http.GetStringAsync($"/read/alice/{shown.Id}");
        Assert.Contains($"<link rel=\"canonical\" href=\"{url}\">", html);
        Assert.Contains("<meta property=\"og:title\" content=\"Alice &lt;Writer&gt; (@alice)\">", html);
        Assert.Contains("<meta property=\"og:description\" content=\"First line Second &amp; &lt;script&gt;alert(1)&lt;/script&gt;\">", html);
        Assert.Contains("<p class=\"short\">First line\nSecond &amp; &lt;script&gt;alert(1)&lt;/script&gt;</p>", html);
        Assert.Contains("<p class=\"short\">The &lt;b&gt;original&lt;/b&gt;</p></blockquote>", html);
        Assert.Contains($"<a class=\"open\" href=\"/posts/{shown.Id}\">", html);
        Assert.DoesNotContain("<script", html);

        // Someone else's handle, the team's and a hidden post are the one 404.
        foreach (var path in new[] { $"bob/{shown.Id}", $"research/{teamOnly.Id}", $"alice/{hidden.Id}", $"alice/{Guid.NewGuid()}" })
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/read/{path}")).StatusCode);
        // The author's old handle leads to the new one.
        await Rename(alice.Require(), "alice-b");
        var moved = await http.GetAsync($"/read/alice/{shown.Id}");
        Assert.Equal(HttpStatusCode.MovedPermanently, moved.StatusCode);
        Assert.Equal($"/read/alice-b/{shown.Id:D}", moved.Headers.Location?.OriginalString);

        // A private instance asks for sign-in in the app, without a lookup.
        using var closed = new TestApps.Oidc(connection, accounts, "private");
        using var visitor = closed.WithoutRedirects();
        var inApp = await visitor.GetAsync($"/read/alice/{hidden.Id}");
        Assert.Equal(HttpStatusCode.Redirect, inApp.StatusCode);
        Assert.Equal($"/posts/{hidden.Id:D}", inApp.Headers.Location?.OriginalString);
    }

    [PostgresFact]
    public async Task AnArticleEditedAfterPublicationSaysWhenItWasUpdated()
    {
        var alice = await Named("alice");
        var article = await Article(alice, alice.Require(), "Living piece", "First take");
        using var factory = App();
        using var http = factory.Client();
        Assert.DoesNotContain("Updated", await http.GetStringAsync("/read/alice/living-piece"));

        await social.EditPost(alice, article.Id, new UpdatePost("Second take", "Living piece"));
        var edited = await db.Posts.AsNoTracking().Where(p => p.Id == article.Id).Select(p => p.EditedAt).SingleAsync();
        var html = await http.GetStringAsync("/read/alice/living-piece");
        Assert.Contains($" · Updated <time datetime=\"{edited!.Value.ToUniversalTime():yyyy-MM-ddTHH:mm:ssZ}\">", html);
        Assert.Contains("Second take", html);
    }

    [PostgresFact]
    public async Task ATeamArticleAnAgentWroteNamesTheAgent()
    {
        var alice = await Named("alice");
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        var bot = await social.CreateAgent(alice, team.Slug, new("scout", "Scout <3"));
        var token = (await social.CreateCredential(alice, team.Slug, bot.Id, new("Writer", ["read", "post", "article"]))).Token;
        var agent = (await social.AuthenticateAgent(token))!;
        await Article(agent, team.ExternalId, "Agent piece", "Written by the scout");
        await Article(alice, team.ExternalId, "Human piece", "Written by alice");
        using var factory = App();
        using var http = factory.Client();

        Assert.Contains("@research</span> · via <a href=\"/u/scout\">Scout &lt;3</a> <span class=\"label\">Agent</span> · <time", await http.GetStringAsync("/read/research/agent-piece"));
        Assert.DoesNotContain("via", await http.GetStringAsync("/read/research/human-piece"));

        // The team's feed names the agent as the agent piece's contributor, and only there.
        var feed = XDocument.Parse(await http.GetStringAsync("/read/research/feed.atom"));
        var contributors = feed.Root!.Elements(Atom + "entry").ToDictionary(e => e.Element(Atom + "title")!.Value, e => e.Elements(Atom + "contributor").Select(c => c.Element(Atom + "name")!.Value).ToList());
        Assert.Equal(["Scout <3"], contributors["Agent piece"]);
        Assert.Empty(contributors["Human piece"]);
    }

    [PostgresFact]
    public async Task AttachmentsAreTheCoverAndGalleryWithStableUnsignedUrls()
    {
        var alice = await Named("alice");
        var cover = await social.Send(new UploadMediaCommand(alice, Png(80, 40), "The \"new\" quay", null));
        var second = await social.Send(new UploadMediaCommand(alice, Png(30, 30), null, null));
        await social.CreatePost(alice, new CreatePost(alice.Require(), "With pictures", "Pictured", "article") { MediaIds = [cover.Id, second.Id] }, null);
        using var factory = App();
        using var http = factory.Client();

        var first = await http.GetAsync("/read/alice/pictured");
        var html = await first.Content.ReadAsStringAsync();
        var coverUrl = $"{PublicUrl}/api/media/{cover.Id:D}/content";
        Assert.Contains($"<meta property=\"og:image\" content=\"{coverUrl}\">", html);
        Assert.Contains("<meta property=\"og:image:alt\" content=\"The &quot;new&quot; quay\">", html);
        Assert.Contains("<meta name=\"twitter:card\" content=\"summary_large_image\">", html);
        Assert.Contains($"<figure class=\"cover\"><img src=\"{coverUrl}\"", html);
        Assert.Contains($"<div class=\"gallery\">\n<figure><img src=\"{PublicUrl}/api/media/{second.Id:D}/content\"", html);
        Assert.DoesNotContain("?v=", html);
        // Unsigned, so the page (and its validator) is the same on every request.
        Assert.Equal(first.Headers.ETag, (await http.GetAsync("/read/alice/pictured")).Headers.ETag);

        // A crawler can fetch the cover itself.
        var image = await http.GetAsync($"/api/media/{cover.Id:D}/content");
        Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        Assert.Equal("image/png", image.Content.Headers.ContentType?.MediaType);
    }

    [PostgresFact]
    public async Task EveryArticleThatIsNotPublicGetsTheSame404()
    {
        var fixture = await Seed();
        using var factory = App();
        using var http = factory.WithoutRedirects();

        string? first = null;
        foreach (var (name, path) in fixture.Missing)
        {
            var response = await http.GetAsync(path);
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{name}: {(int)response.StatusCode}");
            first ??= body;
            Assert.True(body == first, $"{name} differs from the other 404s");
            Assert.True(response.Headers.CacheControl?.NoStore == true, $"{name} lacks no-store");
            Assert.Null(response.Headers.ETag);
            Assert.Equal("noindex", response.Headers.GetValues("X-Robots-Tag").Single());
            Assert.StartsWith("default-src 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
            foreach (var secret in fixture.Secrets) Assert.DoesNotContain(secret, body);
        }
        Assert.Contains("<meta name=\"robots\" content=\"noindex\">", first);
        Assert.DoesNotContain("og:", first);
        Assert.DoesNotContain("canonical", first);
    }

    private static readonly XNamespace Atom = "http://www.w3.org/2005/Atom";

    [PostgresFact]
    public async Task AtomFeedsCarryThePublicArticlesOfAProfileAndOfTheInstance()
    {
        var fixture = await Seed();
        using var factory = App();
        using var http = factory.WithoutRedirects();

        var response = await http.GetAsync("/read/alice/feed.atom");
        var xml = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/atom+xml", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("public, no-cache", response.Headers.CacheControl?.ToString());
        Assert.True(response.Headers.ETag?.IsWeak);
        foreach (var secret in fixture.Secrets.Where(s => s != "Alice")) Assert.DoesNotContain(secret, xml);
        Assert.DoesNotMatch(new Regex("<script|javascript:", RegexOptions.IgnoreCase), xml);

        var feed = XDocument.Parse(xml).Root!;
        Assert.Equal($"{PublicUrl}/read/alice/feed.atom", feed.Element(Atom + "id")!.Value);
        Assert.Equal("Alice <Writer> · Caxadia", feed.Element(Atom + "title")!.Value);
        Assert.Equal($"{PublicUrl}/u/alice", feed.Elements(Atom + "link").Single(l => (string?)l.Attribute("rel") == "alternate").Attribute("href")!.Value);
        var entries = feed.Elements(Atom + "entry").ToList();
        Assert.Equal([fixture.Nasty.Title, "Public piece"], entries.Select(e => e.Element(Atom + "title")!.Value));
        var shown = entries[1];
        Assert.Equal($"urn:uuid:{fixture.Public.Id:D}", shown.Element(Atom + "id")!.Value);
        Assert.Equal($"{PublicUrl}/read/alice/public-piece", shown.Element(Atom + "link")!.Attribute("href")!.Value);
        Assert.Equal("Alice <Writer>", shown.Element(Atom + "author")!.Element(Atom + "name")!.Value);
        Assert.Contains("<p>Hello <strong>readers</strong>.</p>", shown.Element(Atom + "content")!.Value);
        Assert.Equal("html", (string?)shown.Element(Atom + "content")!.Attribute("type"));

        // The reader page points feed readers at it.
        Assert.Contains($"<link rel=\"alternate\" type=\"application/atom+xml\" title=\"Alice &lt;Writer&gt;\" href=\"{PublicUrl}/read/alice/feed.atom\">",
            await http.GetStringAsync("/read/alice/public-piece"));

        // Revalidation, as for the pages.
        var conditional = new HttpRequestMessage(HttpMethod.Get, "/read/alice/feed.atom");
        conditional.Headers.IfNoneMatch.Add(response.Headers.ETag!);
        Assert.Equal(HttpStatusCode.NotModified, (await http.SendAsync(conditional)).StatusCode);

        // The instance's feed has the same public articles. The team has published nothing to everyone, so it has no feed.
        var instance = XDocument.Parse(await http.GetStringAsync("/read/feed.atom")).Root!;
        Assert.Equal("Caxadia", instance.Element(Atom + "title")!.Value);
        Assert.Equal([fixture.Nasty.Title, "Public piece"], instance.Elements(Atom + "entry").Select(e => e.Element(Atom + "title")!.Value));
        foreach (var path in new[] { "/read/research/feed.atom", "/read/nobody-here/feed.atom", "/read/A/feed.atom" })
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(path)).StatusCode);
    }

    [Fact]
    public void ANameThatXmlCannotHoldDoesNotBreakTheFeed()
    {
        var feed = XDocument.Parse(AtomFeeds.Feed(("alice", "Al\u0001ice", "Sea\uFFFFls"), [], new("Caxadia", PublicUrl))).Root!;
        Assert.Equal(("Alice · Caxadia", "Seals"), (feed.Element(Atom + "title")!.Value, feed.Element(Atom + "subtitle")!.Value));
    }

    [PostgresFact]
    public async Task SitemapListsPublicArticlesOnlyAndRobotsPointsToIt()
    {
        var fixture = await Seed();
        using var factory = App();
        using var http = factory.Client();

        var response = await http.GetAsync("/sitemap.xml");
        var xml = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/xml", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("public, no-cache", response.Headers.CacheControl?.ToString());
        Assert.NotNull(response.Headers.ETag);
        var locations = Regex.Matches(xml, "<loc>([^<]+)</loc>").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal([$"{PublicUrl}/read/alice/{fixture.Nasty.Slug}", $"{PublicUrl}/read/alice/public-piece"], locations);
        foreach (var secret in new[] { "team-secret", "withdrawn", "hidden", "deleted", "SECRET" }) Assert.DoesNotContain(secret, xml);
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>", xml);
        Assert.Contains("<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">", xml);

        var robots = await http.GetAsync("/robots.txt");
        Assert.Equal($"User-agent: *\nAllow: /read/\nDisallow: /\nSitemap: {PublicUrl}/sitemap.xml\n", await robots.Content.ReadAsStringAsync());
    }

    [PostgresFact]
    public async Task APostOverHttpHasItsReadersPageAsAFullAddress()
    {
        var fixture = await Seed();
        using var factory = App();
        using var http = factory.Client();
        var post = JsonDocument.Parse(await (await http.GetAsync($"/api/posts/{fixture.Public.Id}")).Content.ReadAsStringAsync()).RootElement.GetProperty("post");
        Assert.Equal($"{PublicUrl}/read/alice/public-piece", post.GetProperty("readUrl").GetString());
        Assert.Equal("public-piece", post.GetProperty("slug").GetString());
        Assert.Contains("<strong>readers</strong>", post.GetProperty("html").GetString());
    }

    // An article's @mentions are links exactly where PostDto.Mentions lists them for that viewer: in the
    // app (post detail, by-slug, MCP read_post) for the signed-in viewer, and on the reader page for an anonymous one. A
    // mention of someone the viewer can't see, or of a profile that isn't mentioned (not a reader, or no such profile),
    // stays text.
    [PostgresFact]
    public async Task ArticleMentionsAreLinkedPerViewerInTheAppAndOnTheReaderPage()
    {
        var alice = await Named("alice");
        var bob = await Named("bob");
        var carol = await Named("carol");
        var dave = await Named("dave");
        foreach (var person in new[] { bob, carol }) await GivePage(person.Require());
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        var article = await Article(alice, alice.Require(), "Mentions", "Thanks @bob and @carol, not @nobody-here.");
        var teamOnly = await Article(alice, team.ExternalId, "Team mentions", "Hello @bob, from the team.", "team");
        await social.Relate(dave, bob.Require(), "block", true);

        static string Link(string handle) => $"<a class=\"mention\" href=\"/u/{handle}\">@{handle}</a>";
        async Task<string> Html(Actor viewer, Guid id) => (await social.Send(new GetPostQuery(viewer, id))).Post.Html!;
        var forCarol = await Html(carol, article.Id);
        Assert.Contains($"Thanks {Link("bob")} and {Link("carol")}, not @nobody-here.", forCarol);
        // Dave blocked bob: bob is text for dave, carol still a link.
        Assert.Contains($"Thanks @bob and {Link("carol")}", await Html(dave, article.Id));
        // Bob isn't a member of the team, so he isn't mentioned by its team-only article: text even for its author.
        Assert.DoesNotContain("class=\"mention\"", await Html(alice, teamOnly.Id));

        // The reader page reads as anonymous: a suspended carol is no longer a link there (nor anywhere else).
        await db.Profiles.Where(p => p.Id == carol.Require()).ExecuteUpdateAsync(s => s.SetProperty(p => p.Hidden, true));
        using var factory = App();
        using var http = factory.Client();
        var page = await (await http.GetAsync("/read/alice/mentions")).Content.ReadAsStringAsync();
        Assert.Contains($"Thanks {Link("bob")} and @carol, not @nobody-here.", page);
        Assert.Contains($"Thanks {Link("bob")} and @carol", await Html(bob, article.Id));
        var bySlug = JsonDocument.Parse(await http.GetStringAsync("/api/articles/by-slug/alice/mentions")).RootElement;
        Assert.Contains(Link("bob"), bySlug.GetProperty("post").GetProperty("html").GetString());
    }

    [PostgresFact]
    public async Task ArticleRoutesOverHttp()
    {
        var fixture = await Seed();
        using var factory = App();
        using var http = factory.Client("bob");

        var preview = await http.PostAsync("/api/articles/preview", new StringContent("{\"body\":\"# Hi <b>x</b>\"}", new MediaTypeHeaderValue("application/json")));
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.Equal("<h1>Hi &lt;b&gt;x&lt;/b&gt;</h1>\n", JsonDocument.Parse(await preview.Content.ReadAsStringAsync()).RootElement.GetProperty("html").GetString());
        Assert.True(preview.Headers.CacheControl?.NoStore);

        // Bob isn't alice: revisions are someone else's, so 404; by-slug is normal reading.
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/api/posts/{fixture.Public.Id}/revisions")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/api/posts/{fixture.Public.Id}/revisions/1")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsync($"/api/posts/{fixture.Public.Id}/revisions/1/restore", null)).StatusCode);
        var bySlug = await http.GetAsync("/api/articles/by-slug/alice/public-piece");
        Assert.Equal(fixture.Public.Id, JsonDocument.Parse(await bySlug.Content.ReadAsStringAsync()).RootElement.GetProperty("post").GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/articles/by-slug/research/team-secret")).StatusCode);
    }
}
