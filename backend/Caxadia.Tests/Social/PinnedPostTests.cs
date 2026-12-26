using Caxadia.Application;
using Caxadia.Application.Posts;
using Caxadia.Application.Profiles;

namespace Caxadia.Tests.Social;

// A profile's pinned post (PinPostCommand): one at a time, set by whoever may publish as the profile,
// published and readable only, and shown on the profile only to viewers who can read it.
public sealed class PinnedPostTests : SocialTest
{
    private Task<PostDto> Pin(Actor actor, Guid id, bool pinned = true) => social.Send(new PinPostCommand(actor, id, pinned));

    [PostgresFact]
    public async Task AProfilePinsOnePostAtATime()
    {
        var alice = await Person("alice"); var bob = await Person("bob");
        var first = await Post(alice, "First thoughts");
        var second = await Post(alice, "Second thoughts");

        Assert.True((await Pin(alice, first.Id)).Pinned);
        var seen = await Details(bob, "alice");
        Assert.Equal(first.Id, seen.PinnedPost?.Id);
        Assert.True(seen.PinnedPost!.Pinned);
        Assert.True((await social.PostDetail(bob, first.Id)).Post.Pinned);

        // Pinning another replaces it; unpinning a post that isn't pinned changes nothing.
        await Pin(alice, second.Id);
        Assert.False((await social.PostDetail(bob, first.Id)).Post.Pinned);
        Assert.False((await Pin(alice, first.Id, false)).Pinned);
        Assert.Equal(second.Id, (await Details(bob, "alice")).PinnedPost?.Id);
        Assert.Equal([second.Id], (await social.Feed(bob, null, null, alice.Require(), null)).Items.Where(p => p.Pinned).Select(p => p.Id));
        Assert.False((await Pin(alice, second.Id, false)).Pinned);
        Assert.Null((await Details(bob, "alice")).PinnedPost);

        // Only someone who publishes as the author pins, and only published posts.
        Assert.Equal(403, await Status(() => Pin(bob, second.Id)));
        var draft = await social.CreatePost(alice, new CreatePost(alice.Require(), "Work in progress", "A draft", "article", Status: "draft"), null);
        Assert.Equal(400, await Status(() => Pin(alice, draft.Id)));
        Assert.Equal(404, await Status(() => Pin(bob, draft.Id)));
    }

    [PostgresFact]
    public async Task APinShowsOnlyToThoseWhoCanReadIt()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var vera = await Person("vera"); var carol = await Person("carol");
        var team = await Research(alice, bob, vera);

        // A team-only post pinned by the team's agent: members see it on the team's profile, outsiders see no pin.
        var internalNote = await Post(team.Agent, team.ProfileId, "For the team only", "team");
        Assert.True((await Pin(team.Agent, internalNote.Id)).Pinned);
        Assert.Equal(internalNote.Id, (await Details(vera, team.Slug)).PinnedPost?.Id);
        Assert.Null((await Details(carol, team.Slug)).PinnedPost);
        Assert.Equal(403, await Status(() => Pin(vera, internalNote.Id, false)));

        // A pin that becomes hidden or deleted shows to nobody, and a hidden post can't be pinned again.
        var update = await Post(bob, team.ProfileId, "A public update");
        await Pin(bob, update.Id);
        Assert.Equal(update.Id, (await Details(carol, team.Slug)).PinnedPost?.Id);
        await Hide(update.Id);   // carol moderates the instance
        Assert.Null((await Details(carol, team.Slug)).PinnedPost);
        Assert.Null((await Details(alice, team.Slug)).PinnedPost);
        Assert.Equal(400, await Status(() => Pin(alice, update.Id)));

        var mine = await Post(carol, "Carol's pin");
        await Pin(carol, mine.Id);
        await social.Send(new DeletePostCommand(carol, mine.Id));
        Assert.Null((await Details(alice, "carol")).PinnedPost);
    }
}
