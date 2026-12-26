using Caxadia.Application.Abstractions;
using Caxadia.Application.Articles;
using Caxadia.Application.Authorization;
using Caxadia.Application.Jobs;
using Caxadia.Application.Posts;
using Jagveer.Platform.Contracts.Accounts;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Caxadia.Application.RateLimits;

/// <summary>
/// Marks a command as a write that counts against the write quotas. Every command carries its
/// <see cref="Application.Actor"/>; add <c>IWriteRequest</c> beside <c>IRequest&lt;T&gt;</c> on each new command.
/// </summary>
public interface IWriteRequest
{
    Actor Actor { get; }
}

/// <summary>Charges each <see cref="IWriteRequest"/> to the write quotas before its handler runs (after validation).</summary>
public sealed class WriteQuotaBehavior<TRequest, TResponse>(WriteQuotas quotas) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        if (request is IWriteRequest write) await quotas.Charge(write, cancellationToken);
        return await next();
    }
}

/// <summary>
/// The write quotas: fixed windows counted in PostgreSQL, so every replica, and HTTP, MCP and chat
/// confirmations alike, share them.
/// <list type="bullet">
/// <item>Every write counts against its actor's profile (a delegated token's human, or an agent): <c>actor:{id}:writes</c>
/// per minute.</item>
/// <item>It counts against a team as well (<c>team:{workspaceId}:writes</c>) when the actor is one of the team's agents, or
/// acts as the team profile or one of its agents, so many agents or members can't multiply the team's allowance.</item>
/// <item>Publishing a post (a published create, or a draft made published) counts in <c>…:posts</c> per hour too.</item>
/// </list>
/// A write is counted against its actor when it is attempted, refused or not. The team is charged only when the actor may
/// publish as that profile (an agent: holds a write scope and a publishing role) and the actor's own quota still allows
/// the write, so nobody can spend a team's quota with writes they could never make, and a post's state is looked at only
/// when the actor may edit it, so a quota reveals nothing about a post the actor can't read.
/// </summary>
public sealed class WriteQuotas(ICaxadiaDbContext db, ContentAccess access, IOptions<RateLimitsOptions> options, TimeProvider time)
{
    private const int Minute = 60, Hour = 3600;

    private sealed record Bucket(string Key, int Limit, int WindowSeconds, string Scope, string What)
    {
        public DateTimeOffset WindowStart(DateTimeOffset now) =>
            DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds() / WindowSeconds * WindowSeconds);
    }

    private sealed record Counted(string Key, int Count);

    public async Task Charge(IWriteRequest request, CancellationToken ct)
    {
        var actor = request.Actor;
        // No profile, no quota: anonymous writes are refused by their handlers.
        if (actor.ProfileId is not { } self) return;
        var o = options.Value;
        var (team, publishes) = await Target(request, actor, self, ct);
        var own = new List<Bucket> { new($"actor:{self}:writes", o.Actor.WritesPerMinute, Minute, "actor", "writes") };
        var shared = new List<Bucket>();
        if (team is { } teamId) shared.Add(new($"team:{teamId}:writes", o.Team.WritesPerMinute, Minute, "team", "writes"));
        if (publishes)
        {
            own.Add(new($"actor:{self}:posts", o.Actor.PostsPerHour, Hour, "actor", "posts"));
            if (team is { } postingTeam) shared.Add(new($"team:{postingTeam}:posts", o.Team.PostsPerHour, Hour, "team", "posts"));
        }
        // The actor's own buckets first: a write its own quota refuses never spends the team's.
        var now = time.GetUtcNow();
        await Increment(own, now, ct);
        await Increment(shared, now, ct);
    }

    // Increments the buckets (0 is off) and refuses the write if any is now over its limit.
    private async Task Increment(List<Bucket> buckets, DateTimeOffset now, CancellationToken ct)
    {
        buckets.RemoveAll(b => b.Limit == 0);
        if (buckets.Count == 0) return;

        // One statement increments every bucket and returns the new counts. Rows are locked in key order, so concurrent
        // writes sharing a team counter can't deadlock.
        var keys = buckets.Select(b => b.Key).ToArray();
        var windows = buckets.Select(b => b.WindowStart(now)).ToArray();
        var counts = (await db.Database.SqlQuery<Counted>($"""
                INSERT INTO "RateCounters" ("Key", "WindowStart", "Count")
                SELECT k, w, 1 FROM unnest({keys}::text[], {windows}::timestamptz[]) AS t(k, w) ORDER BY k
                ON CONFLICT ("Key", "WindowStart") DO UPDATE SET "Count" = "RateCounters"."Count" + 1
                RETURNING "Key", "Count"
                """).ToListAsync(ct))
            .ToDictionary(c => c.Key, c => c.Count);
        var exceeded = buckets.Where(b => counts.GetValueOrDefault(b.Key) > b.Limit)
            .Select(b => (Bucket: b, RetryAfter: (int)Math.Max(1, Math.Ceiling((b.WindowStart(now).AddSeconds(b.WindowSeconds) - now).TotalSeconds))))
            .OrderByDescending(x => x.RetryAfter).ToList();
        if (exceeded.Count > 0)
        {
            var (bucket, retryAfter) = exceeded[0];
            throw new WriteQuotaException(bucket.Limit, bucket.WindowSeconds, bucket.Scope, bucket.What, retryAfter);
        }
    }

    // The team to charge besides the actor, and whether the write publishes a post.
    private async Task<(Guid? Team, bool Publishes)> Target(IWriteRequest request, Actor actor, string self, CancellationToken ct)
    {
        string? actingAs = null;
        var publishes = false;
        switch (request)
        {
            case CreatePostCommand create:
                (actingAs, publishes) = (create.Post.AuthorId, create.Post.Status == "published" || create.Post.PublishAt is not null);   // Scheduling publishes later
                break;
            case UpdatePostCommand update:
                (actingAs, publishes) = await Post(actor, update.Id, update.Changes.Status == "published" || update.Changes.PublishAt is not null, ct);
                break;
            case DeletePostCommand delete:
                actingAs = (await Post(actor, delete.Id, false, ct)).AuthorId;
                break;
            case RestoreRevisionCommand restore:
                actingAs = (await Post(actor, restore.PostId, false, ct)).AuthorId;
                break;
        }
        // An agent writes for its team (as itself unless it publishes as another profile); anyone else only when
        // publishing as the team profile or one of its agents. Either way only when the actor may publish as that
        // profile, so a read-only agent's or an outsider's refused writes never spend the team's quota.
        if ((actingAs ?? (actor.IsAgent ? self : null)) is not { } asId || asId == self && !actor.IsAgent) return (null, publishes);
        var profile = await db.Authors.Where(p => p.Id == asId).Select(p => new { p.Kind, p.WorkspaceId }).SingleOrDefaultAsync(ct);
        return (profile is { Kind: ProfileKinds.Team or ProfileKinds.Agent } && await access.CanEdit(actor, asId, ct) ? profile.WorkspaceId : null, publishes);
    }

    // An existing post's author, and whether this write publishes it (one the actor may edit that readers don't see yet, made published). A post
    // the actor can't edit counts as no post at all.
    private async Task<(string? AuthorId, bool Publishes)> Post(Actor actor, Guid id, bool toPublished, CancellationToken ct)
    {
        var post = await db.Posts.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id && p.DeletedAt == null, ct);
        if (post is null || !await access.CanEditPost(actor, post, ct)) return (null, false);
        return (post.AuthorId, toPublished && post.Status != "published");
    }
}

/// <summary>Deletes write-quota counters of windows that ended more than two hours ago.</summary>
public sealed class RateCounterCleanupJob(TimeProvider time) : IRecurringJob
{
    public static readonly TimeSpan Keep = TimeSpan.FromHours(2);

    public string Name => "rate-counter-cleanup";

    public TimeSpan Interval => TimeSpan.FromMinutes(10);

    public async Task RunAsync(IServiceProvider scope, CancellationToken ct)
    {
        var before = time.GetUtcNow() - Keep;
        await scope.GetRequiredService<ICaxadiaDbContext>().RateCounters.Where(c => c.WindowStart < before).ExecuteDeleteAsync(ct);
    }
}
