using Caxadia.Application;

namespace Caxadia.Tests.Moderation;

// A post that a moderator hid is gone for everyone but its author and whoever may edit it.
public sealed class HiddenPostTests : Social.SocialTest
{
    [PostgresFact]
    public async Task AHiddenPostIsItsEditorsOnlyAndTakesNoReplyQuoteOrReaction()
    {
        var (owner, member, viewer, outsider) = (await Person("owner"), await Person("member"), await Person("viewer"), await Person("outsider"));
        var t = await Research(owner, member, viewer);
        var teamPost = await Post(member, t.ProfileId, "Team post");
        await Hide(teamPost.Id);

        // Publishing members (and the agent that may edit it) see it and that it is hidden; the Viewer and outsiders don't.
        foreach (var editor in new[] { owner, member, t.Agent }) Assert.True((await social.PostDetail(editor, teamPost.Id)).Post.Hidden);
        foreach (var reader in new[] { viewer, outsider, Actor.Anonymous })
            Assert.Equal(404, await Status(() => social.PostDetail(reader, teamPost.Id)));
        Assert.DoesNotContain(teamPost.Id, (await social.Feed(member, null, null, null, null, 50)).Items.Select(p => p.Id));

        // It is no longer published content: no replies, quotes or reactions, even from its editors; editing stays.
        Assert.Equal(400, await Status(() => Post(member, t.ProfileId, "A reply", "team", replyToId: teamPost.Id)));
        Assert.Equal(400, await Status(() => Post(member, t.ProfileId, "A quote", "team", quoteOfId: teamPost.Id)));
        Assert.Equal(404, await Status(() => social.React(member, teamPost.Id, "like", true)));
        Assert.Equal("Team post, edited", (await social.EditPost(member, teamPost.Id, new UpdatePost("Team post, edited"))).Body);
        Assert.Equal(404, await Status(() => social.EditPost(viewer, teamPost.Id, new UpdatePost("Viewer edit"))));

        await Show(teamPost.Id);
        Assert.False((await social.PostDetail(outsider, teamPost.Id)).Post.Hidden);
    }

    [PostgresFact]
    public async Task TheAuthorCannotMakeAHiddenPostPublicAgain()
    {
        var (alice, bob) = (await Person("alice"), await Person("bob"));
        var article = await social.CreatePost(alice, new CreatePost(alice.Require(), "Article body", "Article", "article"), null);
        await Hide(article.Id);

        await social.EditPost(alice, article.Id, new UpdatePost("New body", Status: "draft"));
        await social.EditPost(alice, article.Id, new UpdatePost("Newer body", Status: "published"));

        Assert.True((await social.PostDetail(alice, article.Id)).Post.Hidden);
        Assert.Equal(404, await Status(() => social.PostDetail(bob, article.Id)));
    }
}
