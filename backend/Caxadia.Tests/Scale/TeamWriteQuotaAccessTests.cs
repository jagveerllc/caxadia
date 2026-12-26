using Caxadia.Application;
using Caxadia.Application.Posts;
using Caxadia.Application.RateLimits;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Caxadia.Tests.Scale;

// Who may spend a team's write quota. Only those who may publish as the team, and only
// writes their own quota still allows.
public sealed class TeamWriteQuotaAccessTests : Onboarding.OnboardingTest
{
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // Ten seconds into the current hour, so every write below falls in one minute window.
    private static Clock At()
    {
        var now = DateTimeOffset.UtcNow;
        return new(new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 10, TimeSpan.Zero));
    }

    private SocialHandlers With(Clock clock, params (string Key, string Value)[] settings) =>
        new(db, accounts, configuration: new ConfigurationBuilder().AddInMemoryCollection(settings.Select(s => KeyValuePair.Create($"RateLimits:{s.Key}", (string?)s.Value))).Build(), time: clock);

    private static async Task<int> Attempt(Func<Task> write)
    {
        try { await write(); return 200; }
        catch (WriteQuotaException) { return 429; }
        catch (RuleException error) { return error.Status; }
    }

    private Task<int> TeamCount(Guid workspaceId) =>
        db.RateCounters.Where(c => c.Key == $"team:{workspaceId}:writes").SumAsync(c => c.Count);

    [PostgresFact]
    public async Task OnlyThoseWhoMayPublishAsTheTeamSpendItsQuota()
    {
        var (alice, bob, vera, carol) = (await Person("alice"), await Person("bob"), await Person("vera"), await Person("carol"));
        var team = await Research(alice, bob, vera);
        var plan = await Post(alice, team.ProfileId, "Team-only plan", "team");
        var (_, veraToken) = await Token(vera, "post");
        var (_, bobReadOnly) = await Token(bob);
        using var h = With(At(), ("Team:WritesPerMinute", "100"), ("Actor:WritesPerMinute", "100"));

        // A Viewer's token, a member's read-only token and an outsider publishing as the team: refused, team not charged.
        Assert.Equal(403, await Attempt(() => h.CreatePost(veraToken, new CreatePost(team.ProfileId, "As the team"), null)));
        Assert.Equal(403, await Attempt(() => h.CreatePost(bobReadOnly, new CreatePost(team.ProfileId, "As the team"), null)));
        Assert.Equal(403, await Attempt(() => h.CreatePost(carol, new CreatePost(team.ProfileId, "As the team"), null)));
        // An outsider editing or deleting the team-only post: 404, and only their own bucket moves.
        Assert.Equal(404, await Attempt(() => h.EditPost(carol, plan.Id, new UpdatePost("Edited", null, "published"))));
        Assert.Equal(404, await Attempt(() => h.Send(new DeletePostCommand(carol, plan.Id))));
        Assert.Equal(0, await TeamCount(team.Workspace.Id));
        Assert.Equal(3, await db.RateCounters.Where(c => c.Key == $"actor:{carol.Require()}:writes").SumAsync(c => c.Count));
        Assert.False(await db.RateCounters.AnyAsync(c => c.Key.StartsWith("team:")));
        // A delegated token is charged to its human, never to anyone else.
        Assert.Equal(1, await db.RateCounters.Where(c => c.Key == $"actor:{bob.Require()}:writes").SumAsync(c => c.Count));
        Assert.Equal(1, await db.RateCounters.Where(c => c.Key == $"actor:{vera.Require()}:writes").SumAsync(c => c.Count));
    }

    [PostgresFact]
    public async Task A429SaysNothingAboutATeamTheActorCannotPublishAs()
    {
        var (alice, bob, vera, carol) = (await Person("alice"), await Person("bob"), await Person("vera"), await Person("carol"));
        var team = await Research(alice, bob, vera);
        using var h = With(At(), ("Team:WritesPerMinute", "1"), ("Actor:WritesPerMinute", "100"));
        await h.CreatePost(alice, new CreatePost(team.ProfileId, "Uses the team's one write"), null);
        // carol (an outsider) and vera (a Viewer) aiming at the exhausted team get the handler's 403, not the team's 429.
        Assert.Equal(403, await Attempt(() => h.CreatePost(carol, new CreatePost(team.ProfileId, "As the team"), null)));
        Assert.Equal(403, await Attempt(() => h.CreatePost(vera, new CreatePost(team.ProfileId, "As the team"), null)));
        Assert.Equal(429, await Attempt(() => h.CreatePost(bob, new CreatePost(team.ProfileId, "As the team"), null)));
    }

    // A team agent holding only a read credential can't write anything, so its refused attempts never count against the
    // team's shared bucket.
    [PostgresFact]
    public async Task AReadOnlyAgentCannotExhaustItsTeamsWriteQuota()
    {
        var (alice, bob, vera) = (await Person("alice"), await Person("bob"), await Person("vera"));
        var team = await Research(alice, bob, vera);
        var reader = (await social.AuthenticateAgent((await social.CreateCredential(alice, team.Slug, team.AgentProfile.Id, new("Reader", ["read"]))).Token))!;
        using var h = With(At(), ("Team:WritesPerMinute", "5"), ("Actor:WritesPerMinute", "100"));

        var statuses = new List<int>();
        for (var i = 0; i < 10; i++)
            statuses.Add(await Attempt(() => h.CreatePost(reader, new CreatePost(team.AgentProfile.Id, $"Attempt {i}"), null)));
        Assert.All(statuses, s => Assert.Equal(403, s));

        // Nothing was written, so the team's members still have their whole allowance.
        Assert.Equal(0, await TeamCount(team.Workspace.Id));
        Assert.Equal(200, await Attempt(() => h.CreatePost(alice, new CreatePost(team.ProfileId, "Alice publishes as the team"), null)));
    }

    // An agent already refused by its own quota doesn't charge the team on further attempts, so one agent's actor limit
    // bounds what it takes from the team.
    [PostgresFact]
    public async Task WritesRefusedByTheAgentsOwnQuotaDontSpendTheTeams()
    {
        var (alice, bob, vera) = (await Person("alice"), await Person("bob"), await Person("vera"));
        var team = await Research(alice, bob, vera);
        using var h = With(At(), ("Team:WritesPerMinute", "5"), ("Actor:WritesPerMinute", "2"));

        var statuses = new List<int>();
        for (var i = 0; i < 8; i++)
            statuses.Add(await Attempt(() => h.CreatePost(team.Agent, new CreatePost(team.AgentProfile.Id, $"Agent post {i}"), null)));
        Assert.Equal(2, statuses.Count(s => s == 200));

        // The agent got 2 writes; the team allows 5, so members publishing as the team still have 3 (2 each of their own).
        Assert.Equal(2, await TeamCount(team.Workspace.Id));
        foreach (var member in new[] { alice, alice, bob })
            Assert.Equal(200, await Attempt(() => h.CreatePost(member, new CreatePost(team.ProfileId, "Published as the team"), null)));
        var refusal = await Assert.ThrowsAsync<WriteQuotaException>(() => h.CreatePost(bob, new CreatePost(team.ProfileId, "One too many"), null));
        Assert.Equal("team", (string)refusal.Extensions["scope"]!);
    }
}
