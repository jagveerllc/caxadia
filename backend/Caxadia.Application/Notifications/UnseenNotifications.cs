using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Domain;
using Jagveer.Platform.Accounts.Client;
using Jagveer.Platform.Contracts.Notifications;
using Jagveer.Platform.Runtime.Email;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Notifications;

/// <summary>What the shared packages email people about when they haven't seen it: the <see cref="NotificationRules.UrgentKinds"/>.</summary>
public sealed class UnseenNotifications(ICaxadiaDbContext db, ContentAccess access, AbsentPerson absent, IRequestHandler<ListNotificationsQuery, NotificationPageDto> list)
    : IUnseenNotifications
{
    public async Task<IReadOnlyList<NotificationReader>> PeopleAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var (kinds, suspended) = (NotificationRules.UrgentKinds, access.Suspended());
        var latest = db.Notifications.Where(n => n.ReadAt == null && kinds.Contains(n.Kind) && n.CreatedAt > from && n.CreatedAt <= to)
            .GroupBy(n => n.RecipientId).Select(g => new { RecipientId = g.Key, At = g.Max(n => n.CreatedAt) });
        return await access.People().Where(p => p.Subject != null && !suspended.Any(s => s.Id == p.Id))
            .Join(latest, p => p.Id, n => n.RecipientId, (p, n) => new NotificationReader(p.Subject!, n.At, p.NotificationsSeenAt, p.NotificationsMailedAt)).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<NotificationItem>> ReadAsync(string sub, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        if (await absent.Find(sub, ct) is not { } actor) return [];
        var page = await list.Handle(new(actor, Limit: EmailClient.MaxItems, Kinds: NotificationRules.UrgentKinds, Unread: true), ct);
        return page.Items.Where(n => n.CreatedAt > from && n.CreatedAt <= to).ToList();
    }

    public Task SetMailedAsync(string sub, DateTimeOffset to, CancellationToken ct) =>
        db.Authors.Where(p => p.Subject == sub).ExecuteUpdateAsync(s => s.SetProperty(p => p.NotificationsMailedAt, to), ct);
}
