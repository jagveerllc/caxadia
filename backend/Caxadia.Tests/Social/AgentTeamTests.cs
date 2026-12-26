using Caxadia.Application;

namespace Caxadia.Tests.Social;

// An agent's page names the team that runs it, and a team's page lists its agents: those with a page here that the viewer may see.
public sealed class AgentTeamTests : SocialTest
{
    [PostgresFact]
    public async Task AnAgentNamesItsTeamAndTheTeamListsItsAgents()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var vera = await Person("vera"); var carol = await Person("carol");
        var team = await Research(alice, bob, vera);
        var scout = await social.CreateAgent(alice, team.Slug, new("research-scout", "Research scout"));
        await social.CreateAgent(alice, team.Slug, new("research-idle", "Research idle"));
        await Post((await social.AuthenticateAgent((await social.CreateCredential(alice, team.Slug, scout.Id, new("Post", ["read", "post"]))).Token))!, scout.Id, "From the scout");
        await Follow(carol, team.ProfileId);
        async Task<string[]> Agents(Actor viewer) => (await Details(viewer, "research")).Agents.Select(p => p.Handle!).ToArray();

        var agent = await Details(carol, "research-bot");
        Assert.Equal(("research", "team", true), (agent.Team?.Handle, agent.Team?.Kind, agent.Team?.Following));   // the team is viewed for this viewer
        Assert.Null((await Details(carol, "research")).Team);                                                       // only agents name a team
        Assert.Null((await Details(carol, "alice")).Team);

        // One that wrote nothing public has no page, except for its team.
        Assert.Equal(["research-bot", "research-scout"], await Agents(carol));
        Assert.Equal(["research-bot", "research-scout", "research-idle"], await Agents(alice));
        Assert.Empty((await Details(carol, "alice")).Agents);

        // A suspended one is gone from the list for everyone but the team.
        await Suspend(scout.Id);
        Assert.Equal(["research-bot"], await Agents(carol));
        Assert.Contains("research-scout", await Agents(alice));
    }

    [PostgresFact]
    public async Task ABlockOnATeamIsOneOnItsAgentsToo()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var vera = await Person("vera"); var carol = await Person("carol");
        var team = await Research(alice, bob, vera);
        await social.Relate(carol, team.ProfileId, "block", true);

        Assert.Equal(404, await Status(() => Details(carol, "research")));
        Assert.Equal(404, await Status(() => Details(carol, "research-bot")));
        Assert.Equal("research", (await Details(bob, "research-bot")).Team?.Handle);
    }
}
