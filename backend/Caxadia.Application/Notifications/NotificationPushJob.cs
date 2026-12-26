using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Jobs;
using Caxadia.Domain;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.Push;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Caxadia.Application.Notifications;

/// <summary>
/// Shows people the notifications of <see cref="NotificationRules.UrgentKinds"/> on their phone or computer, where they turned
/// that on, within a minute and unless they saw them in the app.
/// </summary>
public sealed class NotificationPushJob(IServiceScopeFactory scopes, TimeProvider time, ILogger<NotificationPushJob> logger) : IRecurringJob
{
    /// <summary>The setting <c>Features:push</c>.</summary>
    public const string Feature = "push";

    /// <summary>The newest of what came since the last run. The notifications page has the others.</summary>
    public const int AtOnce = 5;

    // A change that is being saved now has an earlier time than the moment it is there to be read.
    public static readonly TimeSpan Saving = TimeSpan.FromSeconds(10);

    // Older ones are no news to somebody who turned it on just now, or after the app was away.
    private static readonly TimeSpan Oldest = TimeSpan.FromMinutes(15);

    public string Name => "notification-push";

    public TimeSpan Interval => TimeSpan.FromSeconds(30);

    public async Task RunAsync(IServiceProvider scope, CancellationToken ct)
    {
        var (db, people) = (scope.GetRequiredService<ICaxadiaDbContext>(), scope.GetRequiredService<IPush>().People);
        var to = time.GetUtcNow() - Saving;
        var (from, kinds) = (to - Oldest, NotificationRules.UrgentKinds);
        var (access, suspended) = (scope.GetRequiredService<ContentAccess>(), scope.GetRequiredService<ContentAccess>().Suspended());
        var due = await access.People().AsNoTracking()
            .Where(p => people.Contains(p.Subject!) && !suspended.Any(s => s.Id == p.Id))
            .Where(p => db.Notifications.Any(n => n.RecipientId == p.Id && n.ReadAt == null && kinds.Contains(n.Kind) && n.CreatedAt > from && n.CreatedAt <= to &&
                (p.NotificationsSeenAt == null || n.CreatedAt > p.NotificationsSeenAt) && (p.NotificationsPushedAt == null || n.CreatedAt > p.NotificationsPushedAt)))
            .Select(p => new { Sub = p.Subject!, From = new[] { from, p.NotificationsSeenAt, p.NotificationsPushedAt }.Max()!.Value }).ToListAsync(ct);
        foreach (var person in due)
        {
            try
            {
                await Send(person.Sub, person.From, to, ct);
            }
            catch (AccountsUnavailableException)
            {
                return;   // The others would fail too. The next run tries again
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                logger.LogError(error, "Couldn't tell someone's devices their notifications");
            }
        }
    }

    // In a scope of its own, outside the job's transaction, so that what was sent stays sent when the next one fails.
    private async Task Send(string sub, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        if (await services.GetRequiredService<AbsentPerson>().Find(sub, ct) is not { } actor) return;
        var list = services.GetRequiredService<IRequestHandler<ListNotificationsQuery, NotificationPageDto>>();
        var page = await list.Handle(new ListNotificationsQuery(actor, Limit: AtOnce, Kinds: NotificationRules.UrgentKinds, Unread: true), ct);
        var push = services.GetRequiredService<IPush>();
        foreach (var item in page.Items.Where(n => n.CreatedAt > from && n.CreatedAt <= to).Reverse()) await push.PostAsync(sub, item, ct);
        var db = services.GetRequiredService<ICaxadiaDbContext>();
        await db.SaveChangesAsync(ct);
        // When the process stops before this, the same ones replace themselves on the screen.
        await db.Authors.Where(p => p.Id == actor.ProfileId).ExecuteUpdateAsync(s => s.SetProperty(p => p.NotificationsPushedAt, to), ct);
    }
}
