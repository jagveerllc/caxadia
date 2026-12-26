using System.Net;
using Caxadia.Application;
using Caxadia.Application.Media;
using Caxadia.Domain;
using Microsoft.Extensions.DependencyInjection;
using static Caxadia.Tests.Media.TestImages;

namespace Caxadia.Tests.Media;

// A URL signed for an agent is bound to the credential it was made through: the
// content route re-resolves exactly that credential, so revoking a leaked one ends its URLs at once, even while the agent
// holds another.
public sealed class AgentSignedUrlTests : PostgresTest
{
    // The URL carries `c`, which the route needs for an agent viewer.
    [PostgresFact]
    public async Task ASignedUrlFetchedThroughARevokedCredentialStopsWorking()
    {
        var alice = await Human("alice");
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        var agent = await social.CreateAgent(alice, team.Slug, new("research-bot", "Research bot"));
        var leaked = await social.CreateCredential(alice, team.Slug, agent.Id, new("Leaked", ["read"]));
        await social.CreateCredential(alice, team.Slug, agent.Id, new("Production", ["read"]));
        var image = await social.Send(new UploadMediaCommand(alice, Png(), "Team chart", null));
        var post = await social.CreatePost(alice, new(team.ExternalId, "Team only", Audience: "team") { MediaIds = [image.Id] }, null);

        // Whoever holds the leaked token reads the team-only post and keeps its signed image URL.
        var thief = (await social.AuthenticateAgent(leaked.Token))!;
        var url = (await social.PostDetail(thief, post.Id)).Post.Media.Single().Url;
        var q = System.Web.HttpUtility.ParseQueryString(new Uri(new Uri("http://x"), url).Query);
        Assert.Equal(leaked.Id.ToString("D"), q["c"]);
        await social.Send(new GetMediaContentQuery(image.Id, q["v"], q["e"], q["s"], q["c"]));

        // The manager revokes the leaked credential: the token is dead at once, and so is the URL fetched with it.
        await social.RevokeCredential(alice, team.Slug, agent.Id, leaked.Id);
        Assert.Null(await social.AuthenticateAgent(leaked.Token));
        var status = 200;
        try { await social.Send(new GetMediaContentQuery(image.Id, q["v"], q["e"], q["s"], q["c"])); }
        catch (RuleException e) { status = e.Status; }
        Assert.True(status == 404, $"The team-only image was still served ({status}) through a URL fetched with a revoked credential");
    }

    [PostgresFact]
    public async Task AnAgentUrlNeedsItsOwnCredentialAndAHumanUrlNone()
    {
        var alice = await Human("alice");
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        var agent = await social.CreateAgent(alice, team.Slug, new("research-bot", "Research bot"));
        var first = await social.CreateCredential(alice, team.Slug, agent.Id, new("First", ["read"]));
        var second = await social.CreateCredential(alice, team.Slug, agent.Id, new("Second", ["read"]));
        var other = await social.CreateAgent(alice, team.Slug, new("other-bot", "Other bot"));
        var otherCredential = await social.CreateCredential(alice, team.Slug, other.Id, new("Other", ["read"]));
        var image = await social.Send(new UploadMediaCommand(alice, Png(), null, null));
        await social.CreatePost(alice, new(team.ExternalId, "Team only", Audience: "team") { MediaIds = [image.Id] }, null);
        using var app = new TestApps.Oidc(connection, accounts);
        using var browser = app.Client();
        var urls = app.Services.GetRequiredService<MediaUrls>();
        var expires = DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds();
        var (v, c) = (agent.Id, first.Id.ToString("D"));

        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(urls.For(image.Id, (await social.AuthenticateAgent(first.Token))!))).StatusCode);
        var refused = new[]
        {
            // The old format, without the credential, for an agent.
            urls.Signed(image.Id, v, expires),
            // An agent actor without a credential gets that format too.
            urls.For(image.Id, new Actor(agent.Id, null, true, new HashSet<string> { "read" })),
            // Signed through another agent's credential, or a credential that doesn't exist.
            urls.Signed(image.Id, v, otherCredential.Id.ToString("D"), expires),
            urls.Signed(image.Id, v, Guid.NewGuid().ToString("D"), expires),
            // A credential on a human's URL.
            urls.Signed(image.Id, alice.Require(), c, expires),
            // The signature of the first credential's URL with the second's id swapped in, or the credential dropped.
            Swap(urls.Signed(image.Id, v, c, expires), $"c={c}", $"c={second.Id:D}"),
            Swap(urls.Signed(image.Id, v, c, expires), $"&c={c}", ""),
            // A non-canonical credential id.
            Swap(urls.Signed(image.Id, v, c, expires), $"c={c}", $"c={c.ToUpperInvariant()}"),
        };
        foreach (var url in refused)
            Assert.True((await browser.GetAsync(url)).StatusCode == HttpStatusCode.NotFound, url);
        // Alice's own URL keeps its format and works.
        Assert.DoesNotContain("c=", urls.For(image.Id, alice));
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(urls.For(image.Id, alice))).StatusCode);
    }

    private static string Swap(string url, string from, string to) => url.Replace(from, to, StringComparison.Ordinal);
}
