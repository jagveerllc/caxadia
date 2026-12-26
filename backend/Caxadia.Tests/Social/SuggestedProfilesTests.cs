using Caxadia.Application;
using Caxadia.Application.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

// Whom GET /api/profiles without a query suggests.
public sealed class SuggestedProfilesTests : SocialTest
{
    private async Task<string[]> Suggested(Actor actor, string? kind = null) =>
        (await social.Send(new SearchProfilesQuery(actor, " ", kind))).Select(p => p.Handle!).ToArray();

    [PostgresFact]
    public async Task ProfilesKnownToThoseYouFollowComeFirstThenTheActiveThenTheNew()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol");
        var dave = await Person("dave"); var erin = await Person("erin"); var frank = await Person("frank"); var quiet = await Person("quiet");
        await Follow(alice, bob.Require()); await Follow(alice, carol.Require());
        await Follow(bob, dave.Require()); await Follow(carol, dave.Require());
        await Follow(bob, erin.Require()); await Follow(bob, alice.Require());
        await Post(frank, "Someone nobody follows");

        var suggested = await social.Send(new SearchProfilesQuery(alice, null));
        // Not Alice, nor Bob and Carol, whom she follows.
        Assert.Equal(["dave", "erin", "frank", "quiet"], suggested.Select(p => p.Handle));
        Assert.Equal([2, 1, null, null], suggested.Select(p => p.KnownFollowers));
        Assert.All(await social.Profiles(alice, "dave"), p => Assert.Null(p.KnownFollowers));

        await social.Mute(alice, erin.Require());
        await social.Relate(quiet, alice.Require(), "block", true);
        await Suspend(frank.Require());
        Assert.Equal(["dave"], await Suggested(alice));
        // A follower Alice can't see doesn't count.
        await Suspend(carol.Require());
        Assert.Equal(1, Assert.Single(await social.Send(new SearchProfilesQuery(alice, null))).KnownFollowers);
    }

    [PostgresFact]
    public async Task ReadersWithoutAProfileGetTheActiveOnesAndAKindLeavesOutTheOthers()
    {
        var alice = await Person("alice"); var bob = await Person("bob");
        var team = await Research(alice, bob, await Person("vera"));
        await Post(bob, "First");
        await Post(alice, "Second");
        Assert.Equal(["alice", "bob"], (await Suggested(Actor.Anonymous)).Take(2));
        var agent = await db.Profiles.Where(p => p.Id == team.Agent.ProfileId).Select(p => p.Handle!).SingleAsync();
        Assert.Equal([agent], await Suggested(Actor.Anonymous, "agent"));
        Assert.DoesNotContain(agent, await Suggested(alice, "person"));
    }
}
