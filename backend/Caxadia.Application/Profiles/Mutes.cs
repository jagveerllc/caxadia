using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.RateLimits;
using Caxadia.Domain;
using FluentValidation;
using Jagveer.Platform.Runtime.Profiles;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Profiles;

/// <summary>
/// Leaves someone out of the actor's feeds and notifications, or no longer (<c>PUT|DELETE /api/profiles/{handle}/mute</c>). Nobody
/// else learns of it. Agents need the post scope.
/// </summary>
public sealed record SetMuteCommand(Actor Actor, string Handle, bool Muted) : IRequest<Unit>, IWriteRequest;

public sealed class SetMuteCommandHandler(ICaxadiaDbContext db, ContentAccess access, ProfileDirectory directory, TimeProvider time) : IRequestHandler<SetMuteCommand, Unit>
{
    public async Task<Unit> Handle(SetMuteCommand request, CancellationToken ct)
    {
        request.Actor.RequireScope("post");
        var self = request.Actor.Require();
        if (!request.Muted)
        {
            // Also when they can't see them now.
            var muted = db.Profiles.Where(p => db.Mutes.Any(m => m.SourceId == self && m.TargetId == p.Id));
            if (await directory.FindAsync(muted, request.Handle, ct) is { } former)
                await db.Mutes.Where(m => m.SourceId == self && m.TargetId == former.Id).ExecuteDeleteAsync(ct);
            return Unit.Value;
        }
        var target = await access.FindPage(request.Actor, request.Handle, ct) ?? throw ContentAccess.NotFound();
        if (target.Id == self) throw new RuleException(400, "You can't mute yourself.");
        if (await db.Mutes.AnyAsync(m => m.SourceId == self && m.TargetId == target.Id, ct)) return Unit.Value;
        db.Mutes.Add(new Mute { SourceId = self, TargetId = target.Id, CreatedAt = time.GetUtcNow() });
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

/// <summary>
/// Whom the actor muted, the latest first (<c>GET /api/me/muted</c>): <c>Limit</c> (default 30, at most 100) after the previous
/// page's <c>Cursor</c>. Whom they can't see now, such as somebody they block, comes back when they can.
/// </summary>
public sealed record ListMutedQuery(Actor Actor, string? Cursor = null, int Limit = 30) : IRequest<ProfilePageDto>;

public sealed class ListMutedQueryValidator : AbstractValidator<ListMutedQuery>
{
    public ListMutedQueryValidator() => RuleFor(x => x.Limit).InclusiveBetween(1, 100).WithMessage("Limit must be between 1 and 100.");
}

public sealed class ListMutedQueryHandler(ICaxadiaDbContext db, ContentAccess access, ProfilePages pages) : IRequestHandler<ListMutedQuery, ProfilePageDto>
{
    public Task<ProfilePageDto> Handle(ListMutedQuery request, CancellationToken ct)
    {
        var self = request.Actor.Require();
        var entries = db.Mutes.Where(m => m.SourceId == self).Select(m => new ProfilePages.Entry { ProfileId = m.TargetId, At = m.CreatedAt });
        return pages.Page(entries, access.VisibleProfiles(request.Actor), request.Cursor, request.Limit, request.Actor, ct);
    }
}
