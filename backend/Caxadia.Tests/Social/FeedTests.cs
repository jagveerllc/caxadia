using Caxadia.Application;
using Caxadia.Domain;

namespace Caxadia.Tests.Social;

// The Following feed with reposts, publication-time ordering and the cursor.
public sealed class FeedTests : SocialTest
{
    private static IEnumerable<(Guid Id, string? RepostedBy)> Entries(FeedDto feed) => feed.Items.Select(p => (p.Id, p.RepostedBy?.Handle));

    [PostgresFact]
    public async Task FollowingFeedMergesRepostsAtTheirTimeAndShowsEachPostOnce()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol");
        var dave = await Person("dave"); var erin = await Person("erin");
        await Follow(alice, bob.Require()); await Follow(alice, carol.Require());
        var byDave = await Post(dave, "Dave, not followed"); await PublishedAt(byDave.Id, 1);
        var byBob = await Post(bob, "Bob's post"); await PublishedAt(byBob.Id, 2);
        var mine = await Post(alice, "My own post"); await PublishedAt(mine.Id, 3);
        var byErin = await Post(erin, "Erin, not followed, not reposted"); await PublishedAt(byErin.Id, 4);
        await Repost(carol, byDave.Id, 5);
        await Repost(bob, byDave.Id, 6);
        await Repost(carol, byBob.Id, 7);
        await Repost(erin, mine.Id, 8);   // erin isn't followed: her repost isn't an entry

        var feed = await social.Feed(alice, "following", null, null, null);
        Assert.Equal([(byBob.Id, "carol"), (byDave.Id, "bob"), (mine.Id, null)], Entries(feed));
        Assert.Equal(Base.AddMinutes(7), feed.Items[0].RepostedAt);
        Assert.Null(feed.Items[2].RepostedAt);
        Assert.Null(feed.NextCursor);

        // Discover lists original posts once each, at their publication time, never as repost entries.
        var discover = await social.Feed(alice, null, null, null, null);
        Assert.Equal([(byErin.Id, null), (mine.Id, null), (byBob.Id, null), (byDave.Id, null)], Entries(discover));
        // So does a filtered Following list (here by kind).
        Assert.Equal([mine.Id, byBob.Id], (await social.Feed(alice, "following", null, null, null, kind: "post")).Items.Select(p => p.Id));
    }

    [PostgresFact]
    public async Task FollowingCursorIsStableWhileNewActivityArrives()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol");
        await Follow(alice, bob.Require()); await Follow(alice, carol.Require());
        var first = await Post(bob, "First"); await PublishedAt(first.Id, 1);
        var second = await Post(bob, "Second"); await PublishedAt(second.Id, 2);
        var third = await Post(carol, "Third"); await PublishedAt(third.Id, 3);
        await Repost(carol, first.Id, 4);

        var page1 = await social.Feed(alice, "following", null, null, null, 1);
        Assert.Equal([(first.Id, "carol")], Entries(page1));
        // New activity after the first page: a newer post, and a repost that moves `second` above the cursor.
        var newer = await Post(bob, "Newer"); await PublishedAt(newer.Id, 10);
        await Repost(carol, second.Id, 11);
        var page2 = await social.Feed(alice, "following", null, null, page1.NextCursor, 1);
        Assert.Equal([(third.Id, null)], Entries(page2));
        Assert.Null(page2.NextCursor);

        // From the top, every post appears exactly once across pages, at its newest activity.
        var seen = new List<(Guid, string?)>();
        string? cursor = null;
        do
        {
            var page = await social.Feed(alice, "following", null, null, cursor, 2);
            seen.AddRange(Entries(page));
            cursor = page.NextCursor;
        } while (cursor is not null);
        Assert.Equal([(second.Id, "carol"), (newer.Id, null), (first.Id, "carol"), (third.Id, null)], seen);
        Assert.Equal(400, await Status(() => social.Feed(alice, "following", null, null, "not-a-cursor")));
    }

    [PostgresFact]
    public async Task NewestVisibleReposterNamesTheEntry()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol"); var dave = await Person("dave");
        await Follow(alice, bob.Require()); await Follow(alice, carol.Require());
        var post = await Post(dave, "Popular"); await PublishedAt(post.Id, 1);
        await Repost(bob, post.Id, 2);
        await Repost(carol, post.Id, 3);
        Assert.Equal([(post.Id, "carol")], Entries(await social.Feed(alice, "following", null, null, null)));
        // Muting carol leaves bob's older repost as the entry.
        await social.Mute(alice, carol.Require());
        var feed = await social.Feed(alice, "following", null, null, null);
        Assert.Equal([(post.Id, "bob")], Entries(feed));
        Assert.Equal(Base.AddMinutes(2), feed.Items[0].RepostedAt);
    }

    [PostgresFact]
    public async Task RepostsNeverShowUnreadablePostsOrHiddenReposters()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol");
        var frank = await Person("frank"); var gina = await Person("gina"); var mallory = await Person("mallory");
        var owner = await Person("owner"); var viewer = await Person("viewer");
        foreach (var followed in new[] { bob, carol, frank }) await Follow(alice, followed.Require());
        var t = await Research(owner, bob, viewer);

        // Team-only content reposted by a member never reaches an outsider.
        var secret = await Post(bob, t.ProfileId, "Team-only plans", "team");
        await PublishedAt(secret.Id, 0);
        await Repost(bob, secret.Id, 1);
        // A muted reposter, a post by a muted author, a deleted post, a hidden post and an author who blocks alice.
        var frankShares = await Post(gina, "Gina shares"); await Repost(frank, frankShares.Id, 2);
        await social.Mute(alice, frank.Require());
        var byMallory = await Post(mallory, "Muted author"); await Repost(bob, byMallory.Id, 3);
        await social.Mute(alice, mallory.Require());
        var deleted = await Post(gina, "Deleted later"); await Repost(carol, deleted.Id, 4);
        await social.Send(new Caxadia.Application.Posts.DeletePostCommand(gina, deleted.Id));
        var hidden = await Post(gina, "Hidden later"); await Repost(carol, hidden.Id, 5);
        await Hide(hidden.Id);
        var blocker = await Person("blocker");
        var byBlocker = await Post(blocker, "Blocks alice"); await Repost(carol, byBlocker.Id, 6);
        await social.Relate(blocker, alice.Require(), "block", true);
        Assert.Empty((await social.Feed(alice, "following", null, null, null)).Items);

        // A reposter alice can't see (a block either way) isn't an entry, even if a follow row survived.
        var visible = await Post(gina, "Visible"); await Repost(carol, visible.Id, 7);
        Assert.Equal([(visible.Id, "carol")], Entries(await social.Feed(alice, "following", null, null, null)));
        await social.Relate(carol, alice.Require(), "block", true);
        Assert.Empty((await social.Feed(alice, "following", null, null, null)).Items);

        // A team member who follows the reposter sees the team-only repost, until removed from the team.
        await Follow(viewer, bob.Require());
        var memberFeed = await social.Feed(viewer, "following", null, null, null);
        Assert.Contains((secret.Id, "bob"), Entries(memberFeed));
        await social.Leave(t.Workspace, viewer);
        Assert.DoesNotContain(secret.Id, (await social.Feed(viewer, "following", null, null, null)).Items.Select(p => p.Id));
    }

    [PostgresFact]
    public async Task FollowingFillsAPagePastManyEntriesTheReaderCannotSee()
    {
        // The newest 40 entries are reposts of a muted author's posts and a team's team-only posts: the feed reads past them
        // (in several rounds) to fill each page, and pages still never repeat a post.
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol"); var dave = await Person("dave");
        var owner = await Person("owner"); var viewer = await Person("viewer");
        await Follow(alice, bob.Require()); await Follow(alice, carol.Require());
        await social.Mute(alice, dave.Require());
        var t = await Research(owner, carol, viewer);
        var bobs = new List<Guid>();
        for (var i = 1; i <= 7; i++)
        {
            var post = await Post(bob, $"Bob {i}"); await PublishedAt(post.Id, i);
            bobs.Add(post.Id);
        }
        for (var i = 0; i < 20; i++)
        {
            var muted = await Post(dave, $"Dave {i}"); await PublishedAt(muted.Id, 10 + i); await Repost(carol, muted.Id, 100 + i);
            var secret = await Post(carol, t.ProfileId, $"Team only {i}", "team"); await PublishedAt(secret.Id, 30 + i); await Repost(carol, secret.Id, 120 + i);
        }
        await Repost(carol, bobs[1], 200);

        var seen = new List<(Guid, string?)>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await social.Feed(alice, "following", null, null, cursor, 3);
            seen.AddRange(Entries(page));
            cursor = page.NextCursor;
            pages++;
        } while (cursor is not null);
        Assert.Equal([(bobs[1], "carol"), (bobs[6], null), (bobs[5], null), (bobs[4], null), (bobs[3], null), (bobs[2], null), (bobs[0], null)], seen);
        Assert.Equal(3, pages);
        // A member of the team sees its team-only posts in the same feed.
        await Follow(viewer, carol.Require());
        Assert.Equal(20, (await social.Feed(viewer, "following", null, null, null, 50)).Items.Count(p => p.Body.StartsWith("Team only")));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [PostgresFact]
    public async Task FollowingReachesBackPastItsTimeWindowsWithoutRepeatingAPost()
    {
        // The feed reads a day of activity first and reaches further back while a page isn't full. A post reposted within
        // the first day but published long before shows once, at the repost, and never again at its publication time.
        const int Day = 24 * 60;
        using var clocked = new SocialHandlers(db, accounts, time: new FixedClock(Base.AddDays(1000)));
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol");
        await Follow(alice, bob.Require()); await Follow(alice, carol.Require());
        var old = await Post(bob, "Old"); await PublishedAt(old.Id, 0);
        await Repost(carol, old.Id, 999 * Day);
        var recent = await Post(bob, "Recent"); await PublishedAt(recent.Id, 999 * Day + 600);
        var earlier = await Post(bob, "A hundred days ago"); await PublishedAt(earlier.Id, 900 * Day);
        var ancient = await Post(bob, "Before the last window"); await PublishedAt(ancient.Id, -600 * Day);

        foreach (var size in new[] { 1, 2, 4 })
        {
            var seen = new List<(Guid, string?)>();
            string? cursor = null;
            do
            {
                var page = await clocked.Feed(alice, "following", null, null, cursor, size);
                seen.AddRange(Entries(page));
                cursor = page.NextCursor;
            } while (cursor is not null);
            Assert.Equal([(recent.Id, null), (old.Id, "carol"), (earlier.Id, null), (ancient.Id, null)], seen);
        }
        // Activity in the future (another clock) is still read.
        var ahead = await Post(bob, "Ahead"); await PublishedAt(ahead.Id, 1001 * Day);
        Assert.Equal(ahead.Id, (await clocked.Feed(alice, "following", null, null, null, 1)).Items[0].Id);
    }

    [PostgresFact]
    public async Task ListsOrderByPublicationTimeNotCreation()
    {
        var alice = await Person("alice");
        var article = await social.CreatePost(alice, new CreatePost(alice.Require(), "Long form body", "Drafted first", "article", Status: "draft"), null);
        var post = await Post(alice, "Posted in between");
        await social.EditPost(alice, article.Id, new UpdatePost("Long form body", "Drafted first", "published"));
        Assert.Equal([article.Id, post.Id], (await social.Feed(alice, null, null, null, null)).Items.Select(p => p.Id));
        Assert.Equal([article.Id, post.Id], (await social.Feed(alice, "following", null, null, null)).Items.Select(p => p.Id));
        var page1 = await social.Feed(alice, null, null, alice.Require(), null, 1);
        var page2 = await social.Feed(alice, null, null, alice.Require(), page1.NextCursor, 1);
        Assert.Equal([article.Id, post.Id], page1.Items.Concat(page2.Items).Select(p => p.Id));
        Assert.Null(page2.NextCursor);
    }
}
