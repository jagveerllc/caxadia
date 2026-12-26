using Caxadia.Application;
using Caxadia.Application.Posts;
using Caxadia.Application.Profiles;
using Caxadia.Domain;

namespace Caxadia.Tests.Moderation;

// A scoped credential never reads past its scopes through the hidden-post exception, and muting
// a suspended profile answers like muting an unknown one.
public sealed class ScopedCredentialAccessTests : Social.SocialTest
{
    [PostgresFact]
    public async Task AReadOnlyTokenDoesNotReadItsHumansHiddenPost()
    {
        var alice = await Person("alice");
        var post = await social.CreatePost(alice, new(alice.Require(), "Soon hidden"), null);
        await Hide(post.Id);

        // Alice herself still reads it.
        Assert.Equal(post.Id, (await social.PostDetail(alice, post.Id)).Post.Id);
        // Her read-only API key does not.
        var (_, token) = await IssueKey(alice, await PersonalWorkspace(alice));
        Assert.Equal(404, (await Assert.ThrowsAsync<RuleException>(() => social.PostDetail(token, post.Id))).Status);
        // A token whose scope covers the post may, like any editor.
        var (_, writer) = await IssueKey(alice, await PersonalWorkspace(alice), "post");
        Assert.Equal(post.Id, (await social.PostDetail(writer, post.Id)).Post.Id);
    }

    [PostgresFact]
    public async Task MutingASuspendedProfileAnswersLikeAnUnknownOne()
    {
        var alice = await Person("alice");
        var bob = await Person("bob");
        await Suspend(alice.Require());

        var suspended = await Assert.ThrowsAsync<RuleException>(() => social.Send(new SetMuteCommand(bob, "alice", true)));
        var unknown = await Assert.ThrowsAsync<RuleException>(() => social.Send(new SetMuteCommand(bob, "nobody-here", true)));
        Assert.Equal((404, unknown.Message), (suspended.Status, suspended.Message));
        Assert.Equal(404, unknown.Status);
    }
}
