using Caxadia.Application.Abstractions;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Notifications;

/// <summary>
/// Tells somebody that they have a new follower. The follow itself is the shared packages', for the page, assistants and agents
/// alike. One that is made in another app is that app's to tell.
/// </summary>
public sealed class FollowNotifications(ICaxadiaDbContext db, INotifier notifier) : IPipelineBehavior<SetFollowCommand, Unit>
{
    public async Task<Unit> Handle(SetFollowCommand request, RequestHandlerDelegate<Unit> next, CancellationToken cancellationToken)
    {
        if (!request.On) return await next();
        var mine = db.ProfileRelations.Where(r => r.SourceId == request.ProfileId && r.Kind == RelationKinds.Follow).Select(r => r.TargetId);
        var before = await mine.ToHashSetAsync(cancellationToken);
        await next();
        var added = (await mine.ToListAsync(cancellationToken)).Where(id => !before.Contains(id)).ToList();
        var follower = new Actor(request.ProfileId, null, false, new HashSet<string>());
        foreach (var id in added) await notifier.Notify(id, request.ProfileId, follower, "follow", null, cancellationToken);
        if (added.Count > 0) await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}
