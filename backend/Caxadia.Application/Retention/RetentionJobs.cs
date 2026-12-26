using Caxadia.Application.Abstractions;
using Caxadia.Application.Jobs;
using Caxadia.Application.Lifecycle;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Caxadia.Application.Retention;

/// <summary>
/// Erases posts, articles and Spaces deleted more than <c>Retention:DeletedContentDays</c> ago (0 keeps them), with their images,
/// revisions, mentions, reactions and notifications, and a Space with everything in it. Replies and quotes of them stay and show them as unavailable. Daily.
/// </summary>
public sealed class DeletedContentRetentionJob(IOptions<RetentionOptions> options, TimeProvider time, ILogger<DeletedContentRetentionJob> logger) : IRecurringJob
{
    public string Name => "retention-deleted-content";

    public TimeSpan Interval => TimeSpan.FromDays(1);

    public async Task RunAsync(IServiceProvider scope, CancellationToken ct)
    {
        if (RetentionOptions.Before(time.GetUtcNow(), options.Value.DeletedContentDays) is not { } cutoff) return;
        var db = scope.GetRequiredService<ICaxadiaDbContext>();
        var posts = db.Posts.Where(p => p.DeletedAt != null && p.DeletedAt < cutoff);
        var spaces = db.Spaces.Where(s => s.DeletedAt != null && s.DeletedAt < cutoff);
        var (due, dueSpaces) = (await posts.CountAsync(ct), await spaces.CountAsync(ct));
        if (due + dueSpaces == 0) return;
        var purge = scope.GetRequiredService<LifecyclePurge>();
        var done = await purge.Posts(posts, ct) && await purge.Spaces(spaces, ct);
        logger.LogInformation("Retention erased deleted posts and Spaces ({Due} and {Spaces} due{Partial})", due, dueSpaces, done ? "" : ", stopped partway at stored images");
    }
}

/// <summary>
/// Erases records past their retention, skipping settings of zero: notifications older than <c>NotificationDays</c>, audit
/// entries older than <c>AuditDays</c> and chat actions expired more than <c>ChatActionDays</c> ago. Also links whose page
/// was never read to the end, because the process stopped: they have no card and aren't tried again. Daily.
/// </summary>
public sealed class RecordsRetentionJob(IOptions<RetentionOptions> options, TimeProvider time, ILogger<RecordsRetentionJob> logger) : IRecurringJob
{
    public string Name => "retention-records";

    public TimeSpan Interval => TimeSpan.FromDays(1);

    public async Task RunAsync(IServiceProvider scope, CancellationToken ct)
    {
        var db = scope.GetRequiredService<ICaxadiaDbContext>();
        var (now, settings) = (time.GetUtcNow(), options.Value);
        if (RetentionOptions.Before(now, settings.NotificationDays) is { } notifications)
            Log("notifications", await db.Notifications.Where(n => n.CreatedAt < notifications).ExecuteDeleteAsync(ct));
        if (RetentionOptions.Before(now, settings.AuditDays) is { } audit)
            Log("audit entries", await db.Audit.Where(a => a.CreatedAt < audit).ExecuteDeleteAsync(ct));
        if (RetentionOptions.Before(now, settings.ChatActionDays) is { } chat)
            Log("chat actions", await db.ChatActions.Where(a => a.ExpiresAt < chat).ExecuteDeleteAsync(ct));
        Log("unread links", await db.PostLinks.Where(l => l.Title == null && l.StartedAt < now.AddHours(-1)).ExecuteDeleteAsync(ct));

        void Log(string what, int count)
        {
            if (count > 0) logger.LogInformation("Retention erased {Count} {What}", count, what);
        }
    }
}
