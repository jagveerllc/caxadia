using System.Diagnostics;
using Caxadia.Application;
using Caxadia.Application.Agents;
using Caxadia.Application.Links;
using Caxadia.Application.Media;
using Caxadia.Application.Posts;
using Caxadia.Domain;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using static Caxadia.Tests.FakeWeb;
using static Caxadia.Tests.Media.TestImages;

namespace Caxadia.Tests.Social;

// The card of the page that a post's first link leads to: what the job reads from the page, and when a post has one.
public sealed class LinkPreviewTests : SocialTest
{
    private const string Page = """
        <!doctype html><html><head><title>Plain title</title>
        <meta content="Seals &amp; tides" property="og:title"><meta name='description' content='What the harbour&#39;s seals do when the tide > 4 m.'>
        <meta property="og:image" content="/seals.png"></head><body><title>Not this</title></body></html>
        """;

    [Fact]
    public void APageSaysWhatItsCardShows()
    {
        Assert.Equal(new PageSummary("Seals & tides", "What the harbour's seals do when the tide > 4 m.", "/seals.png"), PageSummary.Of(Page));
        Assert.Equal(new PageSummary("Only a title", "", null), PageSummary.Of("<TITLE lang=en>\n Only\ta &#x202E;title </TITLE>"));
        Assert.Equal("Unquoted", PageSummary.Of("<meta name=twitter:title content=Unquoted>")!.Title);
        Assert.Equal((200, '…'), (PageSummary.Of($"<title>{new string('a', 500)}</title>")!.Title.Length, PageSummary.Of($"<title>{new string('a', 500)}</title>")!.Title[^1]));
        Assert.Null(PageSummary.Of("<p>No title</p>"));
        Assert.Null(PageSummary.Of("<title> &nbsp; </title>"));
        Assert.Null(PageSummary.Of("<title>Another enc\uFFFDding</title>"));
        // Another site's page can't keep the server busy, whatever it holds.
        var watch = Stopwatch.StartNew();
        foreach (var part in new[] { "<meta \"", "<meta a=", "<title", "<title>", "<meta name=a content=b>" })
            PageSummary.Of(string.Concat(Enumerable.Repeat(part, 2_000_000 / part.Length)));
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }

    [PostgresFact]
    public async Task APostShowsTheTitleTextAndPictureOfThePageItLinksTo()
    {
        var alice = await Person("alice");
        var web = new FakeWeb { ["https://harbour.example/seals"] = Html(Page), ["https://harbour.example/seals.png"] = Image(Png(1200, 600)) };
        var post = await Post(alice, "Worth a read (https://harbour.example/seals).");
        Assert.Equal(new LinkDto("https://harbour.example/seals", null, "", "", null), post.Link);   // On its way
        await Run(web);

        var card = (await Detail(alice, post.Id)).Link!;
        Assert.Equal(("https://harbour.example/seals", "Seals & tides", "What the harbour's seals do when the tide > 4 m.", "harbour.example"), (card.Url, card.Title, card.Description, card.Site));
        Assert.Equal((640, 320, "image/png"), (card.Image!.Width, card.Image.Height, card.Image.ContentType));
        Assert.Equal(2, web.Asked.Count);

        // The picture is read as the post is, counts against the author's storage, and is none of the post's own images.
        var bob = await Person("bob");
        var signed = QueryHelpers.ParseQuery((await Detail(bob, post.Id)).Link!.Image!.Url.Split('?')[1]);
        await social.Send(new GetMediaContentQuery(card.Image.Id, signed["v"], signed["e"], signed["s"]));
        Assert.True((await social.Service<ImageStorage>().Used(await PersonalWorkspace(alice), default)) > 0);
        Assert.Empty((await Detail(bob, post.Id)).Media);
        Assert.Empty((await social.Feed(bob, "discover", null, null, null, media: true)).Items);
        await Assert.ThrowsAsync<RuleException>(() => social.EditPost(alice, post.Id, new UpdatePost(Body: "")));

        // The same link stays as it is. Another one replaces the card and its picture.
        Assert.Equal(card.Title, (await social.EditPost(alice, post.Id, new UpdatePost(Body: "Read this: https://harbour.example/seals"))).Link!.Title);
        var other = await social.EditPost(alice, post.Id, new UpdatePost(Body: "Read this: https://harbour.example/boats"));
        Assert.Equal(new LinkDto("https://harbour.example/boats", null, "", "", null), other.Link);
        Assert.NotNull((await db.MediaObjects.AsNoTracking().SingleAsync(m => m.OfLink)).DeletedAt);
        await Run(web);
        Assert.Null((await Detail(alice, post.Id)).Link);   // That page doesn't exist
        await Run(web);
        Assert.Equal(3, web.Asked.Count);                    // And isn't asked for again
    }

    [PostgresFact]
    public async Task ADeletedPostKeepsNothingOfThePage()
    {
        var alice = await Person("alice");
        var post = await Post(alice, "https://harbour.example/seals");
        await Run(new FakeWeb { ["https://harbour.example/seals"] = Html(Page), ["https://harbour.example/seals.png"] = Image(Png()) });
        await social.Send(new DeletePostCommand(alice, post.Id));
        Assert.False(await db.PostLinks.AnyAsync());
        Assert.NotNull((await db.MediaObjects.AsNoTracking().SingleAsync()).DeletedAt);
    }

    [PostgresFact]
    public async Task APostThatChangesWhileThePageIsReadGetsNothingOfIt()
    {
        var alice = await Person("alice");
        var post = await Post(alice, "https://harbour.example/seals");
        await Run(new FakeWeb
        {
            ["https://harbour.example/seals"] = Html(Page),
            ["https://harbour.example/seals.png"] = async _ =>
            {
                await social.EditPost(alice, post.Id, new UpdatePost(Body: "Never mind"));
                return await Image(Png())(null!);
            }
        });
        Assert.Null((await Detail(alice, post.Id)).Link);
        Assert.False(await db.MediaObjects.AnyAsync(m => m.DeletedAt == null));
    }

    [PostgresFact]
    public async Task OnlyAShortPostWithNothingElseToShowHasACard()
    {
        var alice = await Person("alice");
        var image = await social.Send(new UploadMediaCommand(alice, Png(), "Seals", null));
        var first = await Post(alice, "First");
        CreatePost[] without =
        [
            new(alice.Require(), "Nothing to see at harbour.example"),
            new(alice.Require(), $"On this site: {TestApps.PublicUrl}/read/alice/first"),
            new(alice.Require(), "https://harbour.example/seals") { MediaIds = [image.Id] },
            new(alice.Require(), "https://harbour.example/seals") { QuoteOfId = first.Id },
            new(alice.Require(), "https://harbour.example/seals", Title: "An article", Kind: "article"),
        ];
        foreach (var post in without) Assert.Null((await social.CreatePost(alice, post, null)).Link);
        using var off = new SocialHandlers(db, accounts, new ConfigurationBuilder().AddInMemoryCollection([new("Features:linkPreviews", "false")]).Build());
        Assert.Null((await off.CreatePost(alice, new(alice.Require(), "https://harbour.example/seals"), null)).Link);
        Assert.False(await db.PostLinks.AnyAsync());
    }

    // Another site hears of an address when readers do, whoever wrote it.
    [PostgresFact]
    public async Task APageIsAskedForOnlyOnceThePostIsPublished()
    {
        var alice = await Person("alice");
        var team = await Research(alice, await Person("bob"), await Person("vera"));
        await social.Send(new ChangeAgentCommand(alice, team.Slug, team.AgentProfile.Id, new(Approval: ApprovalRules.Always)));
        var web = new FakeWeb { ["https://harbour.example/seals"] = Html(Page), ["https://harbour.example/seals.png"] = Image(Png()) };
        const string Read = "Read https://harbour.example/seals";
        var image = await social.Send(new UploadMediaCommand(alice, Png(), "Seals", null));
        var draft = await social.CreatePost(alice, new(alice.Require(), Read, Status: "draft") { Thread = [new(Read), new(Read) { MediaIds = [image.Id] }] }, null);
        draft = await social.EditPost(alice, draft.Id, new UpdatePost(Read + "?q=secret"));
        var waiting = await Post(team.Agent, team.AgentProfile.Id, Read);
        Assert.Equal(("draft", "waiting"), (draft.Status, waiting.Status));
        Assert.All(draft.Thread!.Append(draft).Append(waiting), post => Assert.Null(post.Link));
        await Run(web);
        Assert.Empty(web.Asked);

        await social.EditPost(alice, draft.Id, new UpdatePost(Read, Status: "published"));
        await social.EditPost(alice, waiting.Id, new UpdatePost(null, Status: "published"));
        await Run(web);
        var published = await Detail(alice, draft.Id);
        Assert.Equal(["Seals & tides", "Seals & tides", null], published.Thread!.Prepend(published).Select(p => p.Link?.Title));   // The last one has an image
        Assert.Equal("Seals & tides", (await Detail(alice, waiting.Id)).Link!.Title);
    }

    [PostgresFact]
    public async Task ACardDoesWithoutAPictureItCannotHave()
    {
        var alice = await Person("alice");
        var web = new FakeWeb { ["https://harbour.example/seals"] = Html(Page), ["https://harbour.example/seals.png"] = Image("<svg/>"u8.ToArray()), ["https://harbour.example/file"] = Image(Png()) };
        var post = await Post(alice, "https://harbour.example/seals");
        var file = await Post(alice, "https://harbour.example/file");
        await Run(web);
        Assert.Equal(("Seals & tides", null), ((await Detail(alice, post.Id)).Link!.Title, (await Detail(alice, post.Id)).Link!.Image));
        Assert.Null((await Detail(alice, file.Id)).Link);   // Not a page
    }

    [PostgresFact]
    public async Task TwoRunsAtOnceAskForEachPageOnce()
    {
        var alice = await Person("alice");
        var web = new FakeWeb();
        var both = new TaskCompletionSource();
        for (var i = 0; i < 2 * LinkPreviewJob.BatchSize; i++)
        {
            var url = $"https://harbour.example/{i}";
            await Post(alice, url);
            web[url] = async _ =>
            {
                if (web.Asked.Count == 2 * LinkPreviewJob.BatchSize) both.TrySetResult();
                await both.Task.WaitAsync(TimeSpan.FromSeconds(4));   // Until the other run has its pages too
                return await Html(Page)(null!);
            };
        }
        await Task.WhenAll(Run(web), Run(web));
        Assert.Equal(2 * LinkPreviewJob.BatchSize, web.Asked.Where(url => !url.EndsWith(".png", StringComparison.Ordinal)).Distinct().Count());
        Assert.Equal(2 * LinkPreviewJob.BatchSize, await db.PostLinks.CountAsync(l => l.Title == "Seals & tides"));
        Assert.Equal(2 * LinkPreviewJob.BatchSize, web.Asked.Count(url => !url.EndsWith(".png", StringComparison.Ordinal)));
    }

    private Task<PostDto> Post(Actor author, string body) => social.CreatePost(author, new(author.Require(), body), null);

    private async Task<PostDto> Detail(Actor viewer, Guid id)
    {
        db.ChangeTracker.Clear();
        return (await social.PostDetail(viewer, id)).Post;
    }

    // One run of the job, with the app's own services and this web.
    private async Task Run(FakeWeb web)
    {
        await using var services = web.Services(connection, accounts);
        await services.Run<LinkPreviewJob>();
        db.ChangeTracker.Clear();
    }
}
