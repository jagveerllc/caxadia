using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.Notifications;
using Caxadia.Application.RateLimits;
using Caxadia.Application.Views;
using Caxadia.Domain;
using MediatR;

namespace Caxadia.Application.Posts;

/// <summary>
/// A person decides that what an agent wrote isn't published (<c>POST /api/posts/{id}/decline</c>): whoever could publish it
/// with <see cref="UpdatePostCommand"/>. The agent hears about it, with the reason, and may change it and ask again. 409 when
/// it changed since review or doesn't wait any more.
/// </summary>
public sealed record DeclinePostCommand(Actor Actor, Guid Id, string? Reason, DateTimeOffset? ExpectedUpdatedAt = null) : IRequest<PostDto>, IWriteRequest;

public sealed class DeclinePostCommandHandler(ICaxadiaDbContext db, ContentAccess access, PostThreads threads, INotifier notifier, TimeProvider time) : IRequestHandler<DeclinePostCommand, PostDto>
{
    public async Task<PostDto> Handle(DeclinePostCommand command, CancellationToken ct)
    {
        var actor = command.Actor;
        ContentAccess.RequireHuman(actor);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await PostVersion.Lock(db, command.Id, ct);
        var post = await access.ReadPost(actor, command.Id, ct);
        await access.AuthorizeEditor(actor, post, ct);
        PostThreads.RequireFirst(post);
        if (post.Status != "waiting") throw new RuleException(409, "This isn't waiting for anybody any more.");
        PostVersion.Check(post, command.ExpectedUpdatedAt);
        (post.Status, post.DeclineReason) = ("declined", string.IsNullOrWhiteSpace(command.Reason) ? null : Rules.Text(command.Reason, 1, Post.MaxShortCharacters, "Reason"));
        foreach (var next in await threads.After(post, actor, ct)) next.Status = post.Status;
        post.UpdatedAt = PostVersion.Next(post, time.GetUtcNow());
        await notifier.NotifyDecision(post, actor, "declined", ct);
        db.AddAudit(actor, post.WorkspaceId, "post.decline", post.Id.ToString());
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (await threads.Views([post], actor, ct))[0];
    }
}
