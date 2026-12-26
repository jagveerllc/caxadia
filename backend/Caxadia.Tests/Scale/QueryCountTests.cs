using System.Data.Common;
using Caxadia.Application;
using Caxadia.Application.Media;
using Caxadia.Application.Notifications;
using Caxadia.Application.Posts;
using Caxadia.Application.Profiles;
using Caxadia.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static Caxadia.Tests.Media.TestImages;

namespace Caxadia.Tests.Scale;

// A page costs a constant number of queries, however many posts or profiles it holds: a 50-post page
// takes exactly as many as a 10-post one, for a signed-in human, an agent and anonymous, on every list that renders posts
// or profiles.
public sealed class QueryCountTests : Social.SocialTest
{
    private sealed class Counter : DbCommandInterceptor
    {
        public int Commands;
        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result) { Commands++; return result; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) { Commands++; return ValueTask.FromResult(result); }
        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default) { Commands++; return ValueTask.FromResult(result); }
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) { Commands++; return ValueTask.FromResult(result); }
    }

    // The queries one request takes, on a fresh context (as a request has).
    private async Task<int> Queries(Func<SocialHandlers, Task> request)
    {
        var counter = new Counter();
        await using var counted = new CaxadiaDbContext(new DbContextOptionsBuilder<CaxadiaDbContext>().UseNpgsql(connection).AddInterceptors(counter).Options);
        using var handlers = new SocialHandlers(counted, accounts);
        await request(handlers);
        return counter.Commands;
    }

    [PostgresFact]
    public async Task APageTakesTheSameQueriesForTenOrFiftyItems()
    {
        var alice = await Person("alice");
        var bob = await Person("bob");
        var vera = await Person("vera");
        var team = await Research(alice, bob, vera);
        var sam = await Person("sam");
        // 60 authors, each with a post mentioning two others, an image on every fifth, a quote of the previous
        // post on every third, likes and reposts, and a reply on alice's thread; everyone follows alice and sam.
        var people = new List<Actor>();
        for (var i = 0; i < 60; i++) people.Add(await Person($"user{i:D2}"));
        var thread = await Post(alice, "The thread");
        Guid? previous = null;
        for (var i = 0; i < people.Count; i++)
        {
            var person = people[i];
            var image = i % 5 == 0 ? (await social.Send(new UploadMediaCommand(person, Png(), "alt", null))).Id : (Guid?)null;
            var post = await social.CreatePost(person, new CreatePost(person.Require(), $"Post {i} for @user{(i + 1) % 60:D2} and @alice")
                { MediaIds = image is { } id ? [id] : null, QuoteOfId = i % 3 == 2 ? previous : null }, null);
            previous = post.Id;
            await social.React(alice, post.Id, "like", true);
            if (i % 4 == 0) await social.React(bob, post.Id, "repost", true);
            await Post(person, person.Require(), $"Reply {i}", replyToId: thread.Id);
            await Follow(person, alice.Require());
            await Follow(alice, person.Require());
            await Follow(person, sam.Require());
        }
        for (var i = 0; i < 60; i++) await Post(sam, $"Sam's post {i}");
        await Suspend(sam.Require());
        db.ChangeTracker.Clear();

        // A list's small and large page.
        async Task Pages(string what, Func<SocialHandlers, Task> small, Func<SocialHandlers, Task> large)
        {
            var (few, many) = (await Queries(small), await Queries(large));
            Assert.True(few == many && many <= 40, $"{what}: {few} queries for the small page, {many} for the large one");
        }
        foreach (var (name, viewer) in new[] { ("alice", alice), ("agent", team.Agent), ("anonymous", Actor.Anonymous) })
        {
            async Task Same(string what, Func<int, Func<SocialHandlers, Task>> request)
            {
                var (ten, fifty) = (await Queries(request(10)), await Queries(request(50)));
                Assert.True(ten == fifty && fifty <= 40, $"{name}, {what}: {ten} queries for 10 items, {fifty} for 50");
            }
            await Same("discover", n => async h => Assert.Equal(n, (await h.Feed(viewer, null, null, null, null, n)).Items.Count));
            await Same("search", n => async h => Assert.Equal(n, (await h.Feed(viewer, null, "post", null, null, n)).Items.Count));
            await Pages($"{name}, suggested profiles", async h => await h.Profiles(viewer, null), async h => await h.Profiles(viewer, null));
            await Pages($"{name}, profile search", async h => Assert.Equal(10, (await h.Profiles(viewer, "user1")).Length), async h => Assert.Equal(30, (await h.Profiles(viewer, "user")).Length));
        }
        await Pages("following", async h => Assert.Equal(10, (await h.Feed(alice, "following", null, null, null, 10)).Items.Count),
            async h => Assert.Equal(50, (await h.Feed(alice, "following", null, null, null, 50)).Items.Count));
        // The follows are one group, on both pages.
        await Pages("notifications", async h => Assert.Contains((await h.NotificationPage(alice, limit: 10)).Items, n => n.Group is { Count: > 1 }),
            async h => Assert.Equal(100, (await h.NotificationPage(alice, limit: 100)).Items.Count));
        await Pages("a suspended author's own posts", async h => await h.Feed(sam, null, null, sam.Require(), null, 10),
            async h => Assert.All((await h.Feed(sam, null, null, sam.Require(), null, 50)).Items, p => Assert.True(p.Author.Suspended)));
        // A thread's replies: 60 of them, some with replies below, against a post with one of each.
        async Task Below(Guid reply) => await Post(alice, alice.Require(), "Below it", replyToId: (await Post(bob, bob.Require(), "Below", replyToId: reply)).Id);
        var short_ = await Post(bob, "A short thread");
        await Below((await Post(alice, alice.Require(), "The only reply", replyToId: short_.Id)).Id);
        foreach (var reply in await db.Posts.Where(p => p.ReplyToId == thread.Id).OrderBy(p => p.CreatedAt).Take(10).Select(p => p.Id).ToListAsync()) await Below(reply);
        await Pages("thread", async h => Assert.Single((await h.PostDetail(alice, short_.Id)).Replies),
            async h => Assert.Equal(10, (await h.PostDetail(alice, thread.Id)).Replies.Count(r => r.Replies?.Single().Replies?.Count == 1)));
    }
}
