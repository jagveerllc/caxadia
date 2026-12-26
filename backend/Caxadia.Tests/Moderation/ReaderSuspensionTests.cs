using System.Net;
using Caxadia.Application;
using Caxadia.Application.Articles;
using Caxadia.Application.Profiles;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Caxadia.Tests.Moderation;

// Reader pages and the sitemap read as anonymous through ContentAccess, so they inherit suspension: a
// suspended author's article, or a suspended team's agent's, is the standard 404 and leaves the sitemap.
public sealed class ReaderSuspensionTests : PostgresTest
{
    private TestApps.Oidc App() => new(connection, accounts, "public", ("App:PublicUrl", "https://social.example.org"))
    {
        ConfigureServices = services => services.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock))
    };

    // Moved past the sitemap's few minutes of caching.
    private readonly TestClock clock = new();
    private async Task<string> FreshSitemap(HttpClient http)
    {
        clock.Advance(SitemapCache.Lifetime);
        return await http.GetStringAsync("/sitemap.xml");
    }

    private async Task SetSuspended(string profileId, bool suspended)
    {
        await db.Profiles.Where(p => p.Id == profileId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Hidden, suspended));
        db.ChangeTracker.Clear();
    }

    [PostgresFact]
    public async Task ASuspendedAuthorsArticleIsTheStandard404AndLeavesTheSitemap()
    {
        var alice = await Human("alice");
        await Describe(alice.Require(), card => card with { Name = "Alice" });
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        var agent = await social.CreateAgent(alice, team.Slug, new("research-bot", "Research bot"));
        var bot = (await social.AuthenticateAgent((await social.CreateCredential(alice, team.Slug, agent.Id, new("Writer", ["read", "article"]))).Token))!;
        await social.CreatePost(alice, new CreatePost(alice.Require(), "ALICESECRET body", "Alice piece", "article"), null);
        await social.CreatePost(bot, new CreatePost(agent.Id, "BOTSECRET body", "Bot piece", "article"), null);
        using var factory = App();
        using var http = factory.WithoutRedirects();
        var unknown = await (await http.GetAsync("/read/alice/no-such-article")).Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/read/alice/alice-piece")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/read/research-bot/bot-piece")).StatusCode);
        Assert.Contains("/read/research-bot/bot-piece", await http.GetStringAsync("/sitemap.xml"));

        // The author suspended; then the agent's team (suspending a team suspends its agents).
        foreach (var (suspended, path, secret) in new[] { (alice.Require(), "/read/alice/alice-piece", "ALICESECRET"), (team.ExternalId, "/read/research-bot/bot-piece", "BOTSECRET") })
        {
            await SetSuspended(suspended, true);
            var response = await http.GetAsync(path);
            var body = await response.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(unknown, body);
            Assert.DoesNotContain(secret, body);
            Assert.Contains(path, await http.GetStringAsync("/sitemap.xml"));   // cached, with a link that is already the 404
            Assert.DoesNotContain(path, await FreshSitemap(http));
            await SetSuspended(suspended, false);
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(path)).StatusCode);
            Assert.Contains(path, await FreshSitemap(http));
        }
    }
}
