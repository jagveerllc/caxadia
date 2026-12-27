using System.Text.Json;
using Caxadia.Application;
using Caxadia.Application.Agents;
using Caxadia.Application.Posts;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

// When an agent's own server is called. The shared packages' tests cover how the call gets there.
public sealed class AgentChannelTests : SocialTest
{
    private Actor alice = null!, bob = null!, carol = null!;
    private Team team = null!;
    private string Bot => team.AgentProfile.Id;

    private async Task World()
    {
        alice = await Person("alice"); bob = await Person("bob"); carol = await Person("carol");
        team = await Research(alice, bob, await Person("vera"));
        await Connect((await db.AgentSettings.SingleAsync(s => s.AgentId == Bot)).ChannelId, "post.mention", "post.reply", "post.approved", "post.declined");
    }

    private Task Change(ChangeAgent changes) => social.Send(new ChangeAgentCommand(alice, team.Slug, Bot, changes));

    private static string? Detail(JsonElement call) => call.TryGetProperty("detail", out var detail) ? detail.GetString() : null;

    [PostgresFact]
    public async Task ItIsCalledForWhatItWouldFindInItsNotifications()
    {
        await World();
        var own = await Post(team.Agent, Bot, "From the agent");
        await social.React(carol, own.Id, "like", true);
        await Post(carol, "Ask @research about seals");
        await Post(alice, "Nobody in particular");
        Assert.Empty(await Texts());

        var asked = await Post(carol, "Ask @research-bot about seals");
        var call = Assert.Single(await Posted());
        Assert.Equal(("post.mention", "Carol mentioned you.", $"{TestApps.PublicUrl}/posts/{asked.Id}", "Research", "Ask @research-bot about seals"),
            (call.GetProperty("event").GetString(), call.GetProperty("text").GetString(), call.GetProperty("url").GetString(), call.GetProperty("place").GetString(), Detail(call)));
        var item = call.GetProperty("item");
        Assert.Equal((asked.Id, "carol", "research-bot", "research"),
            (item.GetProperty("postId").GetGuid(), item.GetProperty("author").GetString(), item.GetProperty("addressee").GetString(), item.GetProperty("team").GetString()));

        await Post(carol, carol.Require(), "Where?", replyToId: own.Id);
        await Post(carol, "Look at this", quoteOfId: own.Id);
        await Post(team.Agent, Bot, "Here, @research-bot", replyToId: own.Id);   // Never for what it does itself
        await Change(new(Paused: true));
        await Post(carol, "Are you there, @research-bot?");
        Assert.Equal(["post.mention: Carol mentioned you.", "post.reply: Carol replied to your post.", "post.reply: Carol quoted your post."], await Texts());
    }

    [PostgresFact]
    public async Task ItIsNotCalledForWhatItsNotificationsLeaveOut()
    {
        await World();
        await social.Mute(team.Agent, carol.Require());
        await Post(carol, "Ask @research-bot about seals");
        await Post(bob, "And about squid, @research-bot");
        Assert.Equal(["Bob mentioned you."], (await social.Notifications(team.Agent)).Select(n => n.Text));
        await Suspend(Bot);
        await Post(bob, "Are you there, @research-bot?");
        Assert.Equal(["post.mention: Bob mentioned you."], await Texts());
    }

    [PostgresFact]
    public async Task WhatIsWrittenForTheTeamStaysInTheApp()
    {
        await World();
        var plan = await social.CreatePost(bob, new CreatePost(bob.Require(), "What next, @research-bot?", Audience: "team") { TeamId = team.Workspace.Id }, null);
        var answer = await Post(team.Agent, Bot, "Seals", replyToId: plan.Id);
        await Post(alice, alice.Require(), "Why seals?", replyToId: answer.Id);
        await Post(alice, alice.Require(), "Never mind", replyToId: plan.Id);   // To Bob
        Assert.Equal(["post.mention: Bob mentioned you.", "post.reply: Alice replied to your post."], await Texts());
        Assert.All(await Posted(), call => Assert.Null(Detail(call)));
    }

    [PostgresFact]
    public async Task ItHearsWhatAPersonDecided()
    {
        await World();
        await Change(new(Approval: ApprovalRules.Always));
        var (yes, no) = (await Post(team.Agent, Bot, "Fish"), await Post(team.Agent, Bot, "Squid"));
        await social.EditPost(alice, yes.Id, new UpdatePost(null, Status: "published"));
        await social.Send(new DeclinePostCommand(alice, no.Id, "Too salty"));
        Assert.Equal(["post.approved: Alice published your post.", "post.declined: Alice declined your post."], await Texts());
        Assert.Equal(["Fish", "Too salty"], (await Posted()).Select(Detail));
    }

    [PostgresFact]
    public async Task ItEndsWithItsKeys()
    {
        await World();
        await Post(carol, "Ask @research-bot about seals");
        await Change(new(Role: "Viewer"));
        await Post(carol, "Ask @research-bot about squid");
        Assert.Empty(await Texts());
        Assert.False(await db.Database.SqlQuery<Guid>($"""SELECT "OwnerId" AS "Value" FROM "Channels" """).AnyAsync());
    }
}
