using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.RateLimits;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Notifications;

/// <summary>
/// Marks entries of the actor's notifications read, or all of them without <c>Ids</c>
/// (<c>POST /api/notifications/read</c>). An entry's group is marked up to it, not what arrived after it was listed. An id
/// that isn't one of the actor's visible notifications marks nothing. Credentials need the post scope.
/// </summary>
public sealed record MarkNotificationsReadCommand(Actor Actor, IReadOnlyList<Guid>? Ids = null) : IRequest<Unit>, IWriteRequest;

public sealed class MarkNotificationsReadCommandValidator : AbstractValidator<MarkNotificationsReadCommand>
{
    public MarkNotificationsReadCommandValidator() =>
        RuleFor(x => x.Ids).Must(ids => ids is null || ids.Count <= 100).WithMessage("Send at most 100 ids.");
}

public sealed class MarkNotificationsReadCommandHandler(ICaxadiaDbContext db, ContentAccess access, TimeProvider time) : IRequestHandler<MarkNotificationsReadCommand, Unit>
{
    public async Task<Unit> Handle(MarkNotificationsReadCommand request, CancellationToken ct)
    {
        var actor = request.Actor;
        actor.RequireScope("post");
        var self = actor.Require();
        var now = time.GetUtcNow();
        var unread = db.Notifications.Where(n => n.RecipientId == self && n.ReadAt == null);
        if (request.Ids is { } ids)
        {
            var entries = NotificationAccess.Visible(db, access, actor).Where(e => ids.Contains(e.Id));
            unread = unread.Where(n => entries.Any(e => e.Id == n.Id || e.GroupId != null && e.GroupId == n.GroupId && n.CreatedAt <= e.CreatedAt));
        }
        await unread.ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, now), ct);
        return Unit.Value;
    }
}

/// <summary>The person has their notifications open (<c>POST /api/notifications/seen</c>): the number in the bar starts over.</summary>
public sealed record SeeNotificationsCommand(Actor Actor) : IRequest<Unit>, IWriteRequest;

public sealed class SeeNotificationsCommandHandler(ICaxadiaDbContext db, TimeProvider time) : IRequestHandler<SeeNotificationsCommand, Unit>
{
    public async Task<Unit> Handle(SeeNotificationsCommand request, CancellationToken ct)
    {
        ContentAccess.RequireHuman(request.Actor);
        var self = request.Actor.Require();
        var now = time.GetUtcNow();
        await db.Authors.Where(p => p.Id == self).ExecuteUpdateAsync(s => s.SetProperty(p => p.NotificationsSeenAt, now), ct);
        return Unit.Value;
    }
}
