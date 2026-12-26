using Caxadia.Application;
using Caxadia.Application.Articles;
using Caxadia.Application.Media;
using static Caxadia.Tests.Media.TestImages;

namespace Caxadia.Tests.Social;

// The edited marker: a post whose title, body or images change after its first publication says when,
// to everyone who reads it; saving a draft, or saving without a change, doesn't.
public sealed class EditedTests : SocialTest
{
    [PostgresFact]
    public async Task AShortPostChangedAfterPublicationSaysSoToEveryReader()
    {
        var alice = await Person("alice"); var bob = await Person("bob");
        var post = await Post(alice, "First words");
        Assert.Null(post.EditedAt);

        // Saved unchanged: not an edit.
        Assert.Null((await social.EditPost(alice, post.Id, new UpdatePost("First words"))).EditedAt);

        var edited = await social.EditPost(alice, post.Id, new UpdatePost("Second thoughts"));
        Assert.NotNull(edited.EditedAt);
        Assert.True(edited.EditedAt >= edited.PublishedAt);
        Assert.Equal(edited.EditedAt, (await social.PostDetail(bob, post.Id)).Post.EditedAt);
        Assert.Equal(edited.EditedAt, (await social.PostDetail(Actor.Anonymous, post.Id)).Post.EditedAt);
        Assert.Equal(edited.EditedAt, (await social.Feed(bob, null, null, alice.Require(), null)).Items.Single().EditedAt);
    }

    [PostgresFact]
    public async Task ChangingReorderingOrRemovingImagesIsAnEdit()
    {
        var alice = await Person("alice");
        var first = await social.Send(new UploadMediaCommand(alice, Png(), "First", null));
        var second = await social.Send(new UploadMediaCommand(alice, Png(), "Second", null));
        var post = await social.CreatePost(alice, new CreatePost(alice.Require(), "Two pictures") { MediaIds = [first.Id, second.Id] }, null);

        // The same images in the same order, given again: no change.
        Assert.Null((await social.EditPost(alice, post.Id, new UpdatePost("Two pictures") { MediaIds = [first.Id, second.Id] })).EditedAt);
        // Images kept (MediaIds omitted): no change.
        Assert.Null((await social.EditPost(alice, post.Id, new UpdatePost("Two pictures"))).EditedAt);
        // A new order is what readers see changing.
        Assert.NotNull((await social.EditPost(alice, post.Id, new UpdatePost("Two pictures") { MediaIds = [second.Id, first.Id] })).EditedAt);

        var other = await social.CreatePost(alice, new CreatePost(alice.Require(), "One picture") { MediaIds = [(await social.Send(new UploadMediaCommand(alice, Png(), "Only", null))).Id] }, null);
        Assert.NotNull((await social.EditPost(alice, other.Id, new UpdatePost("One picture") { MediaIds = [] })).EditedAt);
    }

    [PostgresFact]
    public async Task AnArticleIsEditedOnlyOnceItHasBeenPublished()
    {
        var alice = await Person("alice");
        var draft = await social.CreatePost(alice, new CreatePost(alice.Require(), "Draft body", "A title", "article", Status: "draft"), null);
        var saved = await social.EditPost(alice, draft.Id, new UpdatePost("Better draft body", "A title", "draft"));
        Assert.Null(saved.EditedAt);
        var published = await social.EditPost(alice, draft.Id, new UpdatePost("Final body", "A title", "published"));
        Assert.Null(published.EditedAt);   // its first publication, not an edit

        // Unpublished and published again unchanged: not an edit; rewritten while unpublished: an edit.
        await social.EditPost(alice, draft.Id, new UpdatePost("Final body", "A title", "draft"));
        Assert.Null((await social.EditPost(alice, draft.Id, new UpdatePost("Final body", "A title", "published"))).EditedAt);
        await social.EditPost(alice, draft.Id, new UpdatePost("Final body", "A title", "draft"));
        var rewritten = await social.EditPost(alice, draft.Id, new UpdatePost("Rewritten body", "A title"));
        Assert.NotNull(rewritten.EditedAt);
    }

    [PostgresFact]
    public async Task RestoringARevisionOfAPublishedArticleIsAnEdit()
    {
        var alice = await Person("alice");
        var article = await social.CreatePost(alice, new CreatePost(alice.Require(), "Version one", "Title", "article"), null);
        await social.EditPost(alice, article.Id, new UpdatePost("Version two", "Title"));
        var editedOnce = (await social.PostDetail(alice, article.Id)).Post.EditedAt;
        Assert.NotNull(editedOnce);
        var restored = await social.Send(new RestoreRevisionCommand(alice, article.Id, 1));
        Assert.Equal("Version one", restored.Body);
        Assert.True(restored.EditedAt >= editedOnce);

        // Restoring a draft's revision before it was ever published is not.
        var draft = await social.CreatePost(alice, new CreatePost(alice.Require(), "Draft one", "Draft", "article", Status: "draft"), null);
        await social.EditPost(alice, draft.Id, new UpdatePost("Draft two", "Draft", "draft"));
        Assert.Null((await social.Send(new RestoreRevisionCommand(alice, draft.Id, 1))).EditedAt);
    }
}
