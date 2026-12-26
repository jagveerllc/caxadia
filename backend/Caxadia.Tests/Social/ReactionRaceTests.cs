using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

// PUT and DELETE of a like, repost or bookmark are idempotent, also when two requests race (a double click): both
// succeed, one row exists and the author hears about it once.
public sealed class ReactionRaceTests : SocialTest
{
    [PostgresFact]
    public async Task TwoRequestsSettingTheSameReactionAtOnceBothSucceedAndNotifyOnce()
    {
        var alice = await Person("alice"); var bob = await Person("bob");
        var post = await Post(alice, "Double clicks happen");

        foreach (var kind in new[] { "like", "repost", "bookmark" })
        {
            // Each request has its own DbContext and scope, as two HTTP requests would.
            await using var first = NewDb(); await using var second = NewDb();
            using var one = new SocialHandlers(first, accounts); using var two = new SocialHandlers(second, accounts);
            await Task.WhenAll(one.React(bob, post.Id, kind, true), two.React(bob, post.Id, kind, true));
            Assert.Equal(1, await db.Reactions.CountAsync(r => r.PostId == post.Id && r.Kind == kind));
        }
        Assert.Equal(1, await db.Notifications.CountAsync(n => n.RecipientId == alice.Require() && n.Kind == "like"));
        Assert.Equal(1, await db.Notifications.CountAsync(n => n.RecipientId == alice.Require() && n.Kind == "repost"));
        Assert.Equal(2, await db.Notifications.CountAsync(n => n.RecipientId == alice.Require()));   // bookmarks notify no one
    }

    [PostgresFact]
    public async Task SettingOrClearingTwiceChangesNothingTheSecondTime()
    {
        var alice = await Person("alice"); var bob = await Person("bob");
        var post = await Post(alice, "Twice");
        await social.React(bob, post.Id, "like", true);
        await social.React(bob, post.Id, "like", true);
        Assert.Equal(1, await db.Reactions.CountAsync(r => r.PostId == post.Id));
        Assert.Equal(1, await db.Notifications.CountAsync(n => n.RecipientId == alice.Require()));
        Assert.Equal(1, (await social.PostDetail(bob, post.Id)).Post.LikeCount);

        await social.React(bob, post.Id, "like", false);
        await social.React(bob, post.Id, "like", false);
        Assert.False(await db.Reactions.AnyAsync(r => r.PostId == post.Id));
        Assert.False((await social.PostDetail(bob, post.Id)).Post.Liked);
    }
}
