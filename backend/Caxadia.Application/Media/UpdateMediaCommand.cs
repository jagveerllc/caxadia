using Caxadia.Application.Abstractions;
using Caxadia.Application.Agents;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.RateLimits;
using Caxadia.Domain;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Caxadia.Application.Media;

/// <summary>
/// Changes an image's alt text (<c>PATCH /api/media/{id}</c>). An unattached upload: its uploader. An image on a post or
/// article: anyone who may edit that post (as its uploader may, while they still can). Empty clears
/// it, unless <c>Media:RequireAltText</c> is on and the image is attached.
/// </summary>
public sealed record UpdateMediaCommand(Actor Actor, Guid Id, string? AltText) : IRequest<MediaDto>, IWriteRequest;

public sealed class UpdateMediaCommandHandler(
    ICaxadiaDbContext db, ContentAccess access, AgentSupervision agents, MediaViews views, IOptions<MediaOptions> options)
    : IRequestHandler<UpdateMediaCommand, MediaDto>
{
    public async Task<MediaDto> Handle(UpdateMediaCommand command, CancellationToken ct)
    {
        var actor = command.Actor;
        var self = MediaRules.RequireUploader(actor);
        var media = await db.MediaObjects.SingleOrDefaultAsync(m => m.Id == command.Id && m.DeletedAt == null, ct)
            ?? throw ContentAccess.NotFound();
        Post? post = null;
        if (media.PostId is { } postId)
        {
            // Readable first (404 like any post you can't see), then editable (an agent's credential must cover its kind).
            post = await access.ReadPost(actor, postId, ct);
            if (!await access.CanEditPost(actor, post, ct))
                throw new RuleException(403, "Only someone who can edit this post can change its images.");
            if (post.Status == "published") await agents.Changing(post, actor, ct);
        }
        else if (media.UploaderId != self)
            throw ContentAccess.NotFound();

        var altText = MediaRules.AltText(command.AltText);
        if (altText is null && post is not null && options.Value.RequireAltText)
            throw new AltTextRequiredException();
        media.AltText = altText;
        if (post is not null)
        {
            Posts.PostContent.MarkAgent(post, actor);   // Alt text is part of what readers see
            db.AddAudit(actor, post.WorkspaceId, "media.edit", media.Id.ToString());
        }
        await db.SaveChangesAsync(ct);
        return views.View(media, actor);
    }
}
