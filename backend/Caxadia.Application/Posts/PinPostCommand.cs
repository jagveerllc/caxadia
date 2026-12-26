using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.RateLimits;
using Caxadia.Application.Views;
using Caxadia.Domain;
using MediatR;

namespace Caxadia.Application.Posts;

/// <summary>
/// Pins a published post to the top of its author's profile, in place of the one pinned before, or unpins it
/// (<c>PUT|DELETE /api/posts/{id}/pin</c>, MCP <c>pin_post</c>). Whoever may publish as the author can, with a
/// credential scope that covers the post. Unpinning a post that isn't pinned changes nothing.
/// </summary>
public sealed record PinPostCommand(Actor Actor, Guid Id, bool Pinned) : IRequest<PostDto>, IWriteRequest;

public sealed class PinPostCommandHandler(ICaxadiaDbContext db, ContentAccess access, PostViews views) : IRequestHandler<PinPostCommand, PostDto>
{
    public async Task<PostDto> Handle(PinPostCommand command, CancellationToken ct)
    {
        var actor = command.Actor;
        var post = await access.ReadPost(actor, command.Id, ct);
        actor.RequireWriteScope(post.Kind, post.Status);
        var author = await access.AuthorizeAuthor(actor, post.AuthorId, ct);
        if (command.Pinned)
        {
            if (post.Status != "published" || post.HiddenAt != null) throw new RuleException(400, "Only published posts can be pinned.");
            author.PinnedPostId = post.Id;
        }
        else if (author.PinnedPostId == post.Id)
            author.PinnedPostId = null;
        db.AddAudit(actor, post.WorkspaceId, command.Pinned ? "post.pin" : "post.unpin", post.Id.ToString());
        await db.SaveChangesAsync(ct);
        return await views.View(post, actor, ct);
    }
}
