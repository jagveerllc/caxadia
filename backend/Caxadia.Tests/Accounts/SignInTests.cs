using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Caxadia.Application.Workspaces;
using Caxadia.Domain;

namespace Caxadia.Tests.Accounts;

// What the workspaces in someone's token do here: they are the whole truth about that person, and a team's name and plan
// follow its revision. Reading the token itself is the shared packages' and tested there.
public sealed class SignInTests : AccountsTest
{
    [PostgresFact]
    public async Task WithoutWorkspacesInTheToken_TheAccountIsntReady_AndGetsNoProfile()
    {
        using var app = App();
        HaveAccounts("ada");
        var ada = app.TokenClient("user|ada", null);
        foreach (var path in new[] { "/api/workspaces", "/api/me", "/api/feed?feed=discover" })
            await AssertProblem(await ada.GetAsync(path), HttpStatusCode.Forbidden, "account-not-ready");
        Assert.Equal(0, await Scalar("SELECT count(*) FROM \"Profiles\""));

        Assert.Single(await Workspaces(app.TokenClient("user|ada", Claim(Personal()))));
    }

    [PostgresFact]
    public async Task TheTokenIsTheWholeTruthAboutAPerson_AndNeverDeletesATeam()
    {
        using var app = App();
        var workspaces = await Workspaces(Person(app, "ada", Personal(), Team("admin")));

        Assert.Equal(["Personal", "Team"], workspaces.Select(w => w.GetProperty("kind").GetString()));
        var acme = ByExternalId(workspaces, "ws_acme");
        Assert.Equal(("acme", "Admin", true), (acme.GetProperty("slug").GetString(), acme.GetProperty("role").GetString(), acme.GetProperty("canManage").GetBoolean()));
        Assert.Equal("team", acme.GetProperty("entitlements").GetProperty("tier").GetString());
        Assert.Contains("agent_members", acme.GetProperty("entitlements").GetProperty("features").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal(3, ByExternalId(workspaces, "ws_ada").GetProperty("entitlements").GetProperty("limits").GetProperty("members").GetInt32());
        var team = await Person(app, "ada", Personal(), Team("admin")).GetFromJsonAsync<JsonElement>("/api/profiles/acme");
        Assert.Equal(("Acme", "team"), (team.GetProperty("name").GetString(), team.GetProperty("kind").GetString()));

        var viewer = ByExternalId(await Workspaces(Person(app, "ada", Personal(), Team("viewer"))), "ws_acme");
        Assert.Equal(("Viewer", false), (viewer.GetProperty("role").GetString(), viewer.GetProperty("canPublish").GetBoolean()));

        var ada = Person(app, "ada");
        Assert.Single(await Workspaces(ada));
        Assert.Equal(HttpStatusCode.NotFound, (await ada.GetAsync("/api/workspaces/acme")).StatusCode);
        Assert.Equal(1, await Scalar("SELECT count(*) FROM \"Profiles\" WHERE \"Handle\" = 'acme' AND \"Kind\" = 'team'"));

        await AssertProblem(await app.TokenClient("user|ada", "[]", clock.Now.UtcDateTime).GetAsync("/api/workspaces"), HttpStatusCode.Forbidden, "product-not-included");
    }

    [PostgresFact]
    public async Task AnOlderToken_NeverUndoesANewerOne()
    {
        using var app = App();
        using var replica = App();
        HaveAccounts("ada");
        await Workspaces(app.TokenClient("user|ada", Claim(Personal(), Team("admin"))));
        Assert.Equal(2, (await Workspaces(replica.TokenClient("user|ada", Claim(Personal()), clock.Now.UtcDateTime.AddMinutes(-4)))).Length);

        // A newer token with the workspaces that this server saw last: another server stored something else in between.
        clock.Advance(TimeSpan.FromSeconds(10));
        await Workspaces(replica.TokenClient("user|ada", Claim(Personal(), Team("viewer")), clock.Now.UtcDateTime));
        clock.Advance(TimeSpan.FromSeconds(10));
        var admin = await Workspaces(app.TokenClient("user|ada", Claim(Personal(), Team("admin")), clock.Now.UtcDateTime));
        Assert.Equal("Admin", ByExternalId(admin, "ws_acme").GetProperty("role").GetString());
    }

    [PostgresFact]
    public async Task AMembersOlderToken_NeverRollsATeamBackForEveryone()
    {
        using var app = App();
        HaveAccounts("ada", "bob", "carol");
        await Workspaces(app.TokenClient("user|ada", Claim(Personal(), Team("member", name: "Acme Inc", v: 6))));
        var bob = ByExternalId(await Workspaces(app.TokenClient("user|bob", Claim(Personal("bob"), Team("viewer", v: 5, plan: FreePlan)))), "ws_acme");
        Assert.Equal(("Acme Inc", "team"), (bob.GetProperty("name").GetString(), bob.GetProperty("entitlements").GetProperty("tier").GetString()));
        Assert.Equal("Viewer", bob.GetProperty("role").GetString());   // His own role still follows his token

        await Workspaces(app.TokenClient("user|carol", Claim(Personal("carol"), Team("member", name: "Acme Two", v: 7, plan: FreePlan))));
        Assert.Equal("Acme Two", await Text("SELECT \"Name\" FROM \"Workspaces\" WHERE \"ProfileId\" = 'ws_acme'"));
        Assert.Equal(7, await Scalar("SELECT \"Revision\" FROM \"Workspaces\" WHERE \"ProfileId\" = 'ws_acme'"));
    }

    [PostgresTheory]
    [InlineData("""{"not":"an array"}""")]
    [InlineData("""[{"id":"ws_x","slug":"xyz","name":"X","kind":"team","role":"superuser"}]""")]
    public async Task AnUnreadableToken_ChangesNothing(string workspaces)
    {
        using var app = App();
        HaveAccounts("ada");
        await Workspaces(app.TokenClient("user|ada", Claim(Personal(), Team("member"))));
        Assert.Equal(2, (await Workspaces(app.TokenClient("user|ada", workspaces))).Length);
        Assert.NotEqual(HttpStatusCode.OK, (await app.TokenClient("user|new", workspaces).GetAsync("/api/workspaces")).StatusCode);
        Assert.Equal(0, await Scalar("SELECT count(*) FROM \"Authors\" WHERE \"Subject\" = 'user|new'"));
    }

    [PostgresFact]
    public async Task ATeamWithoutThisApp_GetsNoProfile_AndOneThatLosesItKeepsIt()
    {
        using var app = App();
        HaveAccounts("ada");
        var other = Team("member", id: "ws_other", slug: "only-elsewhere", name: "Only Elsewhere", plan: """{ "chaox": { "tier": "pro", "features": [], "limits": {}, "unlimited": [] } }""");
        Assert.Single(await Workspaces(app.TokenClient("user|ada", Claim(Personal(), other))));
        Assert.Equal(0, await Scalar("SELECT count(*) FROM \"Workspaces\" WHERE \"Kind\" = 'team'"));

        await Workspaces(app.TokenClient("user|ada", Claim(Personal(), Team("member"))));
        var lost = ByExternalId(await Workspaces(app.TokenClient("user|ada", Claim(Personal(), Team("member", v: 2, plan: "{}")))), "ws_acme");
        Assert.False(lost.GetProperty("entitlements").GetProperty("included").GetBoolean());
    }
}
