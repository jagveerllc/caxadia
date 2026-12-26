using Caxadia.Application;
using Caxadia.Application.Posts;
using Caxadia.Application.Articles;
using Caxadia.Application.Tags;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

// #hashtags, tag feeds and trending tags: tags are found like mentions, kept for published posts only, and
// every list goes through ContentAccess; trending counts only what anyone signed in may read.
public sealed class TagTests : SocialTest
{
    private async Task<string[]> StoredTags(Guid postId) =>
        await db.PostTags.Where(t => t.PostId == postId).Select(t => t.Tag).OrderBy(t => t).ToArrayAsync();

    private Task<FeedDto> Tagged(Actor actor, string tag, string? feed = null) =>
        social.Send(new GetFeedQuery(actor, feed, null, null, null) { Tag = tag });

    [Fact]
    public void TagsAreParsedLikeTheClient()
    {
        Assert.Equal(["rust", "café", "paren", "ok_1", "日本語"],
            PostTags.InText("Hi #Rust and #rust, #Café (#paren) ##no a#b #123 #ok_1 &#39; #日本語 https://example.com/#frag https://x.io/?q=#a"));
        // A tag can't run past 50 characters, so a longer one is no tag at all.
        Assert.Empty(PostTags.InText("#" + new string('a', 51)));
        Assert.Equal([new string('a', 50)], PostTags.InText("#" + new string('a', 50) + "."));
        Assert.Equal(PostTags.MaxTags, PostTags.InText(string.Join(' ', Enumerable.Range(0, 30).Select(i => $"#tag{i}"))).Count);

        Assert.Equal("rust", PostTags.Normalize("#Rust"));
        Assert.Equal("rust", PostTags.Normalize("rust"));
        Assert.Equal("fish", PostTags.Normalize("ﬁsh"));   // NFKC: the ligature is two letters
        Assert.Null(PostTags.Normalize("2026"));
        Assert.Null(PostTags.Normalize("#"));
        Assert.Null(PostTags.Normalize("two words"));
        Assert.Null(PostTags.Normalize("a-b"));
    }

    [Fact]
    public void ArticlesTagTheirTextButNotCodeOrLinks()
    {
        const string markdown = "# Heading #title\n\nText #One and `#code` [#linked](https://example.com) **#bold**\n\n```\n#block\n```\n";
        Assert.Equal(["title", "one", "bold"], ArticleRenderer.Tags(markdown));
        var html = ArticleRenderer.Html("See #Rust, `#code` and [#linked](https://example.com) with @bob.", ["bob"]);
        Assert.Contains("<a class=\"hashtag\" href=\"/tags/rust\">#Rust</a>", html);
        Assert.Contains("<a class=\"mention\" href=\"/u/bob\">@bob</a>", html);
        Assert.DoesNotContain("/tags/code", html);
        Assert.DoesNotContain("/tags/linked", html);
        // A tag outside ASCII is a percent-encoded path.
        Assert.Contains("href=\"/tags/caf%C3%A9\"", ArticleRenderer.Html("#Café"));
    }

    [PostgresFact]
    public async Task TagFeedsListReadablePostsWithTheTag()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol");
        var t = await Research(alice, bob, await Person("viewer"));
        var open = await Post(alice, "Shipping #Rust today");
        var internalPost = await Post(bob, t.ProfileId, "Internal #rust notes", "team");
        var other = await Post(carol, "Nothing tagged #rustacean");
        Assert.Equal(["rust"], await StoredTags(open.Id));
        Assert.Equal(["rust"], await StoredTags(internalPost.Id));

        // Members read the team's tagged post; everyone else only the instance one. With or without the #.
        Assert.Equal([internalPost.Id, open.Id], (await Tagged(bob, "#RUST")).Items.Select(p => p.Id));
        Assert.Equal([open.Id], (await Tagged(carol, "rust")).Items.Select(p => p.Id));
        Assert.Equal([other.Id], (await Tagged(carol, "rustacean")).Items.Select(p => p.Id));
        // A block hides the author's tagged posts too.
        await social.Relate(carol, alice.Require(), "block", true);
        Assert.Empty((await Tagged(carol, "rust")).Items);

        // An edit recomputes the tags; a hidden post leaves the tag's feed.
        await social.EditPost(alice, open.Id, new UpdatePost("Shipping #Go today"));
        Assert.Equal(["go"], await StoredTags(open.Id));
        Assert.Equal([internalPost.Id], (await Tagged(bob, "rust")).Items.Select(p => p.Id));
        await Hide(internalPost.Id);
        Assert.Empty((await Tagged(bob, "rust")).Items);

        // An article's tags count once it is published, and go when it is unpublished.
        var article = await social.CreatePost(bob, new CreatePost(bob.Require(), "On #Go and `#code`", "Draft", "article", Status: "draft"), null);
        Assert.Empty(await StoredTags(article.Id));
        await social.EditPost(bob, article.Id, new UpdatePost("On #Go and `#code`", "Draft", "published"));
        Assert.Equal(["go"], await StoredTags(article.Id));
        Assert.Equal([article.Id, open.Id], (await Tagged(bob, "go")).Items.Select(p => p.Id));
        await social.EditPost(bob, article.Id, new UpdatePost("On #Go", "Draft", "draft"));
        Assert.Empty(await StoredTags(article.Id));

        // A filtered Following list: followed authors' posts with the tag, original posts only.
        await Follow(carol, bob.Require());
        var mine = await Post(carol, "#go too");
        Assert.Equal([mine.Id], (await Tagged(carol, "go", "following")).Items.Select(p => p.Id));
        await Follow(bob, alice.Require());
        Assert.Equal([open.Id], (await Tagged(bob, "go", "following")).Items.Select(p => p.Id));

        // Not a tag: 400, before anything is read.
        Assert.Equal(400, await Status(() => Tagged(carol, "2026")));
        Assert.Equal(400, await Status(() => Tagged(carol, "#" + new string('a', 51))));
    }

    [PostgresFact]
    public async Task TrendingCountsInstancePostsOfActiveAuthorsOncePerWorkspace()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol");
        var dave = await Person("dave"); var erin = await Person("erin"); var frank = await Person("frank");
        var t = await Research(alice, bob, carol);

        await Post(alice, "#alpha"); await Post(bob, "#Alpha and #beta"); await Post(bob, "#alpha again");
        // A team-only post's tags never count: beta has one workspace that may be read by anyone.
        await Post(alice, t.ProfileId, "#beta inside", "team"); await Post(bob, t.ProfileId, "#beta again inside", "team");
        // The team and its agent are one workspace; dave makes it two.
        await Post(alice, t.ProfileId, "#gamma from the team"); await Post(t.Agent, t.AgentProfile.Id, "#gamma from the agent");
        await Post(dave, "#gamma");
        // delta's second author is suspended, a hidden post doesn't count, nor does one older than a day.
        await Post(erin, "#delta"); await Post(frank, "#delta");
        await Suspend(frank.Require());
        await Post(erin, "#epsilon");
        var hidden = await Post(dave, "#epsilon hidden");
        await Hide(hidden.Id);
        await Post(erin, "#zeta"); var old = await Post(dave, "#zeta old");
        await db.Posts.Where(p => p.Id == old.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.PublishedAt, DateTimeOffset.UtcNow.AddHours(-25)));
        db.ChangeTracker.Clear();

        var handler = social.Create<TrendingTagsQueryHandler>();
        var trending = await handler.Compute(DateTimeOffset.UtcNow, default);
        Assert.Equal([("alpha", 2, 3), ("gamma", 2, 3)], trending.Select(x => (x.Tag, x.Authors, x.Posts)));

        // A viewer's muted tag, and a muted word of the same name, are left out of their list only.
        await social.Send(new AddMutedWordCommand(carol, new("#ALPHA")));
        await social.Send(new AddMutedWordCommand(dave, new("Gamma")));
        Assert.Equal(["gamma"], (await social.Send(new TrendingTagsQuery(carol))).Select(x => x.Tag));
        Assert.Equal(["alpha"], (await social.Send(new TrendingTagsQuery(dave))).Select(x => x.Tag));
        Assert.Equal(["alpha", "gamma"], (await social.Send(new TrendingTagsQuery(t.Agent))).Select(x => x.Tag));
        Assert.Equal(["alpha", "gamma"], (await social.Send(new TrendingTagsQuery(Actor.Anonymous))).Select(x => x.Tag));
    }
}
