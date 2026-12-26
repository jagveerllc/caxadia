using System.Text.Json;
using Caxadia.Application;
using Caxadia.Application.Agents;
using Caxadia.Application.Posts;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

// What a team's channel in Slack or Teams hears of. The shared packages' tests cover how it gets there.
public sealed class TeamChannelTests : SocialTest
{
    private static readonly string[] Everything = ["post.mention", "post.reply", "post.waiting", "conversation.started"];

    private Task Connect(Team team, params string[] events) => Connect(team.Workspace.Id, events);

    private async Task<(Team Team, Actor Alice, Actor Bob, Actor Carol)> World()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var vera = await Person("vera"); var carol = await Person("carol");
        return (await Research(alice, bob, vera), alice, bob, carol);
    }

    [PostgresFact]
    public async Task ItHearsOnceOfEachPostAboutTheTeamOrAnAgent()
    {
        var (team, alice, _, carol) = await World();
        await Connect(team, Everything);
        var ofTeam = await Post(alice, team.ProfileId, "From the team");
        var ofAgent = await Post(team.Agent, team.AgentProfile.Id, "From the agent");
        Assert.Empty(await Texts());

        var both = await Post(carol, "Ask @research or @research-bot about seals");
        var mention = Assert.Single(await Posted());
        Assert.Equal(("Carol mentioned Research.", $"{TestApps.PublicUrl}/posts/{both.Id}", "Ask @research or @research-bot about seals"),
            (mention.GetProperty("text").GetString(), mention.GetProperty("url").GetString(), mention.GetProperty("detail").GetString()));
        Assert.Equal((both.Id, "carol", "research", "research"), (mention.GetProperty("item").GetProperty("postId").GetGuid(), mention.GetProperty("item").GetProperty("author").GetString(),
            mention.GetProperty("item").GetProperty("addressee").GetString(), mention.GetProperty("item").GetProperty("team").GetString()));

        await Post(carol, carol.Require(), "Where?", replyToId: ofTeam.Id);
        await Post(carol, "Look at this", quoteOfId: ofAgent.Id);
        await social.React(carol, ofTeam.Id, "like", true);
        await Follow(carol, team.ProfileId);
        Assert.Equal(["post.mention: Carol mentioned Research.", "post.reply: Carol replied to Research’s post.", "post.reply: Carol quoted Research bot’s post."], await Texts());
        // An agent's name doesn't say whose it is.
        Assert.Equal("Research", (await Posted())[^1].GetProperty("place").GetString());

        // An edit that takes the mention out and puts it back says nothing new.
        await social.EditPost(carol, both.Id, new UpdatePost(Body: "Never mind"));
        await social.EditPost(carol, both.Id, new UpdatePost(Body: "Ask @research after all"));
        Assert.Equal(3, (await Texts()).Length);
    }

    [PostgresFact]
    public async Task WhatIsWrittenForTheTeamLeavesTheAppOnlyAsTheStartOfAConversation()
    {
        var (team, alice, bob, _) = await World();
        Task<PostDto> Start(Actor person, string body) =>
            social.CreatePost(person, new CreatePost(person.Require(), body, Audience: "team") { TeamId = team.Workspace.Id }, null);

        await Connect(team, "post.mention", "post.reply");
        await Post(alice, alice.Require(), "@research as @alice said", replyToId: (await Start(bob, "Hello @research")).Id);
        Assert.Empty(await Texts());

        await db.Database.ExecuteSqlAsync($"""UPDATE "Channels" SET "Events" = {Everything}""");
        db.ChangeTracker.Clear();
        var plan = await Start(bob, "What should @research-bot study next?");
        await Post(alice, alice.Require(), "Seals, @research-bot", replyToId: plan.Id);
        await Post(alice, team.ProfileId, "As the team", "team");
        var draft = await social.CreatePost(alice, new CreatePost(team.ProfileId, "Body", Title: "Our plan", Kind: "article", Audience: "team", Status: "draft"), null);
        Assert.Equal(["conversation.started: Bob started a conversation in Research.", "conversation.started: Research started a conversation."], await Texts());

        // An article counts when it is published, the first time.
        foreach (var status in new[] { "published", "draft", "published" })
            await social.EditPost(alice, draft.Id, new UpdatePost(null, Status: status));
        Assert.Equal("Our plan", (await Posted())[2].GetProperty("detail").GetString());
        Assert.Equal(3, (await Texts()).Length);
    }

    [PostgresFact]
    public async Task ItHearsWhatAnAgentWroteForAPersonToPublish()
    {
        var (team, alice, _, _) = await World();
        await Connect(team, Everything);
        await social.Send(new ChangeAgentCommand(alice, team.Slug, team.AgentProfile.Id, new(Approval: ApprovalRules.Always)));
        var post = await Post(team.Agent, team.AgentProfile.Id, "Fish");
        await social.EditPost(team.Agent, post.Id, new UpdatePost("Fish and squid", Status: "published"));
        await Post(team.Agent, team.AgentProfile.Id, "Only for us", "team");
        Assert.Equal(["post.waiting: Research bot wrote something that waits for approval.", "post.waiting: Research bot wrote something that waits for approval."], await Texts());
        var posted = await Posted();
        Assert.Equal(($"{TestApps.PublicUrl}/w/research/approvals", "Research", "Fish"),
            (posted[0].GetProperty("url").GetString(), posted[0].GetProperty("place").GetString(), posted[0].GetProperty("detail").GetString()));
        Assert.False(posted[1].TryGetProperty("detail", out var detail) && detail.ValueKind != JsonValueKind.Null);
    }

    [PostgresFact]
    public async Task ATeamWithoutOneIsNotHeldUp()
    {
        var (team, alice, _, carol) = await World();
        await Post(carol, "Hello @research");
        await Post(alice, team.ProfileId, "As the team", "team");
        Assert.Empty(await Texts());
        Assert.NotEmpty(await social.Notifications(alice));
    }
}
