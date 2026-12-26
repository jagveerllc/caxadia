using Caxadia.Application;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

// A team's voice never hides an agent: a team post an agent wrote or changed names that agent
// (PostDto.ViaAgent) for good, and the feeds keep posts people wrote (authors=humans) or the others (authors=agents).
public sealed class AgentCreditTests : SocialTest
{
    [PostgresFact]
    public async Task ATeamPostAnAgentWroteOrChangedNamesTheAgent()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var vera = await Person("vera"); var carol = await Person("carol");
        var team = await Research(alice, bob, vera);
        var bot = team.AgentProfile.Id;

        var written = await Post(team.Agent, team.ProfileId, "Written by the bot");
        Assert.Equal(team.ProfileId, written.Author.Id);
        Assert.Equal((bot, "agent"), (written.ViaAgent!.Agent!.Id, written.ViaAgent.Agent.Kind));

        // A human's team post says nothing until the agent changes it, and then keeps saying so whoever edits it next.
        var human = await Post(alice, team.ProfileId, "Written by alice");
        Assert.Null(human.ViaAgent);
        Assert.Equal(bot, (await social.EditPost(team.Agent, human.Id, new UpdatePost("Revised by the bot"))).ViaAgent!.Agent!.Id);
        Assert.Equal(bot, (await social.EditPost(alice, human.Id, new UpdatePost("Revised by alice again"))).ViaAgent!.Agent!.Id);

        // The agent's own posts carry its Agent label already; a person's own are the person's alone.
        Assert.Null((await Post(team.Agent, bot, "The bot's own")).ViaAgent);
        Assert.Null((await Post(alice, "Alice's own")).ViaAgent);

        // A reader who can't see the agent (here, who blocked it) is told only that an agent wrote it.
        await social.Relate(carol, bot, "block", true);
        var seen = (await social.PostDetail(carol, written.Id)).Post;
        Assert.NotNull(seen.ViaAgent);
        Assert.Null(seen.ViaAgent!.Agent);
    }

    [PostgresFact]
    public async Task FeedsKeepPostsPeopleWroteOrTheOthers()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var vera = await Person("vera"); var carol = await Person("carol");
        var team = await Research(alice, bob, vera);
        var bot = team.AgentProfile.Id;
        var alices = await Post(alice, "Alice's own");
        var teamHuman = await Post(bob, team.ProfileId, "The team, by bob");
        var teamAgent = await Post(team.Agent, team.ProfileId, "The team, by the bot");
        var revised = await Post(alice, team.ProfileId, "The team, by alice");
        await social.EditPost(team.Agent, revised.Id, new UpdatePost("The team, by alice and the bot"));
        var bots = await Post(team.Agent, bot, "The bot's own");
        var minute = 0;
        foreach (var post in new[] { alices, teamHuman, teamAgent, revised, bots }) await PublishedAt(post.Id, ++minute);

        async Task<Guid[]> Feed(string? feed, string? authors) =>
            (await social.Feed(carol, feed, null, null, null, authors: authors)).Items.Select(p => p.Id).ToArray();
        Assert.Equal([bots.Id, revised.Id, teamAgent.Id, teamHuman.Id, alices.Id], await Feed(null, null));
        Assert.Equal([bots.Id, revised.Id, teamAgent.Id, teamHuman.Id, alices.Id], await Feed(null, "all"));
        Assert.Equal([teamHuman.Id, alices.Id], await Feed(null, "humans"));
        Assert.Equal([bots.Id, revised.Id, teamAgent.Id], await Feed(null, "agents"));

        // Following, reposts included: a person's repost of the bot's post is the bot's writing.
        await Follow(carol, alice.Require());
        await Follow(carol, team.ProfileId);
        await Follow(carol, bot);
        var bobs = await Post(bob, "Bob's own, reposted by alice");
        await PublishedAt(bobs.Id, 0);
        await Repost(alice, bobs.Id, 10);
        await Repost(alice, bots.Id, 11);
        Assert.Equal([bots.Id, bobs.Id, revised.Id, teamAgent.Id, teamHuman.Id, alices.Id], await Feed("following", null));
        Assert.Equal([bobs.Id, teamHuman.Id, alices.Id], await Feed("following", "humans"));
        Assert.Equal([bots.Id, revised.Id, teamAgent.Id], await Feed("following", "agents"));
        var page = (await social.Feed(carol, "following", null, null, null, limit: 1, authors: "humans"));
        Assert.Equal(alice.Require(), Assert.Single(page.Items).RepostedBy!.Id);
        Assert.Equal([teamHuman.Id], (await social.Feed(carol, "following", null, null, page.NextCursor, limit: 1, authors: "humans")).Items.Select(p => p.Id));

        // Narrowed feeds (an author, a kind, a search) and bookmarks take it too.
        Assert.Equal([revised.Id, teamAgent.Id], (await social.Feed(carol, null, null, team.ProfileId, null, authors: "agents")).Items.Select(p => p.Id));
        Assert.Equal([teamHuman.Id], (await social.Feed(carol, null, "team", null, null, authors: "humans")).Items.Select(p => p.Id));

        Assert.Equal(400, await Status(() => social.Feed(carol, null, null, null, null, authors: "robots")));
    }
}
