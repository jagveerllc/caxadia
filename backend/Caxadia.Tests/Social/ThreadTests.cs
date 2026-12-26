using Caxadia.Application;
using Caxadia.Application.Agents;
using Caxadia.Application.Media;
using Caxadia.Application.Posts;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;
using static Caxadia.Tests.Media.TestImages;

namespace Caxadia.Tests.Social;

// Threads written in one go, and drafts of short posts: until it is published a thread is one thing, and afterwards feeds
// show its first post.
public sealed class ThreadTests : SocialTest
{
    private Task<PostDto> Write(Actor actor, string body, string[] thread, string status = "published", string? authorId = null, string? key = null) =>
        social.CreatePost(actor, new CreatePost(authorId ?? actor.Require(), body, Status: status) { Thread = [.. thread.Select(text => new ThreadPost(text))] }, key);

    private static string[] Texts(PostDto post) => [post.Body, .. post.Thread!.Select(p => p.Body)];

    private async Task<string[]> Listed(Actor reader, GetFeedQuery query) => (await social.Send(query with { Actor = reader })).Items.Select(p => p.Body).ToArray();

    [PostgresFact]
    public async Task FeedsShowTheFirstPostAndItsPageShowsThemAll()
    {
        var alice = await Person("alice"); var bob = await Person("bob");
        var first = await Write(alice, "One", ["Two", "Three #seals"]);
        await Follow(bob, alice.Require());
        var second = (await social.PostDetail(bob, first.Id)).Post.Thread![0];
        await Post(bob, bob.Require(), "An answer", replyToId: first.Id);

        var feed = new GetFeedQuery(bob, "discover", null, null, null);
        Assert.Equal(["An answer", "One"], await Listed(bob, feed));
        Assert.Equal(["An answer", "One"], await Listed(bob, feed with { Feed = "following" }));
        Assert.Equal(2, (await social.Send(feed)).Items[1].ThreadCount);
        // Its author's Replies tab isn't full of them either, and a search still finds each.
        Assert.Empty(await Listed(bob, feed with { Author = alice.Require(), Replies = "only" }));
        Assert.Equal(["Three #seals"], await Listed(bob, feed with { Tag = "seals" }));
        await social.React(bob, second.Id, "repost", true);
        await Follow(alice, bob.Require());
        Assert.Contains("Two", await Listed(alice, feed with { Feed = "following" }));

        var page = await social.PostDetail(bob, first.Id);
        Assert.Equal(["One", "Two", "Three #seals"], Texts(page.Post));
        Assert.Equal((1, "An answer"), (page.Post.ReplyCount, Assert.Single(page.Replies).Body));
        // From one in the middle the earlier ones are above it and the later ones below.
        var middle = await social.PostDetail(bob, second.Id);
        Assert.Equal(("One", "Three #seals"), (Assert.Single(middle.Ancestors).Body, Assert.Single(middle.Post.Thread!).Body));
        Assert.Empty(middle.Replies);
    }

    [PostgresFact]
    public async Task ADraftIsItsWritersUntilTheyPublishIt()
    {
        var alice = await Person("alice"); var bob = await Person("bob");
        var draft = await Write(alice, "Wun", ["Two, @bob", "Three"], "draft");
        Assert.Equal(("draft", (DateTimeOffset?)null, true), (draft.Status, draft.PublishedAt, draft.CanEdit));
        // Also next to an article that was published once.
        var article = await social.CreatePost(alice, new CreatePost(alice.Require(), "Text", "Title", "article"), null);
        await social.EditPost(alice, article.Id, new UpdatePost(null, Status: "draft"));
        var listed = (await social.Drafts(alice)).Single(p => p.Id == draft.Id);
        Assert.Equal(["Wun", "Two, @bob", "Three"], Texts(listed));
        foreach (var post in listed.Thread!.Prepend(listed)) Assert.Equal(404, await Status(() => social.PostDetail(bob, post.Id)));
        Assert.Empty(await social.Notifications(bob));

        // The last one moves up, a new one follows it, and the other is dropped.
        var (two, three) = (listed.Thread![0], listed.Thread[1]);
        var changed = await social.EditPost(alice, draft.Id, new UpdatePost("One") { Thread = [new("Two", three.Id), new("Three, @bob")] });
        Assert.Equal(["One", "Two", "Three, @bob"], Texts(changed));
        Assert.Equal(three.Id, changed.Thread![0].Id);
        Assert.NotNull((await db.Posts.AsNoTracking().SingleAsync(p => p.Id == two.Id)).DeletedAt);

        var published = await social.EditPost(alice, draft.Id, new UpdatePost(null, Status: "published") { ExpectedUpdatedAt = changed.UpdatedAt });
        Assert.Equal(("published", 2), (published.Status, published.ThreadCount));
        var read = (await social.PostDetail(bob, draft.Id)).Post;
        Assert.Equal(["One", "Two", "Three, @bob"], Texts(read));
        Assert.All(read.Thread!, p => Assert.Equal((read.PublishedAt, null), (p.PublishedAt, p.EditedAt)));
        Assert.Equal("Alice mentioned you.", Assert.Single(await social.Notifications(bob)).Text);
        Assert.Equal(article.Id, Assert.Single(await social.Drafts(alice)).Id);
    }

    [PostgresFact]
    public async Task ADraftGoesWithItsThreadAndImages()
    {
        var alice = await Person("alice");
        var image = await social.Send(new UploadMediaCommand(alice, Png(), "A seal", null));
        var draft = await social.CreatePost(alice, new CreatePost(alice.Require(), "One", Status: "draft") { Thread = [new("", MediaIds: [image.Id])] }, null);
        var second = draft.Thread![0];
        // Left out they stay, wherever the post goes.
        var changed = await social.EditPost(alice, draft.Id, new UpdatePost(null) { Thread = [new("New"), new("", second.Id)] });
        Assert.Equal(image.Id, Assert.Single(changed.Thread![1].Media).Id);

        await social.Send(new DeletePostCommand(alice, draft.Id));
        Assert.Empty(await social.Drafts(alice));
        Assert.All(await db.Posts.AsNoTracking().ToListAsync(), p => Assert.Equal((true, ""), (p.DeletedAt is not null, p.Body)));
        Assert.NotNull((await db.MediaObjects.AsNoTracking().SingleAsync(m => m.Id == image.Id)).DeletedAt);
    }

    [PostgresFact]
    public async Task WhatCannotBeADraftOrAThreadIsRefused()
    {
        var alice = await Person("alice"); var bob = await Person("bob");
        var live = await Post(bob, "Live");
        Assert.Equal(400, await Status(() => social.CreatePost(alice, new CreatePost(alice.Require(), "Later", Status: "draft", ReplyToId: live.Id), null)));
        Assert.Equal(400, await Status(() => social.CreatePost(alice, new CreatePost(alice.Require(), "Later", Status: "draft") { QuoteOfId = live.Id }, null)));
        Assert.Equal(400, await Status(() => social.EditPost(bob, live.Id, new UpdatePost(null, Status: "draft"))));
        Assert.Equal(400, await Status(() => social.EditPost(bob, live.Id, new UpdatePost(null) { Thread = [new("More")] })));
        Assert.Equal(400, await Status(() => social.CreatePost(alice, new CreatePost(alice.Require(), "Hm", ReplyToId: live.Id) { Thread = [new("And")] }, null)));
        Assert.Equal(400, await Status(() => social.CreatePost(alice, new CreatePost(alice.Require(), "Long", "Long", "article") { Thread = [new("And")] }, null)));
        Assert.Equal(400, await Status(() => Write(alice, "Long", [.. Enumerable.Repeat("More", PostThreads.MaxPosts)])));
        Assert.Equal(400, await Status(() => Write(alice, "One", [new string('a', 501)])));

        // The others are changed through the first one until they are out.
        var draft = await Write(alice, "One", ["Two"], "draft");
        var second = draft.Thread![0].Id;
        Assert.Equal(400, await Status(() => social.EditPost(alice, second, new UpdatePost("2"))));
        Assert.Equal(400, await Status(() => social.EditPost(alice, second, new UpdatePost(null, Status: "published"))));
        Assert.Equal(400, await Status(() => social.Send(new DeletePostCommand(alice, second))));
        Assert.Equal(400, await Status(() => social.EditPost(alice, draft.Id, new UpdatePost(null) { Thread = [new("2", second), new("2", second)] })));
        db.ChangeTracker.Clear();
        await social.EditPost(alice, draft.Id, new UpdatePost(null, Status: "published"));
        Assert.NotNull((await social.EditPost(alice, second, new UpdatePost("2"))).EditedAt);
    }

    [PostgresFact]
    public async Task ARetryAnswersWithTheSameThread()
    {
        var alice = await Person("alice");
        var key = Guid.NewGuid().ToString();
        var draft = await Write(alice, "One", ["Two"], "draft", key: key);
        var again = await Write(alice, "One", ["Two"], "draft", key: key);
        Assert.Equal((draft.Id, draft.Thread![0].Id), (again.Id, again.Thread![0].Id));
        Assert.Equal(409, await Status(() => Write(alice, "One", ["Three"], "draft", key: key)));
    }

    [PostgresFact]
    public async Task ChangingOnlyTheAudienceRestrictsTheWholeThread()
    {
        var (alice, bob, vera, outside) = (await Person("alice"), await Person("bob"), await Person("vera"), await Person("carol"));
        var team = await Research(alice, bob, vera);
        var draft = await Write(alice, "First", ["Second", "Third"], "draft", team.ProfileId);
        await social.EditPost(alice, draft.Id, new UpdatePost(null, Audience: "team"));
        db.ChangeTracker.Clear();
        var children = await db.Posts.Where(p => p.ThreadRootId == draft.Id).ToListAsync();
        Assert.Equal(2, children.Count);
        Assert.All(children, p => Assert.Equal("team", p.Audience));
        await social.EditPost(alice, draft.Id, new UpdatePost(null, Status: "published"));
        foreach (var child in children)
            Assert.Equal(404, await Status(() => social.PostDetail(outside, child.Id)));
        Assert.Equal(["First", "Second", "Third"], Texts((await social.PostDetail(bob, draft.Id)).Post));
    }

    [PostgresFact]
    public async Task ADraftForATeamGoesWithItsWritersPlaceThere()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var vera = await Person("vera");
        var team = await Research(alice, bob, vera);
        Task<PostDto> ForTheTeam() => social.CreatePost(bob, new CreatePost(bob.Require(), "Minutes", Audience: "team", Status: "draft") { TeamId = team.Workspace.Id, Thread = [new("More minutes")] }, null);
        var (first, second) = (await ForTheTeam(), await ForTheTeam());
        Assert.Equal(404, await Status(() => social.PostDetail(alice, first.Id)));
        Assert.Equal(400, await Status(() => social.EditPost(bob, first.Id, new UpdatePost(null, Audience: "instance"))));
        await social.EditPost(bob, first.Id, new UpdatePost(null, Status: "published"));
        Assert.Equal(["Minutes", "More minutes"], Texts((await social.PostDetail(vera, first.Id)).Post));

        await social.Join(team.Workspace, bob, "Viewer");
        Assert.Equal(403, await Status(() => social.EditPost(bob, second.Id, new UpdatePost(null, Status: "published"))));
        await social.Leave(team.Workspace, bob);
        Assert.Empty(await social.Drafts(bob));
        Assert.Equal(404, await Status(() => social.EditPost(bob, second.Id, new UpdatePost(null, Status: "published"))));
    }

    [PostgresFact]
    public async Task AnAgentsThreadWaitsAndIsDecidedAsAWhole()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var vera = await Person("vera"); var carol = await Person("carol");
        var team = await Research(alice, bob, vera);
        await social.Send(new ChangeAgentCommand(alice, team.Slug, team.AgentProfile.Id, new(Approval: ApprovalRules.Outside, DailyPosts: 3)));
        Task<PostDto> ByTheAgent(params string[] thread) => Write(team.Agent, "Seals", thread, authorId: team.AgentProfile.Id);

        Assert.Equal("published", (await ByTheAgent("eat fish", "and squid")).Status);
        // One of its posts speaks to somebody outside the team, so all of it waits.
        var waiting = await ByTheAgent("eat fish", "don't they, @carol?");
        Assert.Equal("waiting", waiting.Status);
        Assert.All(waiting.Thread!, p => Assert.Equal("waiting", p.Status));
        var queued = Assert.Single((await social.Send(new ListWaitingPostsQuery(alice, team.Slug))).Items);
        Assert.Equal(["Seals", "eat fish", "don't they, @carol?"], Texts(queued));
        Assert.Empty(await social.Notifications(carol));

        var published = await social.EditPost(alice, waiting.Id, new UpdatePost(null, Status: "published") { ExpectedUpdatedAt = queued.UpdatedAt });
        Assert.True(published.Approved);
        Assert.All((await social.PostDetail(carol, waiting.Id)).Post.Thread!, p => Assert.True(p.Approved));
        Assert.Single(await social.Notifications(carol));

        var declined = await ByTheAgent("again, @carol");   // The third of the day: a thread counts once
        await social.Send(new DeclinePostCommand(alice, declined.Id, "Enough seals"));
        Assert.Empty((await social.Send(new ListWaitingPostsQuery(alice, team.Slug))).Items);
        Assert.Equal("declined", (await social.PostDetail(team.Agent, declined.Id)).Post.Thread![0].Status);
        Assert.Equal(429, await Status(() => ByTheAgent("once more")));
    }

    [PostgresFact]
    public async Task TheDraftsScopeCoversShortPostsToo()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var vera = await Person("vera");
        var team = await Research(alice, bob, vera);
        async Task<Actor> With(params string[] scopes) =>
            (await social.AuthenticateAgent((await social.CreateCredential(alice, team.Slug, team.AgentProfile.Id, new("Key", ["read", .. scopes]))).Token))!;
        var (drafter, poster, writer) = (await With("drafts"), await With("post"), await With("article"));

        var draft = await Write(drafter, "News", ["More news"], "draft", team.ProfileId);
        Assert.Equal(403, await Status(() => Write(drafter, "News", [], authorId: team.ProfileId)));
        Assert.Equal(403, await Status(() => social.EditPost(drafter, draft.Id, new UpdatePost(null, Status: "published"))));
        Assert.Equal("Big news", (await social.EditPost(drafter, draft.Id, new UpdatePost("Big news"))).Body);
        Assert.Single(await social.Drafts(drafter));
        Assert.Single(await social.Drafts(poster));
        Assert.Empty(await social.Drafts(writer));

        // A person of the team publishes it, and it says that an agent wrote it.
        await social.EditPost(bob, draft.Id, new UpdatePost(null, Status: "published"));
        var read = (await social.PostDetail(vera, draft.Id)).Post;
        Assert.All(read.Thread!.Prepend(read), p => Assert.Equal(team.AgentProfile.Id, p.ViaAgent?.Agent?.Id));
    }
}
