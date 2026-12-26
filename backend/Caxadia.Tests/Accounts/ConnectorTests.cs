using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Caxadia.Tests.Accounts;

// An assistant that someone connected in the account center: it works as the profile of the one workspace they chose, with
// its own few tools. Checking its token and discovery are the shared packages' and tested there.
public sealed class ConnectorTests : AccountsTest
{
    private const string Token = "jgmcp_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string All = "caxadia.read caxadia.drafts caxadia.post offline_access";

    /// <summary>What the person allowed, and in which workspace.</summary>
    private void Connect(string workspace, string scope = All) => accounts.Connections[Token] = new("user|ada", workspace, scope);

    private static async Task<JsonElement> Call(McpClient mcp, string tool, params (string Key, object Value)[] args)
    {
        var result = await mcp.CallToolAsync(tool, args.ToDictionary(a => a.Key, a => (object?)a.Value));
        var text = string.Join("", result.Content.OfType<TextContentBlock>().Select(c => c.Text));
        Assert.True(result.IsError is not true, text);
        Assert.DoesNotContain(Token, text);
        Assert.DoesNotContain("/api/media", text);
        Assert.Contains("untrusted", text);
        return result.StructuredContent!.Value;
    }

    private static async Task<string> Refusal(McpClient mcp, string tool, params (string Key, object Value)[] args)
    {
        var result = await mcp.CallToolAsync(tool, args.ToDictionary(a => a.Key, a => (object?)a.Value));
        Assert.True(result.IsError);
        return Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
    }

    private static Task Denied(McpClient mcp, string tool, params (string Key, object Value)[] args) => Refusal(mcp, tool, args);

    [PostgresFact]
    public async Task AConnectionOpensOnlyItsOwnTools_AlsoForSomeoneWhoNeverOpenedTheApp()
    {
        using var app = App();
        using var assistant = app.BearerClient(Token);
        Connect(Personal());
        var ada = Person(app, "ada");   // Accounts knows her, and she has sent nothing here
        Assert.Equal(HttpStatusCode.OK, (await McpList(assistant)).StatusCode);
        await Workspaces(ada);
        Assert.Equal(HttpStatusCode.OK, (await McpList(assistant)).StatusCode);
        await AssertProblem(await assistant.GetAsync("/api/me"), HttpStatusCode.Forbidden, "insufficient-scope");
        Connect(Team("member"));   // Not a team that Ada has here
        await AssertProblem(await McpList(assistant), HttpStatusCode.Forbidden, "connection-needs-sign-in");
        accounts.Connections.Clear();
        Assert.Equal(HttpStatusCode.Unauthorized, (await McpList(assistant)).StatusCode);
    }

    [PostgresFact]
    public async Task ConnectionsAndTheWholeEndpointCanBeTurnedOff()
    {
        Connect(Personal());
        static async Task<bool> Offered(TestApps.Oidc app) =>
            (await app.Client().GetFromJsonAsync<JsonElement>("/api/config")).GetProperty("settings").GetProperty("connections").GetBoolean();

        using (var app = App()) Assert.True(await Offered(app));
        using (var app = App(("Features:connectors", "false")))
        {
            Assert.False(await Offered(app));
            var ada = Person(app, "ada");
            Assert.Equal(HttpStatusCode.OK, (await McpList(app.BearerClient(await PersonalKey(ada)))).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await McpList(app.BearerClient(Token))).StatusCode);
        }
        using (var app = App(("Features:mcp", "false")))
        {
            Assert.False(await Offered(app));
            Assert.Equal(HttpStatusCode.NotFound, (await McpList(app.BearerClient(Token))).StatusCode);
        }
    }

    [PostgresFact]
    public async Task MissingModerationProfilesAreLoadedBeforeAdmission()
    {
        using var app = App();
        using var human = Person(app, "ada", Personal(), Team("member"));
        await Workspaces(human);
        await Scalar("""DELETE FROM "Profiles" WHERE "Id" IN ('ws_ada', 'ws_acme')""");
        await Workspaces(human);
        Assert.Equal(1, await Scalar("""SELECT count(*) FROM "Profiles" WHERE "Id" = 'ws_ada'"""));
        Connect(Team("member"));
        using var assistant = app.BearerClient(Token);
        Assert.Equal(HttpStatusCode.OK, (await McpList(assistant)).StatusCode);
        Assert.Equal(1, await Scalar("""SELECT count(*) FROM "Profiles" WHERE "Id" = 'ws_acme'"""));
    }

    [PostgresFact]
    public async Task HiddenPeopleAndTeams_AreToldWhy()
    {
        using var app = App();
        await Workspaces(Person(app, "ada", Personal(), Team("member")));
        using var assistant = app.BearerClient(Token);
        Connect(Personal());
        Assert.Equal(HttpStatusCode.OK, (await McpList(assistant)).StatusCode);
        await Decide("profile", "ws_ada", true);
        await AssertProblem(await McpList(assistant), HttpStatusCode.Forbidden, "suspended");
        await Decide("profile", "ws_ada", false);
        await Decide("profile", "ws_acme", true);
        Connect(Team("member"));
        var hidden = await McpList(assistant);
        Assert.Equal(HttpStatusCode.Forbidden, hidden.StatusCode);
        Assert.Contains("A moderator hid this team", await hidden.Content.ReadAsStringAsync());
    }

    [PostgresFact]
    public async Task OnlyDelegatedTools_RealWidget_NoPrivilegeCrossover()
    {
        using var app = App();
        using var human = Person(app, "ada");
        await Workspaces(human);
        Connect(Personal());
        using var assistant = app.BearerClient(Token);
        await using var mcp = await TestApps.ConnectMcp(assistant);
        Assert.Equal(("caxadia", "Caxadia"), (mcp.ServerInfo?.Name, mcp.ServerInfo?.Title));
        // Claude shows only an icon that comes with the answer.
        Assert.StartsWith("data:image/jpeg;base64,", mcp.ServerInfo?.Icons?.First().Source);
        var tools = await mcp.ListToolsAsync();
        Assert.Equal(8, tools.Count);
        Assert.All(tools, tool =>
        {
            Assert.StartsWith("caxadia_", tool.Name);
            Assert.NotNull(tool.ProtocolTool.Title);
            Assert.NotNull(tool.ProtocolTool.Meta?["securitySchemes"]);
            Assert.NotNull(tool.ProtocolTool.Annotations?.ReadOnlyHint);
        });
        var post = tools.Single(t => t.Name == "caxadia_post").ProtocolTool;
        Assert.False(post.Annotations!.ReadOnlyHint);
        Assert.True(post.Annotations.DestructiveHint);
        Assert.True(post.Annotations.OpenWorldHint);
        var widget = post.Meta!["ui"]!["resourceUri"]!.GetValue<string>();
        Assert.Equal("ui://caxadia/network.html", widget);
        Assert.Single(await mcp.ListResourcesAsync());
        var resource = Assert.IsType<TextResourceContents>(Assert.Single((await mcp.ReadResourceAsync(widget)).Contents));
        Assert.Equal("text/html;profile=mcp-app", resource.MimeType);
        Assert.Contains("ui/notifications/tool-result", resource.Text);
        Assert.Contains(TestApps.PublicUrl, resource.Text);
        Assert.DoesNotContain("innerHTML", resource.Text);
        Assert.Equal(TestApps.PublicUrl, resource.Meta!["ui"]!["domain"]!.GetValue<string>());
        await Denied(mcp, "get_me");
        await Denied(mcp, "delete_post");
        // A refusal says which argument is wrong, so that the assistant can send the right one.
        Assert.Contains("audience: is required", await Refusal(mcp, "caxadia_post", ("body", "No audience")));
        await using var key = await TestApps.ConnectMcp(app.BearerClient(await PersonalKey(human)));
        Assert.DoesNotContain(await key.ListToolsAsync(), t => t.Name.StartsWith("caxadia_", StringComparison.Ordinal));
        Assert.Empty(await key.ListResourcesAsync());
        await Denied(key, "caxadia_context");
        Connect(Personal(), "caxadia.read");
        Assert.Equal(5, (await mcp.ListToolsAsync()).Count);
        await Denied(mcp, "caxadia_drafts");
        await Denied(mcp, "caxadia_post", ("body", "should fail"), ("audience", "instance"), ("idempotencyKey", Guid.NewGuid()));
        Assert.False((await Call(mcp, "caxadia_context")).GetProperty("canPost").GetBoolean());
        Assert.Equal(0, await Scalar("""SELECT COUNT(*) FROM "Posts" """));
        Connect(Personal(), "caxadia.read caxadia.drafts");
        await Denied(mcp, "caxadia_post", ("body", "No"), ("audience", "instance"), ("idempotencyKey", Guid.NewGuid()));
        Connect(Personal(), "caxadia.read caxadia.post");
        await Denied(mcp, "caxadia_drafts");
        await Denied(mcp, "caxadia_save_draft", ("title", "No"), ("body", "No"), ("idempotencyKey", Guid.NewGuid()));
    }

    [PostgresFact]
    public async Task SelectedIdentity_TeamBoundaries_DraftsAndSafePublishRetries()
    {
        using var app = App();
        var beta = Team("owner", "ws_beta", "beta", "Beta");
        using var human = Person(app, "ada", Personal(), Team("member"), beta);
        await Workspaces(human);
        var betaId = (await human.GetFromJsonAsync<JsonElement>("/api/profiles/beta")).GetProperty("id").GetString();
        var hidden = await Json(await human.PostAsJsonAsync("/api/posts", new { authorId = betaId, body = "Beta only", audience = "team" }));
        var hiddenId = hidden.GetProperty("id").GetGuid();
        Connect(Personal());
        using var assistant = app.BearerClient(Token);
        await using var mcp = await TestApps.ConnectMcp(assistant);
        var draft = (await Call(mcp, "caxadia_save_draft", ("title", "Research notes"), ("body", "Private ideas"),
            ("idempotencyKey", Guid.NewGuid()))).GetProperty("items")[0];
        var draftId = draft.GetProperty("id").GetGuid();
        Assert.Contains("Private ideas", (await Call(mcp, "caxadia_drafts")).GetRawText());
        Assert.Contains("Private ideas", (await Call(mcp, "caxadia_drafts", ("id", draftId))).GetRawText());
        await Denied(mcp, "caxadia_thread", ("id", draftId));
        var key = Guid.NewGuid();
        async Task<Guid> Publish() => (await Call(mcp, "caxadia_post", ("body", "One public message"), ("audience", "instance"),
            ("idempotencyKey", key))).GetProperty("items")[0].GetProperty("id").GetGuid();
        var published = await Publish();
        Assert.Equal(published, await Publish());
        await Denied(mcp, "caxadia_post", ("body", "Changed"), ("audience", "instance"), ("idempotencyKey", key));
        Connect(Team("member"));
        Assert.Equal("@acme", (await Call(mcp, "caxadia_context")).GetProperty("author").GetString());
        Assert.Empty((await Call(mcp, "caxadia_drafts")).GetProperty("items").EnumerateArray());
        await Denied(mcp, "caxadia_drafts", ("id", draftId));
        var page = (await Call(mcp, "caxadia_feed")).GetRawText();
        Assert.Contains("One public message", page);
        Assert.DoesNotContain("Beta only", page);
        Assert.DoesNotContain("beta", (await Call(mcp, "caxadia_profiles", ("query", "beta"))).GetRawText());
        await Denied(mcp, "caxadia_thread", ("id", hiddenId));
        await Denied(mcp, "caxadia_post", ("body", "Reply"), ("audience", "team"), ("replyToId", hiddenId), ("idempotencyKey", Guid.NewGuid()));
        await Denied(mcp, "caxadia_post", ("body", "Reply"), ("audience", "team"), ("replyToId", published), ("idempotencyKey", Guid.NewGuid()));
        var reply = await Call(mcp, "caxadia_post", ("body", "Team response"), ("audience", "instance"), ("replyToId", published), ("idempotencyKey", Guid.NewGuid()));
        Assert.Equal("@acme", reply.GetProperty("items")[0].GetProperty("author").GetString());
        Assert.Contains("Team response", (await Call(mcp, "caxadia_thread", ("id", published))).GetRawText());
        Assert.Empty((await Call(mcp, "caxadia_notifications")).GetProperty("items").EnumerateArray());
        Assert.Equal(4, await Scalar("""SELECT COUNT(*) FROM "Posts" """));
    }

    // Nobody has to open Caxadia again after a new role or plan: the app asks Accounts, at most once a minute.
    [PostgresFact]
    public async Task ANewRoleOrPlan_ReachesAConnectedAssistantByItself()
    {
        using var app = App();
        await Workspaces(Person(app, "ada", Personal(), Team("member")));
        Connect(Team("member"));
        await using var mcp = await TestApps.ConnectMcp(app.BearerClient(Token));
        Assert.True((await Call(mcp, "caxadia_context")).GetProperty("canPost").GetBoolean());

        foreach (var (team, tool) in new[] { (Team("viewer", v: 2), "caxadia_post"), (Team("member", v: 3, plan: FreePlan), "caxadia_save_draft") })
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            accounts.Accounts["user|ada"] = Claim(Personal(), team);
            Connect(team);
            Assert.False((await Call(mcp, "caxadia_context")).GetProperty("canPost").GetBoolean());
            await Denied(mcp, tool, ("title", "No"), ("body", "No"), ("audience", "instance"), ("idempotencyKey", Guid.NewGuid()));
        }
        Assert.Equal(0, await Scalar("""SELECT COUNT(*) FROM "Posts" """));
    }
}
