using Caxadia.Application;
using Caxadia.Application.Posts;
using Caxadia.Application.Profiles;

namespace Caxadia.Tests.Social;

// Explore's Posts / Posts & replies switch uses the feed's replies filter (as a profile's tabs do).
public sealed class ExploreFilterTests : SocialTest
{
    private async Task<Guid[]> Ids(Actor actor, string? replies, string? feed = null) =>
        (await social.Send(new GetFeedQuery(actor, feed, null, null, null) { Replies = replies })).Items.Select(p => p.Id).ToArray();

    [PostgresFact]
    public async Task RepliesFilterKeepsTopLevelPostsOrReplies()
    {
        var alice = await Person("alice"); var bob = await Person("bob");
        var top = await Post(alice, "A question"); await PublishedAt(top.Id, 1);
        var reply = await Post(bob, bob.Require(), "An answer", replyToId: top.Id); await PublishedAt(reply.Id, 2);
        var quote = await Post(bob, "Look at this", quoteOfId: top.Id); await PublishedAt(quote.Id, 3);

        Assert.Equal([quote.Id, reply.Id, top.Id], await Ids(alice, null));
        Assert.Equal([quote.Id, reply.Id, top.Id], await Ids(alice, "include"));
        Assert.Equal([quote.Id, top.Id], await Ids(alice, "exclude"));
        Assert.Equal([reply.Id], await Ids(alice, "only"));
        // The plain Following feed keeps its reposts and applies it too.
        await Follow(alice, bob.Require());
        Assert.Equal([quote.Id, top.Id], await Ids(alice, "exclude", "following"));
        Assert.Equal(400, await Status(() => Ids(alice, "all")));
    }

    [PostgresFact]
    public async Task APersonAndATimeNarrowTheSearch()
    {
        var alice = await Person("alice"); var bob = await Person("bob");
        var early = await Post(bob, "An early walrus"); await PublishedAt(early.Id, 1);
        var late = await Post(bob, "A late walrus"); await PublishedAt(late.Id, 3);
        var hers = await Post(alice, "Her walrus"); await PublishedAt(hers.Id, 4);
        async Task<Guid[]> Found(Actor actor, string? from, int? minute, string? feed = null) =>
            (await social.Send(new GetFeedQuery(actor, feed, "walrus", null, null) { From = from, Since = minute is { } m ? Base.AddMinutes(m) : null })).Items.Select(p => p.Id).ToArray();

        Assert.Equal([late.Id, early.Id], await Found(alice, "@Bob", null));
        Assert.Equal([late.Id], await Found(alice, "bob", 3));
        Assert.Equal([hers.Id, late.Id], await Found(Actor.Anonymous, null, 2));
        // A handle the person had before leads to them, one that nobody has is not found.
        await Rename(bob.Require(), "bobby");
        Assert.Equal([late.Id, early.Id], await Found(alice, "bob", null));
        Assert.Equal(404, await Status(() => Found(alice, "nobody", null)));
        await social.Relate(bob, alice.Require(), "block", true);
        Assert.Equal(404, await Status(() => Found(alice, "bobby", null)));
        // Home keeps to a time too.
        Assert.Equal([hers.Id], (await social.Send(new GetFeedQuery(alice, "following", null, null, null) { Since = Base.AddMinutes(2) })).Items.Select(p => p.Id));
    }
}
