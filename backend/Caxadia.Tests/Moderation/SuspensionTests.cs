using Caxadia.Application;
using Caxadia.Application.Posts;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Moderation;

// Suspension and deletion are ContentAccess predicates: a suspended or deleted profile and
// everything it authored leave every read path for everyone else, and come back when the suspension is lifted. A suspended
// profile stays readable to whoever it belongs to: the person themselves, or the team's members.
public sealed class SuspensionTests : Social.SocialTest
{
    private sealed record World(Actor Alice, Actor Bob, Actor Carol, PostDto AlicePost, PostDto AliceArticle, PostDto BobPost, PostDto BobQuote,
        PostDto BobMention, PostDto AliceReply);

    // alice is about to be suspended. carol follows only her; alice reposts, likes, follows, replies to and mentions bob;
    // bob quotes and mentions alice.
    private async Task<World> Seed()
    {
        var (alice, bob, carol) = (await Person("alice"), await Person("bob"), await Person("carol"));
        await Follow(carol, alice.Require());
        var alicePost = await Post(alice, "Alice post about gardens @bob");
        var article = await social.CreatePost(alice, new CreatePost(alice.Require(), "Alice article body", "Alice article", "article"), null);
        var bobPost = await Post(bob, "Bob post");
        await Repost(alice, bobPost.Id, 1);
        await social.React(alice, bobPost.Id, "like", true);
        await Follow(alice, bob.Require());
        var reply = await Post(alice, alice.Require(), "Alice reply", replyToId: bobPost.Id);
        var quote = await Post(bob, "Bob quotes alice", alicePost.Id);
        var mention = await Post(bob, "Hello @alice");
        return new(alice, bob, carol, alicePost, article, bobPost, quote, mention, reply);
    }

    private async Task<HashSet<Guid>> Ids(Actor viewer, string? feed = null, string? query = null, string? author = null) =>
        (await social.Feed(viewer, feed, query, author, null, 50)).Items.Select(p => p.Id).ToHashSet();

    [PostgresFact]
    public async Task ASuspendedAuthorLeavesEveryReadPathAndComesBackWhenUnsuspended()
    {
        var w = await Seed();
        Assert.Contains(w.AlicePost.Id, await Ids(w.Bob));
        Assert.NotEmpty(await social.Notifications(w.Bob));
        await Suspend(w.Alice.Require());

        foreach (var viewer in new[] { w.Bob, w.Carol, Actor.Anonymous })
        {
            var discover = await Ids(viewer);
            Assert.DoesNotContain(w.AlicePost.Id, discover);
            Assert.DoesNotContain(w.AliceArticle.Id, discover);
            Assert.DoesNotContain(w.AliceReply.Id, discover);
            Assert.Empty(await Ids(viewer, author: w.Alice.Require()));
            Assert.Empty(await Ids(viewer, query: "gardens"));
            Assert.Empty(await Ids(viewer, query: "alice article"));
            Assert.Equal(404, await Status(() => social.PostDetail(viewer, w.AlicePost.Id)));
            Assert.Equal(404, await Status(() => social.PostDetail(viewer, w.AliceArticle.Id)));
            Assert.Equal(404, await Status(() => Profile(viewer, "alice")));
            Assert.DoesNotContain(await social.Profiles(viewer, "alice"), p => p.Handle == "alice");

            // The thread loses her reply; the quote shows "unavailable"; her mention is plain text.
            var thread = await social.PostDetail(viewer, w.BobPost.Id);
            Assert.Empty(thread.Replies);
            Assert.Equal(0, thread.Post.ReplyCount);
            Assert.Null((await social.PostDetail(viewer, w.BobQuote.Id)).Post.Quote!.Post);
            Assert.Empty((await social.PostDetail(viewer, w.BobMention.Id)).Post.Mentions);
        }
        // Following: neither her posts nor her repost of bob's post.
        Assert.Empty((await social.Feed(w.Carol, "following", null, null, null, 50)).Items);
        // Her like, follow and reply notifications to bob are gone, and so is the mention of her for a new post.
        Assert.Empty(await social.Notifications(w.Bob));
        Assert.Equal(0, await social.NewCount(w.Bob));
        var later = await Post(w.Bob, "Still there @alice?");
        Assert.False(await db.Mentions.AnyAsync(m => m.PostId == later.Id));
        Assert.Empty(later.Mentions);

        await Unsuspend(w.Alice.Require());
        Assert.Contains(w.AlicePost.Id, await Ids(w.Bob));
        Assert.Equal("alice", (await Profile(Actor.Anonymous, "alice")).Handle);
        Assert.NotNull((await social.PostDetail(w.Bob, w.BobQuote.Id)).Post.Quote!.Post);
        Assert.Equal(["alice"], (await social.PostDetail(w.Bob, w.BobMention.Id)).Post.Mentions);
        Assert.Contains(await social.Notifications(w.Bob), n => n.Kind == "like");
        Assert.Equal("alice", (await social.Feed(w.Carol, "following", null, null, null, 50)).Items.Single(p => p.Id == w.BobPost.Id).RepostedBy?.Handle);
    }

    [PostgresFact]
    public async Task ASuspendedHumanStillReadsTheirOwnProfileAndPostsReadOnly()
    {
        var w = await Seed();
        await social.CreateWorkspace(w.Alice, new("Garden club", "garden"));
        await Suspend(w.Alice.Require());

        var me = await social.Me(w.Alice);
        Assert.True(me.Profile.Suspended);
        Assert.Contains(me.Workspaces, ws => ws.Kind == "Personal");
        Assert.All(me.Workspaces, ws => Assert.False(ws.CanPublish));

        var own = await Profile(w.Alice, "alice");
        Assert.True(own.Suspended);
        Assert.Contains(w.AlicePost.Id, await Ids(w.Alice, author: w.Alice.Require()));
        var post = (await social.PostDetail(w.Alice, w.AlicePost.Id)).Post;
        Assert.False(post.CanEdit);
        Assert.True(post.Author.Suspended);
        Assert.Equal(403, await Status(() => social.EditPost(w.Alice, w.AlicePost.Id, new UpdatePost("Edited while suspended"))));
        Assert.Equal(403, await Status(() => Post(w.Alice, "Posting while suspended")));
        // Drafts follow CanEdit: a suspended human lists and opens none of theirs.
        await db.Posts.Where(p => p.Id == w.AliceArticle.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, "draft"));
        db.ChangeTracker.Clear();
        Assert.Empty(await social.Drafts(w.Alice));
        Assert.Equal(404, await Status(() => social.PostDetail(w.Alice, w.AliceArticle.Id)));
        // Everyone else's content stays readable to her.
        Assert.Contains(w.BobPost.Id, await Ids(w.Alice));
        Assert.False((await Profile(w.Bob, "bob")).Suspended);
    }

    [PostgresFact]
    public async Task ADeletedProfileIsHiddenFromEveryoneIncludingItself()
    {
        var w = await Seed();
        await DeleteAccount(w.Alice.Require());
        foreach (var viewer in new[] { w.Bob, Actor.Anonymous, w.Alice })
        {
            Assert.Equal(404, await Status(() => Profile(viewer, "alice")));
            Assert.Equal(404, await Status(() => social.PostDetail(viewer, w.AlicePost.Id)));
            Assert.DoesNotContain(w.AlicePost.Id, await Ids(viewer));
        }
        Assert.Empty(await social.Notifications(w.Bob));
        Assert.Empty((await social.PostDetail(w.Bob, w.BobPost.Id)).Replies);
    }

    [PostgresFact]
    public async Task ASuspendedTeamIsItsMembersToReadOnlyAndItsAgentsAreRefused()
    {
        var (owner, member, viewer, outsider) = (await Person("owner"), await Person("member"), await Person("viewer"), await Person("outsider"));
        var t = await Research(owner, member, viewer);
        var token = (await social.CreateCredential(owner, t.Slug, t.AgentProfile.Id, new("Second", ["read", "post"]))).Token;
        var teamPost = await Post(member, t.ProfileId, "Team announcement");
        var teamOnly = await Post(member, t.ProfileId, "Team-only plans", "team");
        var agentPost = await Post(t.Agent, t.AgentProfile.Id, "Agent digest");
        var personal = await Post(member, "Member's own post");
        var teamDraft = await social.CreatePost(member, new CreatePost(t.ProfileId, "Team draft body", "Team draft", "article", Status: "draft"), null);
        var ownDraft = await social.CreatePost(member, new CreatePost(member.Require(), "Own draft body", "Own draft", "article", Status: "draft"), null);
        Assert.Equal(2, (await social.Drafts(member)).Count);
        await Suspend(t.ProfileId);

        foreach (var reader in new[] { outsider, Actor.Anonymous })
        {
            var discover = await Ids(reader);
            Assert.DoesNotContain(teamPost.Id, discover);
            Assert.DoesNotContain(teamOnly.Id, discover);
            Assert.DoesNotContain(agentPost.Id, discover);
            Assert.Contains(personal.Id, discover);
            Assert.Equal(404, await Status(() => Profile(reader, "research")));
            Assert.Equal(404, await Status(() => Profile(reader, "research-bot")));
            Assert.Equal(404, await Status(() => social.PostDetail(reader, agentPost.Id)));
        }
        foreach (var reader in new[] { owner, member, viewer })
        {
            Assert.True((await Profile(reader, "research")).Suspended);
            Assert.Equal(teamPost.Id, (await social.PostDetail(reader, teamPost.Id)).Post.Id);
            Assert.Equal(teamOnly.Id, (await social.PostDetail(reader, teamOnly.Id)).Post.Id);
            Assert.Equal(agentPost.Id, (await social.PostDetail(reader, agentPost.Id)).Post.Id);
        }
        // Its agents' credentials are refused like revoked ones; nobody publishes as the team or its agents, and its drafts
        // are nobody's to list (the members' own still are).
        Assert.Equal([ownDraft.Id], (await social.Drafts(member)).Select(d => d.Id));
        Assert.Null(await social.AuthenticateAgent(token));
        Assert.Equal(403, await Status(() => Post(member, t.ProfileId, "Still publishing?")));
        Assert.False((await social.Me(owner)).Workspaces.Single(ws => ws.Slug == "research").CanPublish);

        await Unsuspend(t.ProfileId);
        Assert.NotNull(await social.AuthenticateAgent(token));
        Assert.Contains(teamDraft.Id, (await social.Drafts(member)).Select(d => d.Id));
        Assert.Contains(agentPost.Id, await Ids(outsider));
        Assert.Contains(teamOnly.Id, await Ids(member));
        Assert.True((await social.Me(owner)).Workspaces.Single(ws => ws.Slug == "research").CanPublish);
    }

    [PostgresFact]
    public async Task ASuspendedAgentIsRefusedAndHiddenWhileItsTeamCarriesOn()
    {
        var (owner, member, viewer, outsider) = (await Person("owner"), await Person("member"), await Person("viewer"), await Person("outsider"));
        var t = await Research(owner, member, viewer);
        var token = (await social.CreateCredential(owner, t.Slug, t.AgentProfile.Id, new("Second", ["read", "post"]))).Token;
        var agentPost = await Post(t.Agent, t.AgentProfile.Id, "Agent digest");
        var teamPost = await Post(member, t.ProfileId, "Team announcement");
        await Suspend(t.AgentProfile.Id);

        Assert.Null(await social.AuthenticateAgent(token));
        Assert.DoesNotContain(agentPost.Id, await Ids(outsider));
        Assert.Contains(teamPost.Id, await Ids(outsider));
        Assert.Equal(404, await Status(() => Profile(outsider, "research-bot")));
        // The team still sees which agent it is.
        Assert.True((await Profile(member, "research-bot")).Suspended);
        Assert.Contains((await social.Workspace(owner, t.Slug)).Members, m => m.Profile.Handle == "research-bot" && m.Profile.Suspended);
    }

    [PostgresFact]
    public async Task ReadersAndMentionsSkipInactiveProfiles()
    {
        var (alice, bob) = (await Person("alice"), await Person("bob"));
        await Person("carol");
        var hers = await Post(alice, "Before the suspension @bob");
        await Suspend(alice.Require());
        // A new mention of her is plain text: no row, no notification.
        var post = await Post(bob, "Calling @alice and @carol");
        Assert.Equal(["carol"], await db.Mentions.Where(m => m.PostId == post.Id).Join(db.Profiles, m => m.ProfileId, p => p.Id, (m, p) => p.Handle).ToListAsync());
        Assert.DoesNotContain(await social.Notifications(alice), n => n.Kind == "mention");
        // Nobody reads a suspended author's post, and a suspended profile reads nobody's.
        var access = social.Service<Caxadia.Application.Authorization.ContentAccess>();
        Assert.Empty(await access.Readers(await db.Posts.SingleAsync(p => p.Id == hers.Id)).ToListAsync());
        Assert.DoesNotContain(await access.Readers(await db.Posts.SingleAsync(p => p.Id == post.Id)).Select(p => p.Id).ToListAsync(), id => id == alice.Require());
    }
}
