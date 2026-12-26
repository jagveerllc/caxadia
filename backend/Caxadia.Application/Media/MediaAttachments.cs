using Caxadia.Application.Abstractions;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Caxadia.Application.Media;

/// <summary>
/// Attaches uploads to posts, replies, quotes and articles: the hook lines in create, update and delete
/// post. Changes are saved with the post's own SaveChanges, so a refused post attaches nothing.
/// </summary>
public sealed class MediaAttachments(ICaxadiaDbContext db, ImageStorage storage, IOptions<MediaOptions> options, TimeProvider time)
{
    /// <summary>
    /// Attaches <paramref name="mediaIds"/> (null: none) to a new post, in order. Returns how many images it has.
    /// </summary>
    public Task<int> AttachAsync(Post post, IReadOnlyList<Guid>? mediaIds, Actor actor, CancellationToken ct) =>
        SetAsync(post, mediaIds ?? [], actor, ct);

    /// <summary>
    /// Makes <paramref name="mediaIds"/> a post's images, in order (null keeps them); images left out are deleted.
    /// Returns how many images it has.
    /// </summary>
    public async Task<int> ReplaceAsync(Post post, IReadOnlyList<Guid>? mediaIds, Actor actor, CancellationToken ct) =>
        mediaIds is null
            ? await db.MediaObjects.CountAsync(m => m.PostId == post.Id && !m.OfLink && m.DeletedAt == null, ct)
            : await SetAsync(post, mediaIds, actor, ct);

    /// <summary>A deleted post's images go with it (the cleanup job removes their bytes).</summary>
    public async Task DeleteForPostAsync(Post post, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        foreach (var media in await db.MediaObjects.Where(m => m.PostId == post.Id && m.DeletedAt == null).ToListAsync(ct))
            media.DeletedAt = now;
    }

    // Each id is an image already on this post (whoever uploaded it: the editor may already change the post), or the
    // actor's own unattached upload. Any other id gets the same refusal, whether or not it exists.
    private async Task<int> SetAsync(Post post, IReadOnlyList<Guid> ids, Actor actor, CancellationToken ct)
    {
        var settings = options.Value;
        if (ids.Count > settings.MaxImagesPerPost)
            throw new RuleException(400, $"Attach at most {settings.MaxImagesPerPost} images.");
        if (ids.Distinct().Count() != ids.Count)
            throw new RuleException(400, "Attach each image once.");
        var uploader = actor.Require();
        var current = await db.MediaObjects.Where(m => m.PostId == post.Id && !m.OfLink && m.DeletedAt == null).ToListAsync(ct);
        var added = ids.Where(id => current.All(m => m.Id != id)).ToList();
        if (actor.IsWorkspaceKey && added.Count != 0)
            throw new RuleException(403, "API keys cannot attach account uploads.");
        var uploads = added.Count == 0
            ? []
            : await db.MediaObjects.Where(m => added.Contains(m.Id) && m.UploaderId == uploader && m.PostId == null && m.DeletedAt == null).ToListAsync(ct);
        if (uploads.Count != added.Count)
            throw new RuleException(400, "Attach only your own new uploads, or images already on this post.");
        if (settings.RequireAltText && uploads.Any(m => string.IsNullOrWhiteSpace(m.AltText)))
            throw new AltTextRequiredException();

        // A person's upload moves from their own storage to the team's when a team post takes it.
        var arriving = uploads.Where(m => m.WorkspaceId != post.WorkspaceId).Sum(m => m.ByteLength);
        if (arriving > 0) await storage.RequireRoom(post.WorkspaceId, arriving, ct);
        var now = time.GetUtcNow();
        foreach (var media in uploads)
        {
            media.WorkspaceId = post.WorkspaceId;
            media.PostId = post.Id;
            media.AttachedAt = now;
        }
        var byId = current.Concat(uploads).ToDictionary(m => m.Id);
        for (var position = 0; position < ids.Count; position++)
            byId[ids[position]].Position = position;
        foreach (var removed in current.Where(m => !ids.Contains(m.Id)))
            removed.DeletedAt = now;
        return ids.Count;
    }
}
