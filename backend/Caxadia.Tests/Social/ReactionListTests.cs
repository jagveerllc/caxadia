using Caxadia.Application;
using Caxadia.Application.Posts;
using Caxadia.Application.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

// Who liked and reposted a post (GET /api/posts/{id}/likes|reposts) and the posts that quote it (GET /api/feed?quoteOf=).
public sealed class ReactionListTests : SocialTest
{
    private Task<ProfilePageDto> List(Actor actor, Guid post, string kind, string? before = null, int limit = 30) =>
        social.Send(new ListReactionsQuery(actor, post, kind, before, limit));

    private static string[] Handles(ProfilePageDto page) => page.Items.Select(p => p.Handle!).ToArray();

    // A reaction a minute after the one before, so "newest first" doesn't depend on how fast the test runs.
    private async Task React(Actor actor, Guid post, string kind, int minute)
    {
        await social.Send(new SetReactionCommand(actor, post, kind, true));
        await db.Reactions.Where(r => r.ProfileId == actor.Require() && r.PostId == post && r.Kind == kind)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.CreatedAt, Base.AddMinutes(minute)));
        db.ChangeTracker.Clear();
    }

    [PostgresFact]
    public async Task LikesAndRepostsAreNewestFirstPagedAndShowOnlyVisibleProfiles()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol"); var dave = await Person("dave");
        var post = await Post(alice, "Hello");
        await React(bob, post.Id, "like", 1);
        await React(carol, post.Id, "like", 2);
        await React(dave, post.Id, "like", 3);
        await React(bob, post.Id, "repost", 4);
        await React(carol, post.Id, "bookmark", 5);
        await Follow(alice, carol.Require());

        var first = await List(alice, post.Id, "like", limit: 2);
        Assert.Equal(["dave", "carol"], Handles(first));
        Assert.True(first.Items[1].Following);                                          // Viewed for the reader, as in every list
        var second = await List(alice, post.Id, "like", first.NextCursor, 2);
        Assert.Equal(["bob"], Handles(second));
        Assert.Null(second.NextCursor);
        Assert.Equal(["bob"], Handles(await List(Actor.Anonymous, post.Id, "repost")));
        Assert.Equal(400, await Status(() => List(alice, post.Id, "bookmark")));        // Private, even from the author

        await social.Relate(alice, dave.Require(), "block", true);
        await Suspend(carol.Require());
        Assert.Equal(["bob"], Handles(await List(alice, post.Id, "like")));
        Assert.Equal(404, await Status(() => List(dave, post.Id, "like")));             // The post is gone for a blocked profile
    }

    [PostgresFact]
    public async Task ThePostsThatQuoteAPostAreListedForWhoeverCanReadThem()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol");
        var team = await Research(alice, bob, carol);
        var dave = await Person("dave");
        var post = await Post(alice, "Quote me");
        var open = await Post(bob, "An open quote", post.Id);
        var inside = await Post(alice, team.ProfileId, "A team quote", "team", post.Id);
        await Post(bob, "Something else");

        Task<FeedDto> Quotes(Actor actor, Guid id) => social.Send(new GetFeedQuery(actor, null, null, null, null) { QuoteOf = id });
        Assert.Equal([inside.Id, open.Id], (await Quotes(bob, post.Id)).Items.Select(p => p.Id));
        Assert.Equal([open.Id], (await Quotes(dave, post.Id)).Items.Select(p => p.Id));
        Assert.Equal(404, await Status(() => Quotes(dave, inside.Id)));                 // A post this reader can't see
        await Follow(alice, bob.Require());
        Assert.Equal([open.Id], (await social.Send(new GetFeedQuery(alice, "following", null, bob.Require(), null) { QuoteOf = post.Id })).Items.Select(p => p.Id));
    }
}
