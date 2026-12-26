using System.Net;
using System.Net.Http.Json;
using Caxadia.Application.Jobs;
using Caxadia.Application.Lifecycle;
using Caxadia.Infrastructure.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Caxadia.Tests.Accounts;

// API keys and agents work when nobody signs in, so the app asks Accounts about them: a removed member's key, an agent that
// Accounts removed or made a Viewer, and a plan that ended all stop within ten minutes. An agent takes a seat, so Accounts
// is asked before anything changes here.
public sealed class AgentsAndKeysTests : AccountsTest
{
    [PostgresFact]
    public async Task ATeamsKey_FollowsItsPersonsRole_AndStopsWhenTheyLeave()
    {
        using var app = App();
        var ada = Owner(app);
        var team = ByExternalId(await Workspaces(ada), "ws_acme");
        var workspaceId = team.GetProperty("id").GetGuid();
        var key = app.BearerClient((await MakeKey(ada, "acme", "post")).Secret);
        var selected = Assert.Single(await Workspaces(key));
        Assert.Equal((workspaceId, true), (selected.GetProperty("id").GetGuid(), selected.GetProperty("canPublish").GetBoolean()));

        accounts.Accounts["user|ada"] = Claim(Personal(), Team("viewer", v: 2));
        var post = new { authorId = team.GetProperty("externalId").GetString()!, body = "After the change", audience = "team" };
        clock.Advance(TimeSpan.FromMinutes(11));
        TenMinutesPass(app);
        Assert.Equal(HttpStatusCode.Forbidden, (await key.PostAsJsonAsync("/api/posts", post)).StatusCode);
        Assert.False(Assert.Single(await Workspaces(key)).GetProperty("canPublish").GetBoolean());

        accounts.Accounts["user|ada"] = Claim(Personal());
        clock.Advance(TimeSpan.FromMinutes(11));
        TenMinutesPass(app);
        Assert.Equal(HttpStatusCode.Unauthorized, (await key.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await McpList(key)).StatusCode);
    }

    [PostgresFact]
    public async Task MissingHiddenTeamRefusesKeysAndMembersWritingUnderTheirOwnNames()
    {
        using var app = App();
        using var ada = Owner(app);
        var teamId = ByExternalId(await Workspaces(ada), "ws_acme").GetProperty("id").GetGuid();
        using var key = app.BearerClient((await MakeKey(ada, "acme", "post")).Secret);
        Assert.Single(await Workspaces(key));

        accounts.Describe("ws_acme", profile => profile with { Hidden = true });
        await Scalar("""DELETE FROM "Profiles" WHERE "Id" = 'ws_acme'""");
        Assert.Equal(HttpStatusCode.Unauthorized, (await key.GetAsync("/api/me")).StatusCode);
        var post = new { authorId = "ws_ada", teamId, audience = "team", body = "Write under my own name" };
        Assert.Equal(HttpStatusCode.Forbidden, (await ada.PostAsJsonAsync("/api/posts", post)).StatusCode);
        Assert.Equal(1, await Scalar("""SELECT count(*) FROM "Profiles" WHERE "Id" = 'ws_acme' AND "Hidden" """));
        Assert.Equal(0, await Scalar("""SELECT count(*) FROM "Posts" """));
    }

    [PostgresFact]
    public async Task AKeyAsksOnceInTenMinutes_AndIsRefusedWhenAccountsDoesntAnswer()
    {
        using var app = App();
        var key = app.BearerClient(await PersonalKey(Owner(app)));
        Assert.Single(await Workspaces(key));
        Assert.Single(await Workspaces(key));
        Assert.Equal(1, accounts.CallCount("GET /v1/accounts/"));

        accounts.Down = true;
        Assert.Single(await Workspaces(key));
        TenMinutesPass(app);
        await AssertProblem(await key.GetAsync("/api/workspaces"), HttpStatusCode.ServiceUnavailable, "accounts-unavailable");
        accounts.Down = false;
        Assert.Single(await Workspaces(key));
    }

    [PostgresFact]
    public async Task AnAgentTakesASeatInAccounts_WhoseRefusalReachesThePerson()
    {
        using var app = App();
        var ada = Owner(app);
        var (agentId, _) = await Agent(ada);
        var remote = accounts.Workspaces["ws_acme"].Agents.Single();
        Assert.Equal((agentId, "member"), (remote.Id, remote.Role));
        Assert.Equal("scout", await Text($"SELECT \"Handle\" FROM \"Profiles\" WHERE \"Id\" = '{agentId}'"));

        var replay = await Created(await ada.PostAsJsonAsync("/api/workspaces/acme/agents", new { handle = "scout", name = "Scout" }));
        Assert.Equal(agentId, replay.GetProperty("id").GetString());
        Assert.Equal(remote.Id, Assert.Single(accounts.Workspaces["ws_acme"].Agents).Id);

        accounts.Rename(agentId, "renamed");
        var stale = await ada.PostAsJsonAsync("/api/workspaces/acme/agents", new { handle = "scout", name = "Scout" });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(remote.Id, Assert.Single(accounts.Workspaces["ws_acme"].Agents).Id);

        var second = new { handle = "second", name = "Second" };
        accounts.Refuse = ("POST /v1/workspaces/ws_acme/agents", new(409, "seat-limit", "All 5 seats are in use.",
            new Dictionary<string, string> { ["manageWorkspace"] = "https://account.example.org/workspace?ws=ws_acme" }));
        var full = await ada.PostAsJsonAsync("/api/workspaces/acme/agents", second);
        await AssertProblem(full, HttpStatusCode.Conflict, "seat-limit");
        Assert.Equal("All 5 seats are in use.", (await Json(full)).GetProperty("detail").GetString());
        Assert.Equal("https://account.example.org/workspace?ws=ws_acme", (await Json(full)).GetProperty("links").GetProperty("manageWorkspace").GetString());

        accounts.Down = true;
        await AssertProblem(await ada.PostAsJsonAsync("/api/workspaces/acme/agents", second), HttpStatusCode.ServiceUnavailable, "accounts-unavailable");
        accounts.Down = false;
        Assert.Equal(0, await Scalar("SELECT count(*) FROM \"Profiles\" WHERE \"Handle\" = 'second'"));
        await Agent(ada, "second");
    }

    [PostgresFact]
    public async Task WithoutAgentsInThePlan_NoneIsCreated_AndNoneWorks()
    {
        using var app = App();
        var ada = Owner(app);
        var agent = app.BearerClient((await Agent(ada)).Token);
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync("/api/me")).StatusCode);

        accounts.Update("ws_acme", team => team with { Revision = 2, Tier = "free", Features = [] });
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync("/api/me")).StatusCode);
        TenMinutesPass(app);
        await AssertProblem(await agent.GetAsync("/api/me"), HttpStatusCode.PaymentRequired, "feature-not-included");
        await AssertProblem(await McpList(agent), HttpStatusCode.PaymentRequired, "feature-not-included");

        var asked = accounts.CallCount("POST /v1/workspaces/ws_acme/agents");
        var refused = await ada.PostAsJsonAsync("/api/workspaces/acme/agents", new { handle = "nope", displayName = "Nope" });
        await AssertProblem(refused, HttpStatusCode.PaymentRequired, "feature-not-included");
        Assert.Equal(asked, accounts.CallCount("POST /v1/workspaces/ws_acme/agents"));

        // The plan is back, until a date.
        accounts.Update("ws_acme", team => FakeAccounts.Team("ws_acme") with { Revision = 3, Agents = team.Agents, ValidUntil = clock.Now.AddMinutes(5) });
        TenMinutesPass(app);
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync("/api/me")).StatusCode);
        clock.Advance(TimeSpan.FromMinutes(6));
        await AssertProblem(await agent.GetAsync("/api/me"), HttpStatusCode.PaymentRequired, "feature-not-included");
    }

    [PostgresFact]
    public async Task AnAgentThatAccountsRemoved_StopsWorking()
    {
        using var app = App();
        var ada = Owner(app);
        var (agentId, token) = await Agent(ada);
        var agent = app.BearerClient(token);
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync("/api/me")).StatusCode);

        // An answer without it can be from before it was added.
        accounts.RemoveAgent("ws_acme", agentId);
        await Age(agentId, TimeSpan.FromSeconds(-1));
        TenMinutesPass(app);
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync("/api/me")).StatusCode);

        await Age(agentId, TimeSpan.FromMinutes(1));
        TenMinutesPass(app);
        Assert.Equal(HttpStatusCode.Unauthorized, (await agent.GetAsync("/api/me")).StatusCode);
        Assert.Equal(0, await Scalar($"SELECT count(*) FROM \"Memberships\" WHERE \"ProfileId\" = '{agentId}'"));
        Assert.Equal(0, await Scalar($"SELECT count(*) FROM \"Credentials\" WHERE \"AgentId\" = '{agentId}' AND \"RevokedAt\" IS NULL"));
        Assert.Contains("agent.remove.accounts", (await ada.GetStringAsync("/api/workspaces/acme/activity")));
    }

    private Task Age(string agentId, TimeSpan age) => db.Database.ExecuteSqlAsync($"""UPDATE "Authors" SET "CreatedAt" = {clock.Now - age} WHERE "Id" = {agentId}""");

    [PostgresFact]
    public async Task AnAgentThatAccountsMadeAViewer_LosesItsCredentials_AndIsNeverRaisedByAnAnswer()
    {
        using var app = App();
        var ada = Owner(app);
        var (agentId, token) = await Agent(ada, "scout", "post");
        var role = $"SELECT \"Role\" FROM \"Memberships\" WHERE \"ProfileId\" = '{agentId}'";

        accounts.Update("ws_acme", team => team with { Agents = [team.Agents.Single() with { Role = "viewer" }] });
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.BearerClient(token).GetAsync("/api/me")).StatusCode);
        Assert.Equal("Viewer", await Text(role));

        accounts.Update("ws_acme", team => team with { Agents = [team.Agents.Single() with { Role = "member" }] });
        TenMinutesPass(app);
        Assert.Equal(HttpStatusCode.OK, (await ada.GetAsync("/api/workspaces/acme")).StatusCode);   // A manager opens the team
        Assert.Equal("Viewer", await Text(role));
    }

    [PostgresFact]
    public async Task ARoleChangeAndARemoval_GoToAccountsFirst()
    {
        using var app = App();
        var ada = Owner(app);
        var (agentId, token) = await Agent(ada);
        var url = $"/api/workspaces/acme/agents/{agentId}";
        var role = $"SELECT \"Role\" FROM \"Memberships\" WHERE \"ProfileId\" = '{agentId}'";

        Assert.Equal(HttpStatusCode.OK, (await ada.PatchAsJsonAsync(url, new { role = "Viewer" })).StatusCode);
        Assert.Equal("viewer", accounts.Workspaces["ws_acme"].Agents.Single().Role);
        accounts.Refuse = ("PATCH", new(409, "seat-limit"));
        await AssertProblem(await ada.PatchAsJsonAsync(url, new { role = "Member" }), HttpStatusCode.Conflict, "seat-limit");
        Assert.Equal("Viewer", await Text(role));

        accounts.Down = true;
        await AssertProblem(await ada.DeleteAsync(url), HttpStatusCode.ServiceUnavailable, "accounts-unavailable");
        accounts.Down = false;
        Assert.Equal("Viewer", await Text(role));
        Assert.Equal(HttpStatusCode.NoContent, (await ada.DeleteAsync(url)).StatusCode);
        Assert.Empty(accounts.Workspaces["ws_acme"].Agents);
        Assert.Null(await Text(role));
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.BearerClient(token).GetAsync("/api/me")).StatusCode);
    }

    [PostgresFact]
    public async Task ATeamsExport_IsMadeOnlyWhileItsPersonIsAnOwner()
    {
        using var app = App();
        Assert.Equal(HttpStatusCode.Accepted, (await Owner(app).PostAsync("/api/workspaces/acme/exports", null)).StatusCode);
        clock.Advance(TimeSpan.FromSeconds(10));
        accounts.Accounts["user|ada"] = Claim(Personal(), Team("viewer"));

        var job = app.Services.GetServices<IRecurringJob>().OfType<ExportJob>().Single();
        Assert.True(await app.Services.GetServices<IHostedService>().OfType<RecurringJobHost>().Single().TryRunAsync(job, CancellationToken.None));
        Assert.Equal("failed", await Text("""SELECT "State" FROM "Exports" """));
        Assert.Equal("Viewer", ByExternalId(await Workspaces(app.TokenClient("user|ada", Claim(Personal(), Team("owner")))), "ws_acme").GetProperty("role").GetString());
    }

    [PostgresFact]
    public async Task ATeamsExport_WaitsForAccountsForAWhile()
    {
        using var app = App();
        async Task<string?> Export(bool down)
        {
            accounts.Down = down;
            clock.Advance(TimeSpan.FromMinutes(11));
            var job = app.Services.GetServices<IRecurringJob>().OfType<ExportJob>().Single();
            Assert.True(await app.Services.GetServices<IHostedService>().OfType<RecurringJobHost>().Single().TryRunAsync(job, CancellationToken.None));
            accounts.Down = false;
            return await Text("SELECT \"State\" FROM \"Exports\" ORDER BY \"CreatedAt\" DESC LIMIT 1");
        }

        var owner = Owner(app);
        Assert.Equal(HttpStatusCode.Accepted, (await owner.PostAsync("/api/workspaces/acme/exports", null)).StatusCode);
        Assert.Equal("pending", await Export(down: true));
        Assert.Equal("ready", await Export(down: false));
        Assert.Equal(HttpStatusCode.Accepted, (await Owner(app).PostAsync("/api/workspaces/acme/exports", null)).StatusCode);
        foreach (var state in new[] { "pending", "pending", "failed" }) Assert.Equal(state, await Export(down: true));
    }
}
