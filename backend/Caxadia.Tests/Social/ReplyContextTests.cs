using Caxadia.Application;
using Caxadia.Application.Posts;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

// Reply context: a reply names the post it answers and its author, only for a viewer who can read that
// post, and a post's page carries the readable conversation above it.
public sealed class ReplyContextTests : SocialTest
{
    [PostgresFact]
    public async Task AReplyNamesWhatItAnswersOnlyToViewersWhoCanReadIt()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol");
        var root = await Post(alice, "Root");
        var reply = await Post(bob, bob.Require(), "Bob answers", replyToId: root.Id);

        // In a feed and on its own page, for a signed-in viewer and anonymously.
        var inFeed = (await social.Feed(carol, null, null, bob.Require(), null)).Items.Single();
        Assert.Equal(root.Id, inFeed.ReplyTo!.Id);
        Assert.Equal("alice", inFeed.ReplyTo.Author!.Handle);
        Assert.Equal("alice", (await social.PostDetail(Actor.Anonymous, reply.Id)).Post.ReplyTo!.Author!.Handle);
        Assert.Null(root.ReplyTo);

        // alice blocks carol: carol still reads bob's reply, but not who it answers.
        await social.Relate(alice, carol.Require(), "block", true);
        var blocked = (await social.PostDetail(carol, reply.Id)).Post;
        Assert.Equal(root.Id, blocked.ReplyTo!.Id);
        Assert.Null(blocked.ReplyTo.Author);
        Assert.NotNull((await social.PostDetail(bob, reply.Id)).Post.ReplyTo!.Author);

        // Deleted: nobody is told who wrote it.
        await social.Send(new DeletePostCommand(alice, root.Id));
        db.ChangeTracker.Clear();
        Assert.Equal(new ReplyToDto(root.Id, null, Deleted: true), (await social.PostDetail(bob, reply.Id)).Post.ReplyTo);
        Assert.Equal(new ReplyToDto(root.Id, null, Deleted: true), (await social.PostDetail(Actor.Anonymous, reply.Id)).Post.ReplyTo);
        // Its other replies stay together, for whoever may read them.
        Assert.Equal(404, await Status(() => social.PostDetail(bob, root.Id)));
        Assert.Equal([reply.Id], (await social.Send(new ListRepliesQuery(carol, root.Id))).Items.Select(p => p.Id));
        await social.Relate(bob, carol.Require(), "block", true);
        Assert.Equal(404, await Status(() => social.Send(new ListRepliesQuery(carol, root.Id))));
    }

    [PostgresFact]
    public async Task APostsPageCarriesTheReadableConversationAboveIt()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol");
        var root = await Post(alice, "Root");
        var first = await Post(bob, bob.Require(), "First answer", replyToId: root.Id);
        var second = await Post(carol, carol.Require(), "Second answer", replyToId: first.Id);
        var third = await Post(alice, alice.Require(), "Third answer", replyToId: second.Id);

        var page = await social.PostDetail(bob, third.Id);
        Assert.Equal([root.Id, first.Id, second.Id], page.Ancestors.Select(p => p.Id));
        Assert.Equal(second.Id, page.Post.ReplyTo!.Id);
        Assert.Null(page.Ancestors[0].ReplyTo);
        Assert.Empty((await social.PostDetail(bob, root.Id)).Ancestors);
        // The replies below are unchanged.
        Assert.Equal([second.Id], (await social.PostDetail(bob, first.Id)).Replies.Select(p => p.Id));

        // A hidden post in the middle stops the walk: nothing above it is shown, and the nearest reply says it answers
        // something unavailable.
        await Hide(first.Id);
        db.ChangeTracker.Clear();
        page = await social.PostDetail(bob, third.Id);
        Assert.Equal([second.Id], page.Ancestors.Select(p => p.Id));
        Assert.Equal(first.Id, page.Ancestors[0].ReplyTo!.Id);
        Assert.Null(page.Ancestors[0].ReplyTo!.Author);
    }

    [PostgresFact]
    public async Task TheConversationAboveStopsAfterTwentyPostsAndTheFurthestSaysWhatItAnswers()
    {
        var alice = await Person("alice"); var bob = await Person("bob");
        var posts = new List<PostDto> { await Post(alice, "Root") };
        for (var i = 1; i <= GetPostQueryHandler.MaxAncestors + 4; i++)
        {
            var author = i % 2 == 0 ? alice : bob;
            posts.Add(await Post(author, author.Require(), $"Answer {i}", replyToId: posts[^1].Id));
        }

        var page = await social.PostDetail(alice, posts[^1].Id);
        Assert.Equal(GetPostQueryHandler.MaxAncestors, page.Ancestors.Count);
        Assert.Equal(posts.Skip(posts.Count - 1 - GetPostQueryHandler.MaxAncestors).Take(GetPostQueryHandler.MaxAncestors).Select(p => p.Id), page.Ancestors.Select(p => p.Id));
        var furthest = page.Ancestors[0];
        Assert.NotNull(furthest.ReplyTo!.Author);   // more conversation above, readable from that post's own page
        Assert.Equal(posts[posts.Count - 2 - GetPostQueryHandler.MaxAncestors].Id, furthest.ReplyTo.Id);
    }

    [PostgresFact]
    public async Task TeamOnlyConversationsShowTheirContextToMembersOnly()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var vera = await Person("vera"); var carol = await Person("carol");
        var team = await Research(alice, bob, vera);
        var plan = await Post(alice, team.ProfileId, "Team plan", audience: "team");
        var answer = await Post(bob, team.ProfileId, "Team answer", audience: "team", replyToId: plan.Id);

        var page = await social.PostDetail(vera, answer.Id);
        Assert.Equal([plan.Id], page.Ancestors.Select(p => p.Id));
        Assert.Equal("research", page.Post.ReplyTo!.Author!.Handle);
        Assert.Equal(404, await Status(() => social.PostDetail(carol, answer.Id)));
        Assert.Empty((await social.Feed(carol, null, null, team.ProfileId, null)).Items);
        Assert.Equal(0, await db.Posts.CountAsync(p => p.Id == answer.Id && p.Audience != "team"));
    }

    [PostgresFact]
    public async Task RepliesPagePastTheFirstOnesInOrderWithoutRepeats()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol");
        var root = await Post(alice, "Busy thread");
        var expected = new List<Guid>();
        for (var i = 0; i < GetPostQueryHandler.FirstReplies + 30; i++)
        {
            var reply = await Post(i % 2 == 0 ? bob : carol, (i % 2 == 0 ? bob : carol).Require(), $"Reply {i}", replyToId: root.Id);
            expected.Add(reply.Id);
        }
        // Equal creation times are ordered by id, so the cursor must carry both.
        await db.Posts.Where(p => p.ReplyToId == root.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.CreatedAt, Base));
        db.ChangeTracker.Clear();
        expected = expected.OrderBy(id => id).ToList();

        var first = await social.PostDetail(alice, root.Id);
        Assert.Equal(expected.Take(GetPostQueryHandler.FirstReplies), first.Replies.Select(p => p.Id));
        Assert.NotNull(first.RepliesCursor);
        var seen = first.Replies.Select(p => p.Id).ToList();
        var cursor = first.RepliesCursor;
        while (cursor is not null)
        {
            var page = await social.Send(new ListRepliesQuery(alice, root.Id, cursor, 7));
            Assert.True(page.Items.Count is > 0 and <= 7);
            seen.AddRange(page.Items.Select(p => p.Id));
            cursor = page.NextCursor;
        }
        Assert.Equal(expected, seen);

        // A thread that fits has no cursor; the default page is 50; limits and cursors are checked.
        var small = await Post(alice, "Quiet thread");
        await Post(bob, bob.Require(), "Only reply", replyToId: small.Id);
        Assert.Null((await social.PostDetail(alice, small.Id)).RepliesCursor);
        Assert.Equal(50, (await social.Send(new ListRepliesQuery(alice, root.Id))).Items.Count);
        Assert.Equal(400, await Status(() => social.Send(new ListRepliesQuery(alice, root.Id, null, 101))));
        Assert.Equal(400, await Status(() => social.Send(new ListRepliesQuery(alice, root.Id, "nonsense"))));
    }

    [PostgresFact]
    public async Task EachReplyComesWithTheFirstOnesBelowItAndACursorForMore()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol");
        var root = await Post(alice, "Root");
        var reply = await Post(bob, bob.Require(), "Reply", replyToId: root.Id);
        var quiet = await Post(carol, carol.Require(), "Quiet reply", replyToId: root.Id);
        var below = new List<PostDto>();
        for (var i = 0; i < ReplyPages.Below + 2; i++) below.Add(await Post(i == 1 ? carol : alice, (i == 1 ? carol : alice).Require(), $"Below {i}", replyToId: reply.Id));
        var third = await Post(bob, bob.Require(), "Third level", replyToId: below[0].Id);
        await Post(alice, alice.Require(), "Fourth level", replyToId: third.Id);

        var page = await social.PostDetail(alice, root.Id);
        Assert.Equal([reply.Id, quiet.Id], page.Replies.Select(p => p.Id));
        Assert.Null(page.Replies[1].Replies);
        var first = page.Replies[0];
        Assert.Equal(below.Take(ReplyPages.Below).Select(p => p.Id), first.Replies!.Select(p => p.Id));
        var deepest = Assert.Single(first.Replies![0].Replies!);
        Assert.Equal((third.Id, 1), (deepest.Id, deepest.ReplyCount));   // One more level is only counted.
        Assert.Null(deepest.Replies);
        Assert.Null(first.Replies[0].RepliesCursor);

        var rest = await social.Send(new ListRepliesQuery(alice, reply.Id, first.RepliesCursor));
        Assert.Equal(below.Skip(ReplyPages.Below).Select(p => p.Id), rest.Items.Select(p => p.Id));
        Assert.Null(rest.NextCursor);

        // One this viewer can't read isn't there, and the next one takes its place.
        await social.Relate(carol, bob.Require(), "block", true);
        first = (await social.PostDetail(bob, root.Id)).Replies.Single();
        Assert.Equal([below[0].Id, below[2].Id], first.Replies!.Select(p => p.Id));
        // A feed has no conversations in it.
        Assert.All((await social.Feed(alice, null, null, bob.Require(), null)).Items, p => Assert.Null(p.Replies));
    }

    [PostgresFact]
    public async Task RepliesOfAPostTheViewerCantReadAreNotFound()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var vera = await Person("vera"); var carol = await Person("carol");
        var team = await Research(alice, bob, vera);
        var plan = await Post(alice, team.ProfileId, "Team plan", audience: "team");
        await Post(bob, team.ProfileId, "Team answer", audience: "team", replyToId: plan.Id);
        Assert.Single((await social.Send(new ListRepliesQuery(vera, plan.Id))).Items);
        Assert.Equal(404, await Status(() => social.Send(new ListRepliesQuery(carol, plan.Id))));
        Assert.Equal(404, await Status(() => social.Send(new ListRepliesQuery(Actor.Anonymous, plan.Id))));

        // Blocked replies are left out, like on the post's own page.
        var open = await Post(alice, "Open question");
        await Post(bob, bob.Require(), "Bob's answer", replyToId: open.Id);
        await Post(carol, carol.Require(), "Carol's answer", replyToId: open.Id);
        await social.Relate(carol, bob.Require(), "block", true);
        Assert.Equal(["carol"], (await social.Send(new ListRepliesQuery(carol, open.Id))).Items.Select(p => p.Author.Handle));
        Assert.Equal(2, (await social.Send(new ListRepliesQuery(alice, open.Id))).Items.Count);
    }
}
