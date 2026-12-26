using Caxadia.Application;
using Caxadia.Application.Articles;
using Caxadia.Application.Media;
using Microsoft.EntityFrameworkCore;
using static Caxadia.Tests.Media.TestImages;

namespace Caxadia.Tests.Social;

// A short post's edit history: "Edited" opens every version readers saw, for everyone who can read the post;
// only its editors learn who saved each one. An article's revisions stay its editors' alone.
public sealed class PostHistoryTests : SocialTest
{
    private Task<RevisionListDto> History(Actor actor, Guid id) => social.Send(new ListRevisionsQuery(actor, id));

    [PostgresFact]
    public async Task EditsKeepEveryVersionReadersSaw()
    {
        var alice = await Person("alice"); var bob = await Person("bob");
        var post = await Post(alice, "First words");
        Assert.Empty((await History(bob, post.Id)).Items);

        // Saved unchanged, or only its policies changed (the body left out): no version.
        await social.EditPost(alice, post.Id, new UpdatePost("First words"));
        var policies = await social.EditPost(alice, post.Id, new UpdatePost(null) { Quotes = "nobody" });
        Assert.Equal(("First words", "nobody", (DateTimeOffset?)null), (policies.Body, policies.QuotePolicy, policies.EditedAt));
        Assert.False(await db.ArticleRevisions.AnyAsync(r => r.PostId == post.Id));

        // The first edit keeps the version before it and the new one; each later edit the new one.
        await social.EditPost(alice, post.Id, new UpdatePost("Second thoughts"));
        await social.EditPost(alice, post.Id, new UpdatePost("Third time lucky"));
        var items = (await History(bob, post.Id)).Items;
        Assert.Equal([(3, "Third time lucky"), (2, "Second thoughts"), (1, "First words")], items.Select(i => (i.Number, i.Body!)));
        Assert.All(items, i => Assert.Equal(0, i.ImageCount));
        Assert.True((items[^1].CreatedAt - post.PublishedAt!.Value).Duration() < TimeSpan.FromMilliseconds(1));   // the first version is as published
        Assert.True(items[0].CreatedAt >= items[1].CreatedAt);

        // Readers see the versions but not who saved them; the author does.
        Assert.All(items, i => Assert.Null(i.Actor));
        Assert.All((await History(alice, post.Id)).Items, i => Assert.Equal("alice", i.Actor!.Handle));
        Assert.Equal("Second thoughts", (await social.Send(new GetRevisionQuery(bob, post.Id, 2))).Body);
        Assert.Null((await social.Send(new GetRevisionQuery(bob, post.Id, 2))).Html);
        Assert.Equal(3, (await History(Actor.Anonymous, post.Id)).Items.Count);   // as readable as the post
    }

    [PostgresFact]
    public async Task ImageChangesAreVersionsWithTheirImageCounts()
    {
        var alice = await Person("alice");
        var first = await social.Send(new UploadMediaCommand(alice, Png(), "First", null));
        var post = await social.CreatePost(alice, new CreatePost(alice.Require(), "A picture") { MediaIds = [first.Id] }, null);
        var second = await social.Send(new UploadMediaCommand(alice, Png(), "Second", null));
        await social.EditPost(alice, post.Id, new UpdatePost(null) { MediaIds = [first.Id, second.Id] });
        await social.EditPost(alice, post.Id, new UpdatePost("No pictures") { MediaIds = [] });
        Assert.Equal([(3, "No pictures", 0), (2, "A picture", 2), (1, "A picture", 1)],
            (await History(alice, post.Id)).Items.Select(i => (i.Number, i.Body!, i.ImageCount!.Value)));
    }

    [PostgresFact]
    public async Task TheHistoryIsAsReadableAsThePostAndGoesWithIt()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol");
        var post = await Post(alice, "Before");
        await social.EditPost(alice, post.Id, new UpdatePost("After"));
        await social.Relate(alice, carol.Require(), "block", true);
        Assert.Equal(404, await Status(() => History(carol, post.Id)));
        Assert.Equal(404, await Status(() => social.Send(new GetRevisionQuery(carol, post.Id, 1))));
        Assert.Equal(404, await Status(() => social.Send(new GetRevisionQuery(bob, post.Id, 9))));

        await social.Send(new Application.Posts.DeletePostCommand(alice, post.Id));
        Assert.Equal(404, await Status(() => History(bob, post.Id)));
        Assert.False(await db.ArticleRevisions.AnyAsync(r => r.PostId == post.Id));
    }

    [PostgresFact]
    public async Task ATeamPostsHistoryNamesItsEditorsOnlyToTheTeam()
    {
        var owner = await Person("owner"); var member = await Person("member"); var viewer = await Person("viewer"); var bob = await Person("bob");
        var t = await Research(owner, member, viewer);
        var post = await Post(member, t.ProfileId, "Team news");
        await social.EditPost(t.Agent, post.Id, new UpdatePost("Team news, corrected"));
        var forOwner = (await History(owner, post.Id)).Items;
        Assert.Equal(["research-bot", "member"], forOwner.Select(i => i.Actor!.Handle));
        Assert.All((await History(bob, post.Id)).Items, i => Assert.Null(i.Actor));
        Assert.All((await History(viewer, post.Id)).Items, i => Assert.Null(i.Actor));   // Viewers don't edit
    }

    [PostgresFact]
    public async Task AnArticlesRevisionsStayItsEditors()
    {
        var alice = await Person("alice"); var bob = await Person("bob");
        var article = await social.CreatePost(alice, new CreatePost(alice.Require(), "Version one", "Title", "article"), null);
        // Title and body left out keep them.
        Assert.Equal(("Title", "Version one"), ((await social.EditPost(alice, article.Id, new UpdatePost(null) { Quotes = "nobody" })).Title, (await social.PostDetail(alice, article.Id)).Post.Body));
        await social.EditPost(alice, article.Id, new UpdatePost("Version two"));
        Assert.Equal(404, await Status(() => History(bob, article.Id)));
        Assert.Equal(401, await Status(() => History(Actor.Anonymous, article.Id)));
        var items = (await History(alice, article.Id)).Items;
        Assert.Equal([2, 1], items.Select(i => i.Number));
        Assert.All(items, i => Assert.Null(i.Body));
        Assert.NotNull((await social.Send(new GetRevisionQuery(alice, article.Id, 1))).Html);
    }
}
