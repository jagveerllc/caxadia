using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Caxadia.Tests.Accounts;

// What a plan decides: publishing as a team, articles and the paid badge. A plan is checked after the access checks, so
// nobody learns from a 402 that something exists.
public sealed class PlanGateTests : AccountsTest
{
    private static async Task<JsonElement> Badge(HttpClient viewer, string handle) =>
        (await viewer.GetFromJsonAsync<JsonElement>($"/api/profiles/{handle}/details")).GetProperty("profile").GetProperty("paidBadge");

    private static async Task<string> Handle(HttpClient human) => (await Me(human)).GetProperty("handle").GetString()!;

    private static object Article(string authorId, string status = "published") => new { authorId, kind = "article", title = "Long", body = "Form", status };

    private static async Task AssertNotIncluded(HttpResponseMessage response, string feature)
    {
        await AssertProblem(response, HttpStatusCode.PaymentRequired, "feature-not-included");
        Assert.Equal(feature, (await Json(response)).GetProperty("feature").GetString());
    }

    [PostgresFact]
    public async Task PublishingAsATeam_NeedsItInThePlan_AfterTheAccessChecks()
    {
        using var app = App();
        var ada = Person(app, "ada", Personal(), Team("member", plan: FreePlan));
        var teamId = await TeamId(ada);
        await AssertNotIncluded(await ada.PostAsJsonAsync("/api/posts", new { authorId = teamId, body = "As the team" }), "team_publishing");
        await AssertNotIncluded(await ada.PostAsJsonAsync("/api/posts", Article(teamId, "draft")), "team_publishing");
        await Post(ada, new { authorId = await MyId(ada), body = "As me" });

        // A reply to something that Ada can't see, a Viewer, and an outsider for whom the team doesn't exist yet.
        var carol = Person(app, "carol", Personal("carol"), Team("member", id: "ws_beta", slug: "beta", name: "Beta"));
        var hidden = await Post(carol, new { authorId = await TeamId(carol, "beta"), body = "Beta only", audience = "team" });
        Assert.Equal(HttpStatusCode.NotFound, (await ada.PostAsJsonAsync("/api/posts", new { authorId = teamId, body = "Reply", replyToId = hidden })).StatusCode);
        var bob = Person(app, "bob", Personal("bob"), Team("viewer", plan: FreePlan));
        Assert.Equal(HttpStatusCode.Forbidden, (await bob.PostAsJsonAsync("/api/posts", new { authorId = teamId, body = "No" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Person(app, "mallory").PostAsJsonAsync("/api/posts", new { authorId = teamId, body = "No" })).StatusCode);
        Assert.Equal(0, await Scalar($"SELECT count(*) FROM \"Posts\" WHERE \"AuthorId\" = '{teamId}'"));
    }

    [PostgresFact]
    public async Task AfterATeamsPlanEnds_ItsPostsCanBeUnpublishedAndDeleted_ButNotPublished()
    {
        using var app = App();
        var ada = Person(app, "ada", Personal(), Team("member"));
        var teamId = await TeamId(ada);
        var article = $"/api/posts/{await Post(ada, Article(teamId))}";
        var post = $"/api/posts/{await Post(ada, new { authorId = teamId, body = "Team post" })}";

        var lapsed = Person(app, "ada", Personal(), Team("member", v: 2, plan: FreePlan));
        await AssertNotIncluded(await lapsed.PatchAsJsonAsync(article, new { title = "Long", body = "Edited", status = "published" }), "team_publishing");
        Assert.Equal(HttpStatusCode.OK, (await lapsed.PatchAsJsonAsync(article, new { title = "Long", body = "Form", status = "draft" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await lapsed.PatchAsJsonAsync(article, new { title = "Long", body = "Edited draft" })).StatusCode);
        await AssertNotIncluded(await lapsed.PatchAsJsonAsync(article, new { title = "Long", body = "Again", status = "published" }), "team_publishing");
        Assert.Equal(HttpStatusCode.NoContent, (await lapsed.DeleteAsync(post)).StatusCode);
    }

    [PostgresFact]
    public async Task Articles_NeedThemInThePlan_UntilItsLastMoment()
    {
        using var app = App();
        var ada = Person(app, "ada");
        var adaId = await MyId(ada);
        await AssertNotIncluded(await ada.PostAsJsonAsync("/api/posts", Article(adaId)), "long_form");
        await Post(ada, Article(adaId, "draft"));

        var pro = Person(app, "ada", Personal(plan: ProPlan, v: 2, until: clock.Now.AddMinutes(5)));
        await Post(pro, Article(adaId));
        clock.Advance(TimeSpan.FromMinutes(5));
        await AssertNotIncluded(await pro.PostAsJsonAsync("/api/posts", Article(adaId)), "long_form");
    }

    // An API key's scopes don't include what the plan doesn't, so an assistant isn't even offered the tool.
    [PostgresFact]
    public async Task AKeysTools_FollowThePlan()
    {
        using var app = App();
        var ada = Owner(app);
        await using var mcp = await TestApps.ConnectMcp(app.BearerClient((await MakeKey(ada, "acme", "post")).Secret));
        Assert.Contains(await mcp.ListToolsAsync(), t => t.Name == "create_post");

        accounts.Accounts["user|ada"] = Claim(Personal(), Team("owner", v: 2, plan: FreePlan));
        TenMinutesPass(app);
        Assert.DoesNotContain(await mcp.ListToolsAsync(), t => t.Name == "create_post");
        var result = await mcp.CallToolAsync("create_post", new Dictionary<string, object?> { ["authorId"] = await TeamId(ada), ["body"] = "As the team", ["idempotencyKey"] = Guid.NewGuid().ToString() });
        Assert.True(result.IsError);
    }

    // Where a badge comes from is told only to those who may know: someone's own plan to them, a team to its members.
    [PostgresFact]
    public async Task TheBadgeComesFromAPaidPlan_AndNamesATeamOnlyToItsMembers()
    {
        using var app = App(("Instance:Visibility", "public"));
        accounts.Put(FakeAccounts.Team("ws_acme"));
        var ada = Person(app, "ada", Personal(plan: ProPlan), Team("owner"));
        var bob = Person(app, "bob", Personal("bob"), Team("member"));
        var carol = Person(app, "carol", Personal("carol"), Team("viewer"));
        var dan = Person(app, "dan");
        var anonymous = app.Client();
        var (adas, bobs, carols, dans) = (await Handle(ada), await Handle(bob), await Handle(carol), await Handle(dan));
        await Post(ada, new { authorId = await TeamId(ada), body = "Hello from Acme" });
        var (agentId, agentToken) = await Agent(ada, "scout", "post");
        await Post(app.BearerClient(agentToken), new { authorId = agentId, body = "Hello from its agent" });
        foreach (var person in new[] { ada, carol, dan }) await Post(person, new { authorId = await MyId(person), body = "Hello" });
        var post = await Post(bob, new { authorId = await MyId(bob), body = "Hello" });

        async Task Shows(HttpClient viewer, string handle, string? source, string? team = null)
        {
            var badge = await Badge(viewer, handle);
            Assert.Equal((source, team), (badge.GetProperty("source").GetString(), badge.GetProperty("team") is { ValueKind: JsonValueKind.Object } t ? t.GetProperty("handle").GetString() : null));
        }

        await Shows(ada, adas, "personal");
        await Shows(dan, adas, null);
        foreach (var member in new[] { ada, bob, carol }) await Shows(member, bobs, "team", "acme");
        foreach (var outsider in new[] { dan, anonymous }) await Shows(outsider, bobs, null);
        await Shows(carol, "scout", "team", "acme");
        await Shows(dan, "scout", null);
        await Shows(anonymous, "acme", "team");   // The team's own plan
        foreach (var handle in new[] { carols, dans }) Assert.Equal(JsonValueKind.Null, (await Badge(dan, handle)).ValueKind);   // A Viewer gets none through the team
        var author = (await dan.GetFromJsonAsync<JsonElement>($"/api/posts/{post}")).GetProperty("post").GetProperty("author");
        Assert.Equal(JsonValueKind.Null, author.GetProperty("paidBadge").GetProperty("team").ValueKind);
        Assert.DoesNotContain("acme", author.GetRawText());

        Assert.Equal(HttpStatusCode.OK, (await ada.PatchAsJsonAsync($"/api/workspaces/acme/agents/{agentId}", new { role = "Viewer" })).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await Badge(ada, "scout")).ValueKind);
    }

    [PostgresFact]
    public async Task TheBadgeEndsWithThePlanAndTheMembership_AndIsntShownThroughATeamTheViewerCantSee()
    {
        using var app = App();
        var bob = Person(app, "bob", Personal("bob"), Team("member"));
        var dan = Person(app, "dan");
        var bobs = await Handle(bob);
        var teamId = await TeamId(bob);
        async Task Shown(bool expected) => Assert.Equal(expected ? JsonValueKind.Object : JsonValueKind.Null, (await Badge(dan, bobs)).ValueKind);

        await Post(bob, new { authorId = await MyId(bob), body = "Hello from Bob" });
        await Shown(true);
        Assert.DoesNotContain("acme", (await Badge(dan, bobs)).GetRawText());
        await Post(bob, new { authorId = teamId, body = "Hello" });

        Assert.Equal(HttpStatusCode.NoContent, (await dan.PutAsync("/api/profiles/acme/block", null)).StatusCode);
        await Shown(false);
        Assert.Equal(HttpStatusCode.NoContent, (await dan.DeleteAsync("/api/profiles/acme/block")).StatusCode);

        await Decide("profile", "ws_acme", true);
        await Shown(false);
        await Decide("profile", "ws_acme", false);
        await Shown(true);

        await Workspaces(Person(app, "bob", Personal("bob"), Team("member", v: 2, plan: FreePlan)));
        await Shown(false);
        await Workspaces(Person(app, "bob", Personal("bob"), Team("member", v: 3)));
        await Shown(true);
        await Workspaces(Person(app, "bob", Personal("bob")));
        await Shown(false);
    }
}
