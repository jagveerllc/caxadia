using Caxadia.Application.Abstractions;
using Caxadia.Application.Agents;
using Caxadia.Application.Articles;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.Links;
using Caxadia.Application.Media;
using Caxadia.Application.RateLimits;
using Caxadia.Domain;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Posts;

/// <summary>
/// Deletes a post or article and clears its content (<c>DELETE /api/posts/{id}</c>, MCP <c>delete_post</c>): its editors, a
/// team's human Owners and Admins for anything written in the team, and a Space's moderators for anything written there. A thread that isn't published goes as a whole.
/// </summary>
public sealed record DeletePostCommand(Actor Actor, Guid Id) : IRequest<Unit>, IWriteRequest;

public sealed class DeletePostCommandHandler(ICaxadiaDbContext db, ContentAccess access, PostThreads threads, AgentSupervision agents) : IRequestHandler<DeletePostCommand, Unit>
{
    public async Task<Unit> Handle(DeletePostCommand command, CancellationToken ct)
    {
        var actor = command.Actor;
        // An edit or autosave of the same article waits here, so it can't add a revision after its history is removed.
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await PostVersion.Lock(db, command.Id, ct);
        var post = await access.ReadPost(actor, command.Id, ct, moderating: true);
        actor.RequireWriteScope(post.Kind, post.Status);   // The drafts scope discards a draft, never what is published
        if (!await access.CanDeletePost(actor, post, ct)) throw new RuleException(403, "You can't delete this post.");
        // Removing a published post needs the same approval as taking it back to drafts.
        if (post.Status == "published") await agents.Changing(post, actor, ct);
        // A moderator's removal is in the activity of whoever the Space belongs to.
        var log = post.SpaceId is { } space && !await access.CanEditPost(actor, post, ct) ? await db.Spaces.Where(s => s.Id == space).Select(s => s.WorkspaceId).SingleAsync(ct) : post.WorkspaceId;
        await threads.Delete(post, actor, ct);
        db.AddAudit(actor, log, "post.delete", post.Id.ToString());
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Unit.Value;
    }
}
