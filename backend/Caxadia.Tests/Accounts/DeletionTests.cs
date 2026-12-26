using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Accounts;

// Someone deletes their account, or a team, in Accounts: it is gone here within a minute or two, for good. What a purge
// takes with it is in Lifecycle/PurgeTests.
public sealed class DeletionTests : AccountsTest
{
    private async Task RunJobs(TestApps.Oidc app)
    {
        await app.Services.RunAccountsJobs();
        clock.Advance(TimeSpan.FromMinutes(2));   // Requests from before have ended by then
        await app.Services.RunAccountsJobs();
    }

    [PostgresFact]
    public async Task ADeletedAccount_IsErased_AndItsTokensAreRefused()
    {
        using var app = App();
        var (ada, bob) = (Person(app, "ada"), Person(app, "bob"));
        await Post(ada, new { authorId = await MyId(ada), body = "Hello from Ada" });
        await Post(bob, new { authorId = await MyId(bob), body = "Hello from Bob" });

        accounts.DeleteAccount("user|ada");
        accounts.DeleteAccount("user|nobody-here");
        await RunJobs(app);

        Assert.Equal("Hello from Bob", Assert.Single(await db.Posts.Select(p => p.Body).ToListAsync()));
        await AssertProblem(await ada.GetAsync("/api/me"), HttpStatusCode.Forbidden, "account-deleted");
        Assert.Equal(["user|bob"], await db.Authors.Where(p => p.Kind == "person").Select(p => p.Subject).ToListAsync());
        Assert.Equal(HttpStatusCode.OK, (await bob.GetAsync("/api/me")).StatusCode);
    }

    [PostgresFact]
    public async Task ADeletedAccount_IsHidden_AndItsKeysStop_BeforeItIsErased()
    {
        using var app = App();
        var (ada, bob) = (Person(app, "ada"), Person(app, "bob"));
        var url = $"/api/posts/{await Post(ada, new { authorId = await MyId(ada), body = "Hello from Ada" })}";
        var profile = $"/api/profiles/{(await Me(ada)).GetProperty("handle").GetString()}";
        var key = app.BearerClient(await PersonalKey(ada));
        foreach (var path in new[] { url, profile }) Assert.Equal(HttpStatusCode.OK, (await bob.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await key.GetAsync("/api/me")).StatusCode);

        accounts.DeleteAccount("user|ada");
        await app.Services.RunAccountsJobs();

        Assert.Equal(1, await db.Authors.CountAsync(p => p.Subject == "user|ada"));
        foreach (var path in new[] { url, profile }) Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync(path)).StatusCode);
        await AssertProblem(await key.GetAsync("/api/me"), HttpStatusCode.Forbidden, "account-deleted");
    }

    // A team keeps the posts someone wrote for it and its log of who did what. Their own log goes, and what they scheduled
    // for the team stops waiting for them.
    [PostgresFact]
    public async Task ATeamKeepsWhatADeletedPersonDidForIt()
    {
        using var app = App();
        var ada = Owner(app);
        var bob = Person(app, "bob", Personal("bob"), Team("member"));
        var (adaId, teamId) = (await MyId(ada), await TeamId(ada));
        await MyId(bob);
        await PersonalKey(ada);
        var teamPost = await Post(ada, new { authorId = teamId, body = "Hello from Acme" });
        var scheduled = await Post(ada, new { authorId = teamId, kind = "article", title = "Later", body = "Soon", status = "draft", publishAt = clock.Now.AddDays(1) });
        var personal = await db.Authors.Where(p => p.Id == adaId).Select(p => p.WorkspaceId).SingleAsync();
        Assert.NotEqual(0, await db.Audit.CountAsync(a => a.WorkspaceId == personal));
        var teamLog = await db.Audit.CountAsync(a => a.WorkspaceId != personal);

        accounts.DeleteAccount("user|ada");
        await RunJobs(app);

        Assert.Equal((0, teamLog), (await db.Audit.CountAsync(a => a.WorkspaceId == personal), await db.Audit.CountAsync(a => a.WorkspaceId != personal)));
        Assert.Equal(HttpStatusCode.OK, (await bob.GetAsync($"/api/posts/{teamPost}")).StatusCode);
        var article = await db.Posts.AsNoTracking().SingleAsync(p => p.Id == Guid.Parse(scheduled));
        Assert.Equal((null, null, true), (article.ScheduledById, article.PublishAt, article.ScheduleProblem is not null));
    }

    [PostgresFact]
    public async Task ADeletedTeam_IsErasedWithEverythingItHadHere_AndAnOlderTokenDoesntBringItBack()
    {
        using var app = App();
        var ada = Owner(app);
        var bob = Person(app, "bob", Personal("bob"), Team("admin"));
        var mallory = Person(app, "mallory");
        var (teamId, workspace) = (await TeamId(ada), await db.Workspaces.Where(w => w.ProfileId == "ws_acme").Select(w => w.Id).SingleAsync());
        var agent = app.BearerClient((await Agent(ada)).Token);
        await MyId(bob);
        var url = $"/api/posts/{await Post(ada, new { authorId = teamId, body = "Hello from Acme" })}";
        Assert.Equal(HttpStatusCode.Accepted, (await ada.PostAsync("/api/workspaces/acme/exports", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await mallory.PutAsync("/api/profiles/acme/follow", null)).StatusCode);
        Assert.Single((await ada.GetFromJsonAsync<JsonElement>("/api/notifications")).GetProperty("items").EnumerateArray());

        accounts.Update("ws_acme", team => team with { Deleted = true, Revision = 2 });
        await app.Services.RunAccountsJobs();

        Assert.Equal((0, 0), (await db.Workspaces.CountAsync(w => w.Kind == "team"), await db.Authors.CountAsync(p => p.Kind != "person")));
        Assert.Equal((0, 0, 0), (await db.Memberships.CountAsync(m => m.WorkspaceId == workspace), await db.Audit.CountAsync(a => a.WorkspaceId == workspace), await db.MediaObjects.CountAsync()));
        foreach (var path in new[] { url, "/api/profiles/acme" }) Assert.Equal(HttpStatusCode.NotFound, (await mallory.GetAsync(path)).StatusCode);
        Assert.Empty((await ada.GetFromJsonAsync<JsonElement>("/api/notifications")).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.Unauthorized, (await agent.GetAsync("/api/me")).StatusCode);

        // Tokens from before the deletion still name it, also one that this server hasn't seen.
        clock.Advance(TimeSpan.FromMinutes(1));
        HaveAccounts("carol");
        foreach (var member in new[] { ada, bob, app.TokenClient("user|carol", Claim(Personal("carol"), Team("owner"))) })
        {
            Assert.Equal(await MyId(member), Assert.Single(await Workspaces(member)).GetProperty("externalId").GetString());
            Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync("/api/workspaces/acme")).StatusCode);
        }
    }

    [PostgresFact]
    public async Task ATeamThatAccountsDoesntKnow_IsNeverErased()
    {
        using var app = App();
        var ada = Owner(app);
        await Post(ada, new { authorId = await TeamId(ada), body = "Hello from Acme" });
        accounts.Workspaces.Clear();
        await app.Services.RunAccountsJobs();
        Assert.Equal(HttpStatusCode.OK, (await Person(app, "mallory").GetAsync("/api/profiles/acme")).StatusCode);
    }
}
