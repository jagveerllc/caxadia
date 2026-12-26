using System.Net;
using System.Text;
using Caxadia.Application;
using Caxadia.Application.Agents;
using Caxadia.Application.Posts;
using Caxadia.Domain;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Caxadia.Tests.FakeWeb;

namespace Caxadia.Tests.Social;

// An agent that posts what is new in a feed. The shared packages' tests cover how a feed is read.
public sealed class AgentFeedTests : SocialTest
{
    private const string Address = "https://harbour.example/feed.xml";
    private readonly TestClock clock = new();
    private readonly FakeWeb web = new();
    private readonly List<string> entries = [];
    private ServiceProvider services = null!;
    private Team team = null!;
    private string Bot => team.AgentProfile.Id;

    private async Task World()
    {
        team = await Research(await Person("alice"), await Person("bob"), await Person("vera"));
        services = web.Services(connection, accounts, clock);
        web[Address] = Feed();
        Add("Old", "It was here before");
    }

    // The newest first, as in most feeds. It says which version it has.
    private void Add(string title, string text, string? link = null, DateTimeOffset? at = null) =>
        entries.Insert(0, $"<item><guid>{title}</guid><title>{title}</title><description>{text}</description><link>{link ?? "https://harbour.example/" + title.ToLowerInvariant()}</link><pubDate>{at ?? clock.Now:R}</pubDate></item>");

    private Func<HttpRequestMessage, Task<HttpResponseMessage>> Feed() => async request =>
    {
        var version = $"\"{entries.Count}\"";
        if (request.Headers.IfNoneMatch.ToString() == version) return new(HttpStatusCode.NotModified);
        var answer = await Answer(Encoding.UTF8.GetBytes($"<rss><channel><title>Harbour news</title>{string.Concat(entries)}</channel></rss>"), "application/rss+xml");
        answer.Headers.ETag = new(version);
        return answer;
    };

    private async Task<T> Send<T>(IRequest<T> request)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    private Task<AgentFeedDto> Save(string url = Address, string audience = "instance", Actor? actor = null) => Send(new SaveAgentFeedCommand(actor ?? team.Owner, team.Slug, Bot, new(url, audience)));
    private Task<AgentFeedDto?> Read() => Send(new GetAgentFeedQuery(team.Owner, team.Slug, Bot));

    private async Task Run(TimeSpan? later = null)
    {
        clock.Advance(later ?? AgentFeedJob.Every);
        await services.Run<AgentFeedJob>();
        db.ChangeTracker.Clear();
    }

    private Task<List<string>> Bodies(string status = "published") =>
        db.Posts.Where(p => p.AuthorId == Bot && p.Status == status).OrderBy(p => p.CreatedAt).ThenBy(p => p.PublishedAt).Select(p => p.Body).ToListAsync();

    [PostgresFact]
    public async Task ItPostsWhatComesAfterItBeganToFollow()
    {
        await World();
        web["https://harbour.example/"] = Html("""<head><link rel="stylesheet" href="x.css"><link href='/feed.xml' type="application/rss+xml" rel=alternate></head>""");
        Assert.Null(await Read());
        var saved = await Save("https://harbour.example/");   // The page that people know names its feed
        Assert.Equal((Address, "Harbour news", "instance", clock.Now, null, null), (saved.Url, saved.Title, saved.Audience, saved.CheckedAt, saved.PostedAt, saved.Error));
        await Run();
        Assert.Empty(await Bodies());

        Add("Seals", "Ask @bob &lt;b&gt;about&lt;/b&gt; them", "https://harbour.example/@bob/seals");
        Add("Long", new string('a', 600));
        Add("Archive", "Written long ago", at: clock.Now.AddDays(-3));
        await Run(TimeSpan.FromMinutes(1));
        Assert.Empty(await Bodies());   // Not yet
        await Run();
        Assert.Equal(["Seals\n\nAsk bob about them\n\nhttps://harbour.example/@bob/seals", $"Long\n\n{new string('a', 279)}…\n\nhttps://harbour.example/long"], (await Bodies()).Order().Reverse());
        Assert.Empty(await social.Notifications(team.Member));   // Nobody is mentioned
        Assert.Equal(clock.Now, (await Read())!.PostedAt);

        await Run();
        Assert.Equal(2, (await Bodies()).Count);
        Assert.Equal("agent.feed", (await social.Send(new Application.Activity.GetTeamActivityQuery(team.Owner, team.Slug))).Items.Single(i => i.Action.StartsWith("agent.f", StringComparison.Ordinal)).Action);
        Assert.Equal("team", (await Save(audience: "team")).Audience);
        Add("Ours", "Only for the team");
        await Run();
        Assert.Equal("team", (await db.Posts.SingleAsync(p => p.Body.StartsWith("Ours"))).Audience);

        await Send(new RemoveAgentFeedCommand(team.Owner, team.Slug, Bot));
        Add("Late", "Nobody follows any more");
        await Run();
        Assert.Equal(3, (await Bodies()).Count);
    }

    [PostgresFact]
    public async Task TheTeamsRulesForTheAgentApply()
    {
        await World();
        await Save();
        for (var i = 1; i <= 7; i++) Add($"N{i}", "New");
        await social.Send(new ChangeAgentCommand(team.Owner, team.Slug, Bot, new(DailyPosts: 6, Paused: true)));
        var asked = web.Asked.Count;
        await Run();
        Assert.Equal(asked, web.Asked.Count);

        await social.Send(new ChangeAgentCommand(team.Owner, team.Slug, Bot, new(Paused: false)));
        await Run();
        Assert.Equal(["N1", "N2", "N3", "N4", "N5"], (await Bodies()).Select(b => b[..2]).Order());
        await Run();
        Assert.Equal(6, (await Bodies()).Count);
        Assert.Equal("The agent has written all it may today. The rest follows.", (await Read())!.Error);

        await social.Send(new ChangeAgentCommand(team.Owner, team.Slug, Bot, new(Approval: ApprovalRules.Always)));
        await Run(TimeSpan.FromDays(1));
        Assert.StartsWith("N7", Assert.Single(await Bodies("waiting")), StringComparison.Ordinal);
        Assert.Null((await Read())!.Error);
    }

    [PostgresFact]
    public async Task AFeedThatFailsSaysWhyAndIsAskedLessOften()
    {
        await World();
        await Save();
        web[Address] = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        await Run();
        Assert.Equal("harbour.example answered 500.", (await Read())!.Error);
        await Run();
        var asked = web.Asked.Count;
        await Run();   // An hour after the second failure, not half an hour
        Assert.Equal(asked, web.Asked.Count);
        web[Address] = Feed();
        Add("Back", "Again");
        await Run();
        Assert.Null((await Read())!.Error);
        Assert.Single(await Bodies());
    }

    [PostgresFact]
    public async Task OnlyAFeedCanBeFollowedAndOnlyByAnAgentThatMayPost()
    {
        await World();
        web["https://harbour.example/page"] = Html("<head><title>No feed</title></head>");
        Assert.Equal("That address has no RSS or Atom feed.", (await Assert.ThrowsAsync<RuleException>(() => Save("https://harbour.example/page"))).Message);
        Assert.Equal("harbour.example answered 404.", (await Assert.ThrowsAsync<RuleException>(() => Save("https://harbour.example/none"))).Message);
        Assert.Equal("That address isn't on the public internet.", (await Assert.ThrowsAsync<RuleException>(() => Save("http://127.0.0.1/feed"))).Message);
        Assert.Equal((400, 400), (await Status(() => Save(" ")), await Status(() => Save(audience: "all"))));
        Assert.Equal((403, 403), (await Status(() => Save(actor: team.Member)), await Status(() => Save(actor: team.Agent))));

        await Save();
        await social.Send(new ChangeAgentCommand(team.Owner, team.Slug, Bot, new(Role: "Viewer")));
        Assert.Null(await Read());
        Assert.Equal(400, await Status(() => Save()));
    }

    [PostgresFact]
    public async Task TwoRunsAtOnceAskOnce()
    {
        await World();
        await Save();
        Add("Seals", "They are back");
        var asked = web.Asked.Count;
        clock.Advance(AgentFeedJob.Every);
        await Task.WhenAll(services.Run<AgentFeedJob>(), services.Run<AgentFeedJob>());
        Assert.Equal(asked + 1, web.Asked.Count);
        Assert.Single(await Bodies());
    }

    public override async Task DisposeAsync()
    {
        if (services is not null) await services.DisposeAsync();
        await base.DisposeAsync();
    }
}
