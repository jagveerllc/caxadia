using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.RateLimits;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Posts;

/// <summary>Deletes the actor's own comment on a team's draft (<c>DELETE /api/posts/{id}/comments/{commentId}</c>).</summary>
public sealed record DeleteDraftCommentCommand(Actor Actor, Guid PostId, Guid Id) : IRequest<Unit>, IWriteRequest;

public sealed class DeleteDraftCommentCommandHandler(ICaxadiaDbContext db, DraftComments comments) : IRequestHandler<DeleteDraftCommentCommand, Unit>
{
    public async Task<Unit> Handle(DeleteDraftCommentCommand command, CancellationToken ct)
    {
        await comments.Draft(command.Actor, command.PostId, ct);
        var self = command.Actor.Require();
        if (await db.DraftComments.Where(c => c.Id == command.Id && c.PostId == command.PostId && c.AuthorId == self).ExecuteDeleteAsync(ct) == 0) throw ContentAccess.NotFound();
        return Unit.Value;
    }
}
