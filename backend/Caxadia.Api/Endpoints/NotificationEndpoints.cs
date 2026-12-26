using Caxadia.Api.Auth;
using Caxadia.Application.Notifications;
using MediatR;

namespace Caxadia.Api;

/// <summary>Without <c>Ids</c>: all of them.</summary>
public sealed record ReadNotifications(IReadOnlyList<Guid>? Ids = null);
public sealed record ChooseNotifications(string Value);

// The routes that the shared notifications page reads, and the same for agents.
public static class NotificationEndpoints
{
    public static RouteGroupBuilder MapNotificationEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/notifications", (HttpContext h, ISender s, string? cursor, int? limit, string? kind, bool? unread, CancellationToken ct) =>
            s.Send(new ListNotificationsQuery(h.CurrentActor(), cursor, limit ?? 30, NotificationKinds(kind), unread ?? false), ct)).AllowAgents();
        api.MapGet("/notifications/count", async (HttpContext h, ISender s, CancellationToken ct) =>
            new { count = await s.Send(new CountNewNotificationsQuery(h.CurrentActor()), ct) }).AllowAgents();
        api.MapPost("/notifications/seen", async (HttpContext h, ISender s, CancellationToken ct) =>
        {
            await s.Send(new SeeNotificationsCommand(h.CurrentActor()), ct);
            return Results.NoContent();
        });
        api.MapPost("/notifications/read", async (HttpContext h, ISender s, ReadNotifications? body, CancellationToken ct) =>
        {
            await s.Send(new MarkNotificationsReadCommand(h.CurrentActor(), body?.Ids), ct);
            return Results.NoContent();
        }).AllowAgents();
        api.MapGet("/notifications/choices", async (HttpContext h, ISender s, CancellationToken ct) =>
            new { items = await s.Send(new ListNotificationChoicesQuery(h.CurrentActor()), ct) }).AllowAgents();
        api.MapPut("/notifications/choices/{id}", async (HttpContext h, ISender s, string id, ChooseNotifications body, CancellationToken ct) =>
        {
            await s.Send(new SetNotificationChoiceCommand(h.CurrentActor(), id, body.Value), ct);
            return Results.NoContent();
        }).AllowAgents();
        return api;
    }

    // `kind=mention,reply`: the kinds asked for, comma-separated, or null for every kind.
    internal static IReadOnlyList<string>? NotificationKinds(string? kind) =>
        string.IsNullOrWhiteSpace(kind) ? null : kind.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
