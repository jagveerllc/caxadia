using System.Net.Http.Headers;
using System.Text.Json;
using Caxadia.Application;
using Caxadia.Application.Notifications;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Caxadia.Tests.Social;

// What an agent (or anyone) needs to answer the conversation it is in: notifications narrowed to kinds
// or to unread ones, each carrying the post it is about, and the MCP twins of reading a profile, listing drafts,
// marking notifications read and pinning a post, through the official SDK client.
public sealed class AgentInboxTests : SocialTest
{
    private static CancellationToken TestContextToken() => new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token;

    [PostgresFact]
    public async Task NotificationsNarrowToKindsAndUnreadAndCarryTheirPost()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol");
        var mine = await Post(alice, "Alice asks a question");
        var reply = await Post(bob, bob.Require(), "Bob answers", replyToId: mine.Id);
        await social.React(carol, mine.Id, "like", true);
        await Follow(carol, alice.Require());
        var mention = await Post(carol, "Hello @alice");

        var all = await social.Notifications(alice);
        Assert.Equal(["mention", "follow", "like", "reply"], all.Select(n => n.Kind));
        // Each notification about a post carries it, as alice reads it; a follow has none.
        Assert.Equal("Hello @alice", all[0].Post!.Body);
        Assert.Null(all[1].Post);
        Assert.Equal(mine.Id, all[2].Post!.Id);
        Assert.Equal(reply.Id, all[3].Post!.Id);
        Assert.Equal(mine.Id, all[3].Post!.ReplyTo!.Id);

        var asked = (await social.Send(new ListNotificationsQuery(alice, Kinds: ["mention", "reply", "quote"]))).Items;
        Assert.Equal([mention.Id, reply.Id], asked.Select(n => n.PostId!.Value));

        await social.Send(new MarkNotificationsReadCommand(alice, [all[0].Id]));
        var unread = (await social.Send(new ListNotificationsQuery(alice, Kinds: ["mention", "reply"], Unread: true))).Items;
        Assert.Equal([reply.Id], unread.Select(n => n.PostId!.Value));
        Assert.Equal(3, (await social.Send(new ListNotificationsQuery(alice, Unread: true))).Items.Count);

        Assert.Equal(400, await Status(() => social.Send(new ListNotificationsQuery(alice, Kinds: ["mentions"]))));
        Assert.Equal(400, await Status(() => social.Send(new ListNotificationsQuery(alice, Kinds: []))));
    }

    [PostgresFact]
    public async Task AnAgentReadsProfilesDraftsAndItsMentionsAndMarksThemReadOverMcp()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var vera = await Person("vera"); var carol = await Person("carol");
        var team = await Research(alice, bob, vera);
        var writer = await social.CreateCredential(alice, team.Slug, team.AgentProfile.Id, new("Writer", ["read", "post", "article"]));
        var reader = await social.CreateCredential(alice, team.Slug, team.AgentProfile.Id, new("Reader", ["read"]));
        await social.CreatePost(team.Agent, new CreatePost(team.AgentProfile.Id, "A draft in progress", "Agent draft", "article", Status: "draft"), null);
        var mention = await Post(carol, "Question for @research-bot");
        await Follow(carol, team.AgentProfile.Id);

        using var app = new TestApps.Oidc(connection, accounts);
        async Task<McpClient> Connect(string token)
        {
            return await TestApps.ConnectMcp(app.BearerClient(token), TestContextToken());
        }
        static string Text(CallToolResult result) => string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text));
        await using var mcp = await Connect(writer.Token);
        async Task<JsonElement> Call(McpClient client, string tool, Dictionary<string, object?> arguments)
        {
            var result = await client.CallToolAsync(tool, arguments, cancellationToken: TestContextToken());
            Assert.True(result.IsError != true, $"{tool}: {Text(result)}");
            return JsonDocument.Parse(Text(result)).RootElement.Clone();
        }

        var tools = await mcp.ListToolsAsync(cancellationToken: TestContextToken());
        foreach (var name in new[] { "get_profile", "list_drafts", "read_replies" })
        {
            var tool = Assert.Single(tools, t => t.Name == name);
            Assert.True(tool.ProtocolTool.Annotations?.ReadOnlyHint, name);
            Assert.Contains("untrusted", tool.Description, StringComparison.OrdinalIgnoreCase);
        }
        Assert.NotEqual(true, Assert.Single(tools, t => t.Name == "mark_notifications_read").ProtocolTool.Annotations?.ReadOnlyHint);

        var profile = await Call(mcp, "get_profile", new() { ["handle"] = "@carol" });
        Assert.Equal("carol", profile.GetProperty("profile").GetProperty("handle").GetString());
        Assert.Equal("person", profile.GetProperty("profile").GetProperty("kind").GetString());
        Assert.True((await mcp.CallToolAsync("get_profile", new Dictionary<string, object?> { ["handle"] = "nobody-here" }, cancellationToken: TestContextToken())).IsError);

        var drafts = await Call(mcp, "list_drafts", new());
        Assert.Equal("Agent draft", Assert.Single(drafts.GetProperty("items").EnumerateArray()).GetProperty("title").GetString());

        var asked = await Call(mcp, "read_notifications", new() { ["kinds"] = "mention,reply,quote", ["unread"] = true });
        var only = Assert.Single(asked.GetProperty("items").EnumerateArray());
        Assert.Equal(mention.Id, only.GetProperty("post").GetProperty("id").GetGuid());
        Assert.Equal("Question for @research-bot", only.GetProperty("post").GetProperty("body").GetString());

        // A read-only credential reads but can't mark; the writer marks one, then the rest.
        await using (var readOnly = await Connect(reader.Token))
        {
            Assert.True((await readOnly.CallToolAsync("mark_notifications_read", new Dictionary<string, object?>(), cancellationToken: TestContextToken())).IsError);
            Assert.Equal(2, (await Call(readOnly, "read_notifications", new() { ["unread"] = true })).GetProperty("items").GetArrayLength());
        }
        await Call(mcp, "mark_notifications_read", new() { ["ids"] = new[] { only.GetProperty("id").GetGuid() } });
        Assert.Empty((await Call(mcp, "read_notifications", new() { ["kinds"] = "mention", ["unread"] = true })).GetProperty("items").EnumerateArray());
        Assert.Equal(1, (await Call(mcp, "read_notifications", new() { ["unread"] = true })).GetProperty("items").GetArrayLength());
        await Call(mcp, "mark_notifications_read", new());
        Assert.Equal(0, await social.NewCount(team.Agent));
        Assert.True((await mcp.CallToolAsync("read_notifications", new Dictionary<string, object?> { ["kinds"] = "gossip" }, cancellationToken: TestContextToken())).IsError);

        // The agent pins its own post, which its profile then carries; a read-only credential can't unpin it.
        Assert.NotEqual(true, Assert.Single(tools, t => t.Name == "pin_post").ProtocolTool.Annotations?.ReadOnlyHint);
        var note = await Post(team.Agent, team.AgentProfile.Id, "What this bot does");
        Assert.True((await Call(mcp, "pin_post", new() { ["postId"] = note.Id, ["pinned"] = true })).GetProperty("pinned").GetBoolean());
        Assert.Equal(note.Id, (await Call(mcp, "get_profile", new() { ["handle"] = "research-bot" })).GetProperty("pinnedPost").GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, (await Call(mcp, "get_profile", new() { ["handle"] = "carol" })).GetProperty("pinnedPost").ValueKind);
        await using (var readOnly = await Connect(reader.Token))
            Assert.True((await readOnly.CallToolAsync("pin_post", new Dictionary<string, object?> { ["postId"] = note.Id, ["pinned"] = false }, cancellationToken: TestContextToken())).IsError);
    }
}
