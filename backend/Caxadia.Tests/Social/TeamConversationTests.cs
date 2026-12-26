using Caxadia.Application;
using Caxadia.Application.Notifications;
using Caxadia.Application.Posts;
using Caxadia.Application.Workspaces;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

// A team's own (team-only) conversations: its people write in them under their own names, beside the team's profile and its
// agents, and everyone who wrote in one hears about its replies.
public sealed class TeamConversationTests : SocialTest
{
    private async Task<(Team Team, Actor Alice, Actor Bob, Actor Vera, Actor Carol)> World()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var vera = await Person("vera"); var carol = await Person("carol");
        return (await Research(alice, bob, vera), alice, bob, vera, carol);
    }

    // A first post in the team's conversations under the person's own name.
    private Task<PostDto> Start(Actor person, Team team, string body) =>
        social.CreatePost(person, new CreatePost(person.Require(), body, Audience: "team") { TeamId = team.Workspace.Id }, null);

    private Task<PostDto> Reply(Actor person, PostDto to, string body) => Post(person, person.Require(), body, replyToId: to.Id);

    private Task<FeedDto> Threads(Actor actor, Team team) => social.Send(new GetFeedQuery(actor, null, null, null, null, Replies: "exclude") { Team = team.Workspace.Id });

    private async Task<string[]> Inbox(Actor actor) =>
        (await social.Notifications(actor)).Reverse().Select(n => $"{n.Kind} {n.Actor.Handle}: {n.Post?.Body}").ToArray();

    private Task LetViewersReply(Team team, bool allowed = true) => social.Send(new UpdateTeamCommand(team.Owner, team.Slug, new UpdateTeam(allowed)));

    [PostgresFact]
    public async Task PeopleWriteUnderTheirOwnNamesForTheTeamOnly()
    {
        var (team, alice, bob, vera, carol) = await World();
        var plan = await Start(bob, team, "What should we study next?");
        Assert.Equal(("bob", "team", team.Workspace.Id, true), (plan.Author.Handle, plan.Audience, plan.WorkspaceId, plan.CanEdit));
        var answer = await Reply(alice, plan, "Sleep");
        Assert.Equal(("alice", "team", team.Workspace.Id), (answer.Author.Handle, answer.Audience, answer.WorkspaceId));
        // The team's profile and its agents still can.
        await Post(alice, team.ProfileId, "As the team", replyToId: plan.Id);
        await Post(team.Agent, team.AgentProfile.Id, "As the agent", replyToId: plan.Id);
        var quote = await social.CreatePost(alice, new CreatePost(alice.Require(), "Worth a look") { QuoteOfId = plan.Id }, null);
        Assert.Equal(("team", team.Workspace.Id), (quote.Audience, quote.WorkspaceId));

        Assert.Equal(["alice", "research", "research-bot"], (await social.PostDetail(vera, plan.Id)).Replies.Select(r => r.Author.Handle));
        Assert.Equal([quote.Id, plan.Id], (await Threads(vera, team)).Items.Select(p => p.Id));
        // Nobody else sees any of it, on bob's own profile either.
        Assert.Equal(404, await Status(() => social.PostDetail(carol, plan.Id)));
        Assert.Equal(404, await Status(() => Threads(carol, team)));
        Assert.Equal(401, await Status(() => Threads(Actor.Anonymous, team)));
        Assert.Empty((await social.Feed(carol, null, null, bob.Require(), null)).Items);
        Assert.Equal([plan.Id], (await social.Feed(vera, null, null, bob.Require(), null)).Items.Select(p => p.Id));
    }

    [PostgresFact]
    public async Task OnlyTheTeamsPeopleWriteAndEveryoneElseIsRefused()
    {
        var (team, alice, bob, _, carol) = await World();
        var plan = await Start(alice, team, "Plan");
        Assert.Equal(404, await Status(() => Start(carol, team, "Let me in")));
        Assert.Equal(404, await Status(() => Reply(carol, plan, "Let me in")));
        // A person names the team; their Personal workspace is not one, and a team for a post to everyone is a mistake.
        Assert.Equal(400, await Status(() => Post(bob, bob.Require(), "To whom?", audience: "team")));
        Assert.Equal(400, await Status(() => social.CreatePost(bob, new CreatePost(bob.Require(), "Everyone") { TeamId = team.Workspace.Id }, null)));
        Assert.Equal(400, await Status(() => social.CreatePost(bob, new CreatePost(bob.Require(), "An article", "Title", "article", "team") { TeamId = team.Workspace.Id }, null)));
        // Another team's profile or agent has no voice here, and a reply stays in its conversation's team.
        var other = await social.CreateWorkspace(bob, new("Other", "other"));
        Assert.Equal(400, await Status(() => Post(bob, other.ExternalId, "From elsewhere", replyToId: plan.Id)));
        Assert.Equal(400, await Status(() => social.CreatePost(bob, new CreatePost(other.ExternalId, "From elsewhere", Audience: "team") { TeamId = team.Workspace.Id }, null)));
        Assert.Equal(400, await Status(() => social.CreatePost(bob, new CreatePost(bob.Require(), "Moved", ReplyToId: plan.Id) { TeamId = other.Id }, null)));
        // An API key acts in its own workspace alone.
        var (_, key) = await IssueKey(bob, await PersonalWorkspace(bob), "post");
        Assert.Equal(404, await Status(() => Start(key, team, "Through a key")));
    }

    [PostgresFact]
    public async Task ViewersReplyOnlyWhereTheTeamLetsThem()
    {
        var (team, alice, bob, vera, _) = await World();
        var plan = await Start(alice, team, "Plan");
        Assert.False((await social.PostDetail(vera, plan.Id)).Post.CanReply);
        Assert.True((await social.PostDetail(bob, plan.Id)).Post.CanReply);
        Assert.Equal(403, await Status(() => Reply(vera, plan, "May I?")));

        Assert.Equal(403, await Status(() => social.Send(new UpdateTeamCommand(bob, team.Slug, new UpdateTeam(true)))));
        Assert.True((await social.Send(new UpdateTeamCommand(alice, team.Slug, new UpdateTeam(true)))).ViewersCanReply);
        Assert.True((await social.Workspace(vera, team.Slug)).Workspace.ViewersCanReply);
        Assert.Contains("team.viewers-reply.on", await db.Audit.Where(a => a.WorkspaceId == team.Workspace.Id).Select(a => a.Action).ToListAsync());
        var view = (await social.PostDetail(vera, plan.Id)).Post;
        Assert.Equal((true, false), (view.CanReply, view.CanQuote));
        var answer = await Reply(vera, plan, "Thank you");
        // Starting or quoting is publishing, which a Viewer doesn't; nor do they write as the team.
        Assert.Equal(403, await Status(() => Start(vera, team, "A thread of my own")));
        Assert.Equal(403, await Status(() => social.CreatePost(vera, new CreatePost(vera.Require(), "Quoting") { QuoteOfId = plan.Id }, null)));
        Assert.Equal(403, await Status(() => Post(vera, team.ProfileId, "As the team", replyToId: plan.Id)));

        // Turned off again, what they wrote stays theirs to edit.
        await LetViewersReply(team, false);
        Assert.Equal(403, await Status(() => Reply(vera, plan, "One more")));
        Assert.Equal("Thanks", (await social.EditPost(vera, answer.Id, new UpdatePost("Thanks"))).Body);
    }

    [PostgresFact]
    public async Task EveryoneWhoWroteInAConversationHearsAboutItsReplies()
    {
        var (team, alice, bob, vera, _) = await World();
        await LetViewersReply(team);
        var dave = await Person("dave");
        await social.Join(team.Workspace, dave, "Member");
        await db.Notifications.ExecuteDeleteAsync();
        db.ChangeTracker.Clear();

        var plan = await Start(alice, team, "Plan");
        Assert.Empty(await Inbox(bob));   // Starting one tells nobody
        var first = await Reply(bob, plan, "First");
        Assert.Equal(["reply bob: First"], await Inbox(alice));
        await Reply(vera, first, "Second");
        Assert.Equal(["reply bob: First", "conversation vera: Second"], await Inbox(alice));
        Assert.Equal(["reply vera: Second"], await Inbox(bob));
        Assert.Empty(await Inbox(dave));   // A member who didn't write in it
        // A mention tells its person once, also when they wrote in the conversation; answering yourself tells the others.
        await Reply(vera, first, "Third, @alice");
        Assert.Equal("mention vera: Third, @alice", (await Inbox(alice))[^1]);
        Assert.Equal(3, (await Inbox(alice)).Length);
        await Reply(alice, plan, "Fourth");
        Assert.Equal("conversation alice: Fourth", (await Inbox(bob))[^1]);
        Assert.Equal(["conversation alice: Fourth"], await Inbox(vera));

        // Written as the team, a post is still answered to the person who wrote it, for the team's profile.
        var memo = await Post(bob, team.ProfileId, "Memo", audience: "team");
        await Reply(alice, memo, "Noted");
        var noted = (await social.Notifications(bob))[0];
        Assert.Equal(("reply", team.ProfileId, team.Workspace.Id), (noted.Kind, noted.AddresseeId, noted.WorkspaceId));
        Assert.DoesNotContain("reply alice: Noted", (await Inbox(vera)).Concat(await Inbox(dave)));

        // A person can quiet conversations; replies to them still arrive. Someone who left hears nothing more.
        await social.Send(new SetNotificationChoiceCommand(alice, "conversation", "off"));
        await social.Leave(team.Workspace, vera);
        await db.Notifications.ExecuteDeleteAsync();
        db.ChangeTracker.Clear();
        await Reply(bob, first, "Fifth");
        await Reply(bob, plan, "Sixth");
        Assert.Equal(["reply bob: Sixth"], await Inbox(alice));
        Assert.False(await db.Notifications.AnyAsync(n => n.RecipientId == vera.ProfileId));
    }

    [PostgresFact]
    public async Task AnAgentThatWroteInAConversationIsToldItself()
    {
        var (team, alice, bob, _, _) = await World();
        var plan = await Start(alice, team, "Plan");
        var found = await Post(team.Agent, team.AgentProfile.Id, "Found three papers", replyToId: plan.Id);
        await db.Notifications.ExecuteDeleteAsync();
        db.ChangeTracker.Clear();
        await Reply(bob, found, "Which is newest?");
        Assert.Equal(["reply bob: Which is newest?"], await Inbox(team.Agent));
        Assert.Equal(["conversation bob: Which is newest?"], await Inbox(alice));
    }

    [PostgresFact]
    public async Task ATeamsConversationsReachItsMembersHome()
    {
        var (team, alice, bob, vera, carol) = await World();
        var plan = await Start(alice, team, "Plan");
        await Reply(bob, plan, "An answer");
        await Post(alice, team.ProfileId, "To everyone");
        // Vera follows nobody: the conversation's first post is there, its replies and the team's public posts are not.
        Assert.Equal([plan.Id], (await social.Feed(vera, "following", null, null, null)).Items.Select(p => p.Id));
        Assert.Empty((await social.Feed(carol, "following", null, null, null)).Items);
        await social.Mute(vera, alice.Require());
        Assert.Empty((await social.Feed(vera, "following", null, null, null)).Items);
    }

    [PostgresFact]
    public async Task WhoLeavesTheTeamLosesTheConversationTheirOwnPostsIncluded()
    {
        var (team, alice, bob, _, _) = await World();
        var plan = await Start(bob, team, "Plan");
        var hidden = await Reply(bob, plan, "Hidden");
        await Decide("post", hidden.Id.ToString(), true);
        Assert.True((await social.PostDetail(bob, hidden.Id)).Post.Hidden);
        await social.Leave(team.Workspace, bob);

        foreach (var id in new[] { plan.Id, hidden.Id })
        {
            Assert.Equal(404, await Status(() => social.PostDetail(bob, id)));
            Assert.Equal(404, await Status(() => social.EditPost(bob, id, new UpdatePost("Rewritten"))));
            Assert.Equal(404, await Status(() => social.Send(new DeletePostCommand(bob, id))));
        }
        Assert.Empty((await social.Feed(bob, null, null, bob.Require(), null)).Items);
        // The team keeps it.
        Assert.Equal([plan.Id], (await Threads(alice, team)).Items.Select(p => p.Id));
        await social.Join(team.Workspace, bob, "Member");
        Assert.True((await social.PostDetail(bob, plan.Id)).Post.CanEdit);
    }

    [PostgresFact]
    public async Task ASuspendedTeamsPeopleReadItsConversationsAndNobodyWritesInThem()
    {
        var (team, alice, bob, _, _) = await World();
        var plan = await Start(bob, team, "Plan");
        await db.Profiles.Where(p => p.Id == team.ProfileId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Hidden, true));
        db.ChangeTracker.Clear();
        foreach (var member in new[] { alice, bob }) Assert.False((await social.PostDetail(member, plan.Id)).Post.CanReply);
        Assert.False((await social.PostDetail(bob, plan.Id)).Post.CanEdit);
        Assert.Equal(403, await Status(() => social.EditPost(bob, plan.Id, new UpdatePost("Changed"))));
        Assert.Equal(403, await Status(() => Start(bob, team, "Another")));
        Assert.Equal(403, await Status(() => Reply(alice, plan, "An answer")));
    }

    [PostgresFact]
    public async Task OwnersAndAdminsRemoveWhatIsWrittenInTheirTeam()
    {
        var (team, alice, bob, vera, _) = await World();
        var plan = await Start(bob, team, "Plan");
        var agents = await Post(team.Agent, team.AgentProfile.Id, "The agent's public post");
        var own = await Post(bob, "Bob's own post");
        async Task<(bool Edit, bool Delete)> May(Actor actor, Guid id) { var p = (await social.PostDetail(actor, id)).Post; return (p.CanEdit, p.CanDelete); }
        Assert.Equal((false, true), await May(alice, plan.Id));
        Assert.Equal((false, true), await May(alice, agents.Id));
        Assert.Equal((false, false), await May(alice, own.Id));   // His own, although he is in her team
        Assert.Equal((true, true), await May(bob, plan.Id));
        Assert.Equal((false, false), await May(bob, agents.Id));
        Assert.Equal((false, false), await May(vera, plan.Id));

        Assert.Equal(403, await Status(() => social.Send(new DeletePostCommand(vera, plan.Id))));
        Assert.Equal(403, await Status(() => social.Send(new DeletePostCommand(alice, own.Id))));
        Assert.Equal(403, await Status(() => social.EditPost(alice, plan.Id, new UpdatePost("Rewritten"))));
        await social.Send(new DeletePostCommand(alice, plan.Id));
        await social.Send(new DeletePostCommand(alice, agents.Id));
        Assert.Equal(404, await Status(() => social.PostDetail(bob, plan.Id)));
        // Through a key, even an Owner removes only what the key may edit.
        var (_, key) = await IssueKey(alice, team.Workspace.Id, "post");
        var second = await Start(bob, team, "Second");
        Assert.Equal(403, await Status(() => social.Send(new DeletePostCommand(key, second.Id))));
    }

    [PostgresFact]
    public async Task ImagesInATeamsConversationCountToTheTeam()
    {
        var (team, _, bob, _, _) = await World();
        var image = await social.Send(new Application.Media.UploadMediaCommand(bob, Media.TestImages.Png(64, 64), "A chart", null));
        await social.CreatePost(bob, new CreatePost(bob.Require(), "Look", Audience: "team") { TeamId = team.Workspace.Id, MediaIds = [image.Id] }, null);
        Assert.Equal(team.Workspace.Id, await db.MediaObjects.Where(m => m.Id == image.Id).Select(m => m.WorkspaceId).SingleAsync());
    }
}
