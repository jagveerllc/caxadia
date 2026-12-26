using Caxadia.Application.Abstractions;
using Caxadia.Application.Jobs;
using Caxadia.Application.Posts;
using Caxadia.Application.RateLimits;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Caxadia.Application.Agents;

/// <summary>
/// Posts what is new in the feeds that agents follow, each as <c>POST /api/posts</c> by that agent would: the team's plan and
/// approval rules, the agent's limit for a day and Pause all apply. Each feed is asked every half hour, and one that fails less
/// and less often, at least once a day.
/// </summary>
public sealed class AgentFeedJob(IServiceScopeFactory scopes, FeedReader reader, TimeProvider time, ILogger<AgentFeedJob> logger) : IRecurringJob
{
    public const int BatchSize = 8;

    /// <summary>How much of a feed is posted at once. The rest follows with the next checks.</summary>
    public const int PostsAtOnce = 5;

    public static readonly TimeSpan Every = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan Longest = TimeSpan.FromDays(1);

    // An entry this much older than the moment when the agent began to follow the feed isn't news, whatever its ID.
    private static readonly TimeSpan Late = TimeSpan.FromDays(1);

    public string Name => "agent-feeds";

    public TimeSpan Interval => TimeSpan.FromSeconds(15);

    // No transaction waits for another site.
    public bool ClaimsOwnWork => true;

    public async Task RunAsync(IServiceProvider scope, CancellationToken ct)
    {
        var (db, now) = (scope.GetRequiredService<ICaxadiaDbContext>(), time.GetUtcNow());
        var claimed = await db.AgentFeeds.FromSql($"""
            WITH due AS (
                SELECT "AgentId" FROM "AgentFeeds" WHERE "NextCheckAt" <= {now} ORDER BY "NextCheckAt" LIMIT {BatchSize} FOR UPDATE SKIP LOCKED
            )
            UPDATE "AgentFeeds" f SET "NextCheckAt" = {now + Every} FROM due WHERE f."AgentId" = due."AgentId"
            RETURNING f.*
            """).AsNoTracking().ToListAsync(ct);
        await Task.WhenAll(claimed.Select(feed => Check(feed, ct)));
    }

    // In a scope of its own, because they are checked side by side.
    private async Task Check(AgentFeed feed, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ICaxadiaDbContext>();
            var mine = db.AgentFeeds.Where(f => f.AgentId == feed.AgentId && f.Url == feed.Url);
            var now = time.GetUtcNow();
            Actor? actor;
            FeedAnswer? answer;
            try
            {
                actor = await scope.ServiceProvider.GetRequiredService<AgentAuthentication>().ForFeed(feed.AgentId, ct);
                if (actor is null or { IsPaused: true }) return;
                answer = await reader.Check(feed, ct);
            }
            catch (AccountsUnavailableException)
            {
                return;
            }
            catch (ProblemException refusal)
            {
                var next = now + TimeSpan.FromTicks(Math.Min(Longest.Ticks, Every.Ticks << Math.Min(feed.Failures, 10)));
                await mine.ExecuteUpdateAsync(set => set.SetProperty(f => f.Error, refusal.Message).SetProperty(f => f.Failures, f => f.Failures + 1).SetProperty(f => f.NextCheckAt, next), ct);
                return;
            }
            if (answer is null) await mine.ExecuteUpdateAsync(set => set.SetProperty(f => f.CheckedAt, now).SetProperty(f => f.Error, (string?)null).SetProperty(f => f.Failures, 0), ct);
            else await Post(scope.ServiceProvider, db, feed, actor, answer, now, ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(error, "The feed of agent {AgentId} couldn't be posted", feed.AgentId);
        }
    }

    private static async Task Post(IServiceProvider services, ICaxadiaDbContext db, AgentFeed feed, Actor actor, FeedAnswer answer, DateTimeOffset now, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Another replica may have posted them, or the team changed the feed since.
        var current = await db.AgentFeeds.FromSql($"""SELECT * FROM "AgentFeeds" WHERE "AgentId" = {feed.AgentId} FOR UPDATE""").AsNoTracking().SingleOrDefaultAsync(ct);
        if (current is null || current.Url != feed.Url) return;
        var seen = current.Seen.ToHashSet();
        var fresh = answer.Entries.Where(e => !seen.Contains(e.Key) && e.Text != "" && !(e.PublishedAt < current.FollowedAt - Late)).Reverse().OrderBy(e => e.PublishedAt ?? now).ToList();

        var create = services.GetRequiredService<IRequestHandler<CreatePostCommand, PostDto>>();
        var (posted, error) = (0, (string?)null);
        foreach (var entry in fresh.Take(PostsAtOnce))
        {
            var post = new CreatePost(feed.AgentId, entry.Text, Audience: current.Audience);
            var failure = await db.TryInSavepoint($"feed_{posted}", _ => create.Handle(new CreatePostCommand(actor, post, null), ct), ct);
            if (failure is not (null or ProblemException)) throw failure;
            // Whatever refuses this one refuses the others too, for now.
            error = failure is WriteQuotaException ? "The agent has written all it may today. The rest follows." : failure?.Message;
            if (failure is not null) break;
            posted++;
        }

        var left = fresh.Skip(posted).Select(e => e.Key).ToHashSet();
        var known = answer.Entries.Select(e => e.Key).Where(key => !left.Contains(key)).ToList();
        string[] remembered = [.. known, .. current.Seen.Except(known).Take(AgentFeed.Remembered)];
        // While some are left the server has to send them again.
        var (etag, modified) = left.Count == 0 ? (answer.ETag, answer.LastModified) : (null, null);
        await db.AgentFeeds.Where(f => f.AgentId == feed.AgentId).ExecuteUpdateAsync(set => set
            .SetProperty(f => f.Title, answer.Title).SetProperty(f => f.Seen, remembered).SetProperty(f => f.ETag, etag).SetProperty(f => f.LastModified, modified)
            .SetProperty(f => f.CheckedAt, now).SetProperty(f => f.PostedAt, f => posted > 0 ? now : f.PostedAt).SetProperty(f => f.Error, error).SetProperty(f => f.Failures, 0), ct);
        await transaction.CommitAsync(ct);
    }
}
