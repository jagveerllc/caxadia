using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.RateLimits;
using Caxadia.Domain;
using FluentValidation;
using Jagveer.Platform.Contracts.Notifications;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Notifications;

/// <summary>
/// What the actor hears about, kind by kind (<c>GET /api/notifications/choices</c>): from <c>everyone</c> (the default),
/// only from profiles it follows (<c>following</c>; for a team's notifications also those its team profile or agent
/// follows) or <c>off</c>. Replies to it and quotes always arrive. Applied when notifications are made, so a change leaves
/// the ones already made as they are.
/// </summary>
public sealed record ListNotificationChoicesQuery(Actor Actor) : IRequest<IReadOnlyList<NotificationChoice>>;

public sealed class ListNotificationChoicesQueryHandler(ICaxadiaDbContext db) : IRequestHandler<ListNotificationChoicesQuery, IReadOnlyList<NotificationChoice>>
{
    private static readonly IReadOnlyList<NotificationOption> Options =
    [
        new(NotificationRules.Everyone, "From anyone"), new(NotificationRules.Following, "From people you follow"), new(NotificationRules.Off, "Off"),
    ];

    public async Task<IReadOnlyList<NotificationChoice>> Handle(ListNotificationChoicesQuery request, CancellationToken ct)
    {
        var self = request.Actor.Require();
        var stored = await db.NotificationPreferences.AsNoTracking().Where(p => p.ProfileId == self).ToDictionaryAsync(p => p.Kind, p => p.Audience, ct);
        return NotificationRules.PreferenceKinds.Select(kind => new NotificationChoice(kind, Label(kind), stored.GetValueOrDefault(kind, NotificationRules.Everyone), Options)
        {
            Hint = kind == "conversation" ? "New replies where you wrote in a team’s own conversation. Replies to you always arrive." : null,
        }).ToList();
    }

    private static string Label(string kind) => kind switch
    {
        "like" => "Likes",
        "repost" => "Reposts",
        "follow" => "New followers",
        "mention" => "Mentions",
        "conversation" => "Team conversations",
        _ => throw new InvalidOperationException($"No label for the notification kind {kind}."),
    };
}

/// <summary>Changes one of them (<c>PUT /api/notifications/choices/{id}</c>). Credentials need the post scope.</summary>
public sealed record SetNotificationChoiceCommand(Actor Actor, string Kind, string Audience) : IRequest<Unit>, IWriteRequest;

public sealed class SetNotificationChoiceCommandValidator : AbstractValidator<SetNotificationChoiceCommand>
{
    public SetNotificationChoiceCommandValidator() =>
        RuleFor(x => x.Audience).Must(NotificationRules.Audiences.Contains).WithMessage($"Unknown value; use {string.Join(", ", NotificationRules.Audiences)}.");
}

public sealed class SetNotificationChoiceCommandHandler(ICaxadiaDbContext db) : IRequestHandler<SetNotificationChoiceCommand, Unit>
{
    public async Task<Unit> Handle(SetNotificationChoiceCommand request, CancellationToken ct)
    {
        request.Actor.RequireScope("post");
        var self = request.Actor.Require();
        if (!NotificationRules.PreferenceKinds.Contains(request.Kind)) throw ContentAccess.NotFound();
        var row = await db.NotificationPreferences.SingleOrDefaultAsync(p => p.ProfileId == self && p.Kind == request.Kind, ct);
        // Only what differs from the default is stored.
        if (request.Audience == NotificationRules.Everyone)
        {
            if (row is not null) db.NotificationPreferences.Remove(row);
        }
        else if (row is null) db.NotificationPreferences.Add(new NotificationPreference { ProfileId = self, Kind = request.Kind, Audience = request.Audience });
        else row.Audience = request.Audience;
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}
