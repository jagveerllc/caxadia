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
/// The person hears of each new article by somebody, a team or an agent, or no longer
/// (<c>PUT|DELETE /api/profiles/{handle}/subscription</c>): as a notification, and so by email while they aren't here. The author
/// doesn't learn of it.
/// </summary>
public sealed record SetSubscriptionCommand(Actor Actor, string Handle, bool Subscribed) : IRequest<Unit>, IWriteRequest;

public sealed class SetSubscriptionCommandHandler(ICaxadiaDbContext db, ContentAccess access, ProfileDirectory directory, TimeProvider time) : IRequestHandler<SetSubscriptionCommand, Unit>
{
    public async Task<Unit> Handle(SetSubscriptionCommand request, CancellationToken ct)
    {
        ContentAccess.RequireHuman(request.Actor);
        var self = request.Actor.Require();
        if (!request.Subscribed)
        {
            // Also when they can't see the author now.
            var chosen = db.Profiles.Where(p => db.Subscriptions.Any(s => s.SubscriberId == self && s.AuthorId == p.Id));
            if (await directory.FindAsync(chosen, request.Handle, ct) is { } former)
                await db.Subscriptions.Where(s => s.SubscriberId == self && s.AuthorId == former.Id).ExecuteDeleteAsync(ct);
            return Unit.Value;
        }
        var author = await access.FindPage(request.Actor, request.Handle, ct) ?? throw ContentAccess.NotFound();
        if (author.Id == self) throw new RuleException(400, "Your own articles are no news to you.");
        if (await db.Subscriptions.AnyAsync(s => s.SubscriberId == self && s.AuthorId == author.Id, ct)) return Unit.Value;
        db.Subscriptions.Add(new Subscription { SubscriberId = self, AuthorId = author.Id, CreatedAt = time.GetUtcNow() });
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

/// <summary>
/// Whose new articles the person hears of, the latest choice first (<c>GET /api/me/subscriptions</c>), in pages like
/// <see cref="ListMutedQuery"/>.
/// </summary>
public sealed record ListSubscriptionsQuery(Actor Actor, string? Cursor = null, int Limit = 30) : IRequest<ProfilePageDto>;

public sealed class ListSubscriptionsQueryValidator : AbstractValidator<ListSubscriptionsQuery>
{
    public ListSubscriptionsQueryValidator() => RuleFor(x => x.Limit).InclusiveBetween(1, 100).WithMessage("Limit must be between 1 and 100.");
}

public sealed class ListSubscriptionsQueryHandler(ICaxadiaDbContext db, ContentAccess access, ProfilePages pages) : IRequestHandler<ListSubscriptionsQuery, ProfilePageDto>
{
    public Task<ProfilePageDto> Handle(ListSubscriptionsQuery request, CancellationToken ct)
    {
        ContentAccess.RequireHuman(request.Actor);
        var self = request.Actor.Require();
        var entries = db.Subscriptions.Where(s => s.SubscriberId == self).Select(s => new ProfilePages.Entry { ProfileId = s.AuthorId, At = s.CreatedAt });
        return pages.Page(entries, access.VisibleProfiles(request.Actor), request.Cursor, request.Limit, request.Actor, ct);
    }
}
