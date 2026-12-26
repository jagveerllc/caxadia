using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Notifications;
using Caxadia.Application.RateLimits;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Profiles;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Posts;

/// <summary>
/// Sets or clears the actor's like, repost or bookmark on readable published content, or that a person is <c>coming</c> to its
/// event (<c>PUT|DELETE /api/posts/{id}/{kind}</c>, MCP <c>set_reaction</c>). Agents need the post scope.
/// <para>
/// Idempotent, also under a race: two requests setting the same reaction at once (a double click) both answer 204, one
/// row is written (<c>ON CONFLICT DO NOTHING</c> on its key) and only the request that wrote it notifies. Clearing deletes
/// whatever row is there, so a second clear changes nothing.
/// </para>
/// </summary>
public sealed record SetReactionCommand(Actor Actor, Guid PostId, string Kind, bool Enabled) : IRequest<Unit>, IWriteRequest;

public sealed class SetReactionCommandHandler(ICaxadiaDbContext db, ContentAccess access, ProfileDirectory profiles, INotifier notifier, TimeProvider time) : IRequestHandler<SetReactionCommand, Unit>
{
    public async Task<Unit> Handle(SetReactionCommand command, CancellationToken ct)
    {
        var (actor, id, kind, enabled) = (command.Actor, command.PostId, command.Kind, command.Enabled);
        if (kind == "coming") ContentAccess.RequireHuman(actor);
        actor.RequireScope("post");
        var self = actor.Require();
        var post = await access.ReadPost(actor, id, ct);
        if (post.Status != "published" || post.HiddenAt != null) throw ContentAccess.NotFound();
        if (!enabled)
        {
            await db.Reactions.Where(r => r.ProfileId == self && r.PostId == id && r.Kind == kind).ExecuteDeleteAsync(ct);
            return Unit.Value;
        }

        if (kind == "coming" && !(post.EventOverAt > time.GetUtcNow())) throw new RuleException(409, "There is no event to come to any more.");
        // Everyone who can read the post sees who liked or reposted it, or comes to its event.
        if (kind != "bookmark" && post.Audience == "instance") await profiles.RequirePublicAsync(self, ct);

        // The row and its notification commit together; a request that finds the row already there writes nothing.
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        var now = time.GetUtcNow();
        var inserted = await db.Database.ExecuteSqlAsync(
            $"""INSERT INTO "Reactions" ("ProfileId", "PostId", "Kind", "CreatedAt") VALUES ({self}, {id}, {kind}, {now}) ON CONFLICT DO NOTHING""", ct);
        if (inserted == 1 && kind != "bookmark")
        {
            await notifier.Notify(post.AuthorId, self, actor, kind, post, ct);
            await db.SaveChangesAsync(ct);
        }
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Unit.Value;
    }
}
