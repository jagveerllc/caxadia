using System.Net;
using System.Text.Json;
using Caxadia.Application;
using Caxadia.Application.Profiles;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Caxadia.Tests.Social;

// Mutes, which are this app's own, and what a viewer's follows and mutes add to a profile. Follows and blocks are in Accounts, and
// their commands and lists in the shared packages.
public sealed class MuteTests : SocialTest
{
    private Task<ProfilePageDto> Muted(Actor actor, string? before = null, int limit = 30) => social.Send(new ListMutedQuery(actor, before, limit));

    private static string[] Handles(ProfilePageDto page) => page.Items.Select(p => p.Handle!).ToArray();

    // Mutes a minute apart, so "newest first" doesn't depend on how fast the test runs.
    private async Task Mute(Actor actor, string handle, int minute)
    {
        await social.Send(new SetMuteCommand(actor, handle, true));
        await db.Mutes.Where(m => db.Profiles.Any(p => p.Id == m.TargetId && p.Handle == handle)).ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAt, Base.AddMinutes(minute)));
        db.ChangeTracker.Clear();
    }

    [PostgresFact]
    public async Task AMutedProfileSaysSoAndCanBeUnmutedFromTheList()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol"); await Person("dave");
        var minute = 0;
        foreach (var handle in new[] { "bob", "carol", "dave" }) await Mute(alice, handle, ++minute);
        await social.Send(new SetMuteCommand(alice, "bob", true));   // Again changes nothing.

        Assert.True((await Profile(alice, "bob")).Muted);
        Assert.False((await Profile(carol, "bob")).Muted);           // Only the muter's own view says so.
        Assert.Empty((await Muted(bob)).Items);

        var first = await Muted(alice, limit: 2);
        Assert.Equal(["dave", "carol"], Handles(first));
        Assert.All(first.Items, p => Assert.True(p.Muted));
        var second = await Muted(alice, first.NextCursor, 2);
        Assert.Equal(["bob"], Handles(second));
        Assert.Null(second.NextCursor);

        await social.Send(new SetMuteCommand(alice, "bob", false));
        Assert.Equal(["dave", "carol"], Handles(await Muted(alice)));
        Assert.False((await Profile(alice, "bob")).Muted);
    }

    // It comes back with the profile, and can be undone while it is away.
    [PostgresFact]
    public async Task AMuteOfSomeoneTheMuterCannotSeeIsNotListed()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol");
        await Mute(alice, "bob", 1);
        await Mute(alice, "carol", 2);
        await Suspend(bob.Require());
        await social.Relate(carol, alice.Require(), "block", true);
        Assert.Empty((await Muted(alice)).Items);

        await social.Send(new SetMuteCommand(alice, "carol", false));
        await social.Relate(carol, alice.Require(), "block", false);
        await Unsuspend(bob.Require());
        Assert.Equal(["bob"], Handles(await Muted(alice)));
    }

    [PostgresFact]
    public async Task MutesRefuseWhatTheyCannotTake()
    {
        var alice = await Person("alice");
        await Person("reader", onlyReads: true);
        Assert.Equal(400, await Status(() => social.Send(new SetMuteCommand(alice, "alice", true))));
        Assert.Equal(404, await Status(() => social.Send(new SetMuteCommand(alice, "nobody", true))));
        Assert.Equal(404, await Status(() => social.Send(new SetMuteCommand(alice, "reader", true))));   // has no page
        Assert.Equal(400, await Status(() => Muted(alice, limit: 0)));
        Assert.Equal(400, await Status(() => Muted(alice, limit: 101)));
        Assert.Equal(400, await Status(() => Muted(alice, before: "not-a-cursor")));
        Assert.Equal(401, await Status(() => Muted(Actor.Anonymous)));
    }

    [PostgresFact]
    public async Task AnAgentReadsFollowsOverMcpAndMutesOverHttp()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var vera = await Person("vera"); var carol = await Person("carol");
        var team = await Research(alice, bob, vera);
        var writer = await social.CreateCredential(alice, team.Slug, team.AgentProfile.Id, new("Writer", ["read", "post"]));
        await Follow(carol, team.AgentProfile.Id);

        using var app = new TestApps.Oidc(connection, accounts);
        using var http = app.BearerClient(writer.Token);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var token = timeout.Token;
        await using var mcp = await TestApps.ConnectMcp(http, token);
        static string Text(CallToolResult result) => string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text));

        var tool = Assert.Single(await mcp.ListToolsAsync(cancellationToken: token), t => t.Name == "read_follows");
        Assert.True(tool.ProtocolTool.Annotations?.ReadOnlyHint);
        Assert.Contains("untrusted", tool.Description, StringComparison.OrdinalIgnoreCase);
        var result = await mcp.CallToolAsync("read_follows", new Dictionary<string, object?> { ["handle"] = "@research-bot" }, cancellationToken: token);
        Assert.True(result.IsError != true, Text(result));
        Assert.Equal("carol", JsonDocument.Parse(Text(result)).RootElement.GetProperty("items").EnumerateArray().Single().GetProperty("handle").GetString());
        Assert.True((await mcp.CallToolAsync("read_follows", new Dictionary<string, object?> { ["handle"] = "alice", ["list"] = "muted" }, cancellationToken: token)).IsError);

        Assert.Equal(HttpStatusCode.NoContent, (await http.PutAsync("/api/profiles/carol/mute", null, token)).StatusCode);
        using var muted = await http.GetAsync("/api/me/muted", token);
        Assert.Equal("carol", JsonDocument.Parse(await muted.Content.ReadAsStringAsync(token)).RootElement.GetProperty("items").EnumerateArray().Single().GetProperty("handle").GetString());
    }
}
