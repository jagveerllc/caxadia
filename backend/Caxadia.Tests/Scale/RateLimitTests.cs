using System.Net;
using System.Text.Json;
using Caxadia.Application;
using Caxadia.Application.Profiles;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Posts;
using Caxadia.Application.RateLimits;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Caxadia.Tests.Scale;

// The write quotas: every bucket, 0 = off, who may spend a team's
// quota, the 429 over HTTP and the tool error over MCP, and the counters' cleanup.
public sealed class RateLimitTests : Onboarding.OnboardingTest
{
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    // Ten seconds into a minute (and an hour), so a window's end is known.
    private static Clock At()
    {
        var now = DateTimeOffset.UtcNow;
        return new(new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 10, TimeSpan.Zero));
    }

    // Handlers with these RateLimits settings and clock; the test's own `social` keeps every limit off for setting up.
    private SocialHandlers With(Clock clock, params (string Key, string Value)[] settings) =>
        new(db, accounts, configuration: new ConfigurationBuilder().AddInMemoryCollection(settings.Select(s => KeyValuePair.Create($"RateLimits:{s.Key}", (string?)s.Value))).Build(), time: clock);

    private static async Task<WriteQuotaException?> Refused(Func<Task> write)
    {
        try { await write(); return null; }
        catch (WriteQuotaException refusal) { return refusal; }
    }

    private static Task<PostDto> Publish(SocialHandlers h, Actor actor, string authorId, string body = "A post", string status = "published", string kind = "post") =>
        h.CreatePost(actor, new CreatePost(authorId, body, kind == "article" ? "Title" : null, kind, Status: status), null);

    [PostgresFact]
    public async Task AnActorsWritesPerMinuteAreLimitedUntilTheWindowEnds()
    {
        var (alice, bob) = (await Person("alice"), await Person("bob"));
        var clock = At();
        using var h = With(clock, ("Actor:WritesPerMinute", "3"));
        var first = await Publish(h, alice, alice.Require());
        await h.React(alice, first.Id, "bookmark", true);
        await h.Send(new SetMuteCommand(alice, "bob", true));
        // Any write: a post, a reaction or a mute.
        var refusal = await Refused(() => h.React(alice, first.Id, "like", true));
        Assert.NotNull(refusal);
        Assert.Equal((429, "rate-limited", TimeSpan.FromSeconds(50)), (refusal.Status, refusal.Code, refusal.RetryAfter));
        Assert.Equal((3, 60, "actor"), ((int)refusal.Extensions["limit"]!, (int)refusal.Extensions["window"]!, (string)refusal.Extensions["scope"]!));
        Assert.Contains("Try again in 50 seconds", refusal.Message);
        Assert.NotNull(await Refused(() => Publish(h, alice, alice.Require())));
        // Nothing refused was done, and others have their own quota.
        Assert.False((await social.PostDetail(alice, first.Id)).Post.Liked);
        await Publish(h, bob, bob.Require());
        // A new window, a new allowance.
        clock.Now = clock.Now.AddSeconds(50);
        await h.React(alice, first.Id, "like", true);
    }

    [PostgresFact]
    public async Task ZeroTurnsALimitOff()
    {
        var alice = await Person("alice");
        var clock = At();
        using var h = With(clock, ("Actor:WritesPerMinute", "0"), ("Actor:PostsPerHour", "0"), ("Team:WritesPerMinute", "0"), ("Team:PostsPerHour", "0"));
        for (var i = 0; i < 40; i++) await Publish(h, alice, alice.Require(), $"Post {i}");
        Assert.Equal(0, await db.RateCounters.CountAsync());
    }

    [PostgresFact]
    public async Task PostsPerHourCountOnlyWhatIsPublished()
    {
        var alice = await Person("alice");
        var clock = At();
        using var h = With(clock, ("Actor:PostsPerHour", "2"), ("Actor:WritesPerMinute", "0"));
        var post = await Publish(h, alice, alice.Require());
        await h.CreatePost(alice, new CreatePost(alice.Require(), "A reply", ReplyToId: post.Id), null);
        // A draft publishes nothing.
        var draft = await Publish(h, alice, alice.Require(), "A draft", "draft", "article");
        var refusal = await Refused(() => h.CreatePost(alice, new CreatePost(alice.Require(), "Another reply", ReplyToId: post.Id), null));
        Assert.Equal((3600, "actor"), ((int)refusal!.Extensions["window"]!, (string)refusal.Extensions["scope"]!));
        Assert.Contains("2 posts per hour", refusal.Message);
        // Writes that publish nothing still go through: a draft, a reaction, an edit of a published post.
        await Publish(h, alice, alice.Require(), "Another draft", "draft", "article");
        await h.React(alice, post.Id, "like", true);
        await h.EditPost(alice, post.Id, new UpdatePost("Edited"));
        // Making a draft published is publishing.
        Assert.NotNull(await Refused(() => h.EditPost(alice, draft.Id, new UpdatePost("A draft", "Title", "published"))));
        clock.Now = clock.Now.AddHours(1);
        Assert.Equal("published", (await h.EditPost(alice, draft.Id, new UpdatePost("A draft", "Title", "published"))).Status);
    }

    [PostgresFact]
    public async Task ATeamsAggregateCountsItsAgentsAndItsProfileButNotItsMembersOwnWrites()
    {
        var (alice, bob, vera, carol) = (await Person("alice"), await Person("bob"), await Person("vera"), await Person("carol"));
        var team = await Research(alice, bob, vera);
        var second = await social.CreateAgent(alice, team.Slug, new("second-bot", "Second bot"));
        var secondAgent = (await social.AuthenticateAgent((await social.CreateCredential(alice, team.Slug, second.Id, new("Writer", ["read", "post"]))).Token))!;
        var target = await Post(carol, "Something to react to");
        var clock = At();
        using var h = With(clock, ("Team:WritesPerMinute", "3"), ("Actor:WritesPerMinute", "0"));

        // Members' own writes aren't the team's.
        for (var i = 0; i < 5; i++) await Publish(h, alice, alice.Require(), $"Alice's own {i}");
        // An outsider can't spend the team's quota by trying to publish as it.
        for (var i = 0; i < 5; i++)
            Assert.Equal(403, (await Assert.ThrowsAsync<RuleException>(() => Publish(h, carol, team.ProfileId))).Status);
        // The team's agents, and members publishing as the team, share three writes a minute.
        await Publish(h, team.Agent, team.AgentProfile.Id);
        await Publish(h, bob, team.ProfileId);
        await h.React(secondAgent, target.Id, "like", true);
        foreach (var (actor, author) in new[] { (alice, team.ProfileId), (team.Agent, team.AgentProfile.Id), (secondAgent, second.Id), (team.Agent, team.ProfileId) })
        {
            var refusal = await Refused(() => Publish(h, actor, author));
            Assert.Equal((3, "team"), ((int)refusal!.Extensions["limit"]!, (string)refusal.Extensions["scope"]!));
            Assert.Contains("This team has reached 3 writes per minute", refusal.Message);
        }
        await Publish(h, bob, bob.Require());
        Assert.Equal(7, await db.RateCounters.Where(c => c.Key == $"team:{team.Workspace.Id}:writes").SumAsync(c => c.Count));
    }

    [PostgresFact]
    public async Task ATeamsPostsPerHourCountEveryPublisher()
    {
        var (alice, bob, vera) = (await Person("alice"), await Person("bob"), await Person("vera"));
        var team = await Research(alice, bob, vera);
        var clock = At();
        using var h = With(clock, ("Team:PostsPerHour", "2"), ("Actor:WritesPerMinute", "0"), ("Team:WritesPerMinute", "0"));
        await Publish(h, team.Agent, team.AgentProfile.Id);
        await Publish(h, alice, team.ProfileId);
        var refusal = await Refused(() => Publish(h, bob, team.ProfileId));
        Assert.Equal((2, 3600, "team"), ((int)refusal!.Extensions["limit"]!, (int)refusal.Extensions["window"]!, (string)refusal.Extensions["scope"]!));
        // The team's drafts and the members' own posts go on.
        await Publish(h, bob, team.ProfileId, "A team draft", "draft", "article");
        await Publish(h, bob, bob.Require());
    }

    [PostgresFact]
    public async Task AnApiKeySharesItsHumansQuota()
    {
        var alice = await Person("alice");
        var (_, delegated) = await Token(alice, "post");
        var clock = At();
        using var h = With(clock, ("Actor:WritesPerMinute", "3"));
        await Publish(h, alice, alice.Require());
        await Publish(h, delegated, alice.Require());
        await Publish(h, alice, alice.Require());
        Assert.NotNull(await Refused(() => Publish(h, delegated, alice.Require())));
        Assert.NotNull(await Refused(() => Publish(h, alice, alice.Require())));
    }

    // Starts a test that needs its writes within one clock minute (the windows are aligned to minutes) early in one.
    private static async Task EarlyInAMinute()
    {
        while (DateTimeOffset.UtcNow.Second >= 45) await Task.Delay(1000);
    }

    [PostgresFact]
    public async Task OverHttpARefusalIs429WithRetryAfterAndOverMcpAToolError()
    {
        using var app = App("private", ("RateLimits:Actor:WritesPerMinute", "2"));
        var (alice, aliceId, _) = await SignIn(app, "alice");
        await EarlyInAMinute();
        var (_, secret) = await MakeKey(alice, "alice", "post");
        foreach (var body in new[] { "One", "Two" })
            Assert.Equal(HttpStatusCode.Created, (await Send(alice, "POST", "/api/posts", new { authorId = aliceId, body })).StatusCode);
        var refused = await Send(alice, "POST", "/api/posts", new { authorId = aliceId, body = "Three" });
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        var retryAfter = int.Parse(refused.Headers.GetValues("Retry-After").Single());
        Assert.InRange(retryAfter, 1, 60);
        Assert.Equal("no-store", refused.Headers.CacheControl?.ToString());
        var problem = await Body(refused);
        Assert.Equal(("rate-limited", 429, 2, 60, "actor"), (problem.GetProperty("type").GetString(), problem.GetProperty("status").GetInt32(),
            problem.GetProperty("limit").GetInt32(), problem.GetProperty("window").GetInt32(), problem.GetProperty("scope").GetString()));
        // Reads go on.
        Assert.Equal(HttpStatusCode.OK, (await alice.GetAsync("/api/feed")).StatusCode);

        // MCP shares the bucket (the key is alice), and says so as a tool error.
        using var http = Bearer(app, secret);
        await using var client = await TestApps.ConnectMcp(http);
        var result = await client.CallToolAsync("create_post", new Dictionary<string, object?> { ["authorId"] = aliceId.ToString(), ["body"] = "Four", ["idempotencyKey"] = Guid.NewGuid().ToString() });
        Assert.True(result.IsError);
        Assert.Contains("You have reached 2 writes per minute. Try again in", string.Join("", result.Content.OfType<TextContentBlock>().Select(c => c.Text)));
        Assert.Equal(2, await db.Posts.CountAsync());
    }

    [PostgresFact]
    public async Task TheCleanupJobKeepsOnlyTheLastTwoHoursOfCounters()
    {
        var clock = At();
        foreach (var (key, age) in new[] { ("a", 180), ("b", 121), ("c", 119), ("d", 0) })
            db.RateCounters.Add(new RateCounter { Key = key, WindowStart = clock.Now.AddMinutes(-age), Count = 1 });
        await db.SaveChangesAsync();
        var services = new ServiceCollection().AddSingleton<ICaxadiaDbContext>(db).BuildServiceProvider();
        await new RateCounterCleanupJob(clock).RunAsync(services, default);
        Assert.Equal(["c", "d"], await db.RateCounters.AsNoTracking().OrderBy(c => c.Key).Select(c => c.Key).ToListAsync());
    }

    [Fact]
    public void SettingsRefuseNegativeAndAbsurdLimits()
    {
        var validator = new RateLimitsOptionsValidator();
        Assert.True(validator.Validate(null, new RateLimitsOptions()).Succeeded);
        var off = new RateLimitsOptions();
        off.Off();
        Assert.True(validator.Validate(null, off).Succeeded);
        var bad = new RateLimitsOptions { Actor = { WritesPerMinute = -1 }, Team = { PostsPerHour = 2_000_000 } };
        var result = validator.Validate(null, bad);
        Assert.True(result.Failed);
        Assert.Contains("RateLimits:Actor:WritesPerMinute", result.FailureMessage);
        Assert.Contains("RateLimits:Team:PostsPerHour", result.FailureMessage);
        var defaults = new RateLimitsOptions();
        Assert.Equal((30, 120, 60, 300), (defaults.Actor.WritesPerMinute, defaults.Actor.PostsPerHour, defaults.Team.WritesPerMinute, defaults.Team.PostsPerHour));
    }

    [PostgresFact]
    public void ANegativeLimitRefusesStartup()
    {
        using var app = new TestApps.Oidc(connection, accounts, "private", ("RateLimits:Actor:WritesPerMinute", "-1"));
        var failure = Assert.ThrowsAny<Exception>(() => app.Client());
        Assert.Contains("RateLimits:Actor:WritesPerMinute", failure.ToString());
    }
}
