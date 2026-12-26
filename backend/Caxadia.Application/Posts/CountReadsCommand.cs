using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.RateLimits;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Posts;

/// <summary>
/// Adds one read to each of these posts (<c>POST /api/posts/reads</c>), which the app sends once a person had them on their
/// screen. Only the number is kept, never who read what. Posts the person can't read are left out, and those whose reads they
/// are told (<see cref="ContentAccess.SeesReads"/>).
/// </summary>
public sealed record CountReadsCommand(Actor Actor, IReadOnlyList<Guid>? Ids) : IRequest<Unit>, IWriteRequest
{
    public const int Limit = 100;
}

public sealed class CountReadsCommandValidator : AbstractValidator<CountReadsCommand>
{
    public CountReadsCommandValidator() =>
        RuleFor(x => x.Ids).Must(ids => ids is { Count: > 0 and <= CountReadsCommand.Limit }).WithMessage($"Send 1 to {CountReadsCommand.Limit} posts.");
}

public sealed class CountReadsCommandHandler(ICaxadiaDbContext db, ContentAccess access) : IRequestHandler<CountReadsCommand, Unit>
{
    public async Task<Unit> Handle(CountReadsCommand request, CancellationToken ct)
    {
        ContentAccess.RequireHuman(request.Actor);
        var ids = request.Ids!.Distinct().ToList();
        var posts = await access.VisiblePosts(request.Actor).AsNoTracking().Where(p => ids.Contains(p.Id)).ToListAsync(ct);
        var own = await access.SeesReads(request.Actor, posts, await access.CanEditPosts(request.Actor, posts, ct), ct);
        var read = posts.Where(p => !own.Contains(p.Id)).Select(p => p.Id).ToArray();
        // In the order of their ids, so two people who read the same posts don't wait for each other.
        if (read.Length > 0)
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "PostReads" ("PostId", "Count") SELECT id, 1 FROM unnest({read}::uuid[]) AS t(id) ORDER BY id
                ON CONFLICT ("PostId") DO UPDATE SET "Count" = "PostReads"."Count" + 1
                """, ct);
        return Unit.Value;
    }
}
