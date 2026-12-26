using System.Security.Cryptography;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.RateLimits;
using Caxadia.Domain;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Caxadia.Application.Media;

/// <summary>
/// Uploads an image (<c>POST /api/media</c>): re-encoded (no metadata), stored, and unattached until a post takes it.
/// Only its uploader can read or attach it until then. A signed-in human, or an agent with the post or article scope.
/// A UUID idempotency key replays the first result for the same bytes and alt text (409 for different ones).
/// </summary>
public sealed record UploadMediaCommand(Actor Actor, byte[] Content, string? AltText, string? IdempotencyKey) : IRequest<MediaDto>, IWriteRequest;

public sealed class UploadMediaCommandHandler(
    ICaxadiaDbContext db, ContentAccess access, IImageProcessor processor, MediaStore store, ImageStorage storage, MediaViews views, IOptions<MediaOptions> options)
    : IRequestHandler<UploadMediaCommand, MediaDto>
{
    public async Task<MediaDto> Handle(UploadMediaCommand command, CancellationToken ct)
    {
        var actor = command.Actor;
        var uploader = MediaRules.RequireUploader(actor);
        var key = command.IdempotencyKey;
        if (key is not null)
        {
            if (!Guid.TryParse(key, out var requestId)) throw new RuleException(400, "Idempotency-Key must be a UUID.");
            key = requestId.ToString("D");
        }
        var altText = MediaRules.AltText(command.AltText);
        var settings = options.Value;
        MediaRules.RequireSize(command.Content, settings);
        var hash = Hashing.Sha256(Convert.ToHexString(SHA256.HashData(command.Content)) + "\n" + altText);
        if (key is not null && await db.MediaObjects.SingleOrDefaultAsync(m => m.UploaderId == uploader && m.IdempotencyKey == key, ct) is { } existing)
            return await Replay(actor, existing, hash, ct);

        // Before anything is decoded or stored.
        await storage.RequireFewUnattached(uploader, ct);
        var workspaceId = await db.Authors.Where(p => p.Id == uploader).Select(p => p.WorkspaceId).SingleAsync(ct);
        await storage.RequireRoom(workspaceId, command.Content.LongLength, ct);

        var image = await processor.ProcessAsync(command.Content, new ImageLimits(settings.MaxDimension, settings.MaxSourcePixels), ct);
        // The copy to store is encoded again. One of few colors, or of many pictures, can take several times what was uploaded.
        if (image.Content.LongLength > command.Content.LongLength) await storage.RequireRoom(workspaceId, image.Content.LongLength, ct);
        var media = new MediaObject
        {
            UploaderId = uploader, ContentType = image.ContentType, Width = image.Width, Height = image.Height, AltText = altText,
            WorkspaceId = workspaceId, IdempotencyKey = key, RequestHash = hash
        };
        await store.StoreAsync(media, image.Content, ct);
        db.MediaObjects.Add(media);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (key is not null && error.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_MediaObjects_UploaderId_IdempotencyKey" })
        {
            // A retry with the same key committed first; replay it. An object this upload stored stays queued for deletion.
            foreach (var entry in db.ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Deleted).ToArray())
                entry.State = EntityState.Detached;
            var committed = await db.MediaObjects.SingleAsync(m => m.UploaderId == uploader && m.IdempotencyKey == key, ct);
            return await Replay(actor, committed, hash, ct);
        }
        return views.View(media, actor);
    }

    // A replay answers with the image as it is now, so it must be readable now: not deleted, and its post still
    // readable by the uploader (who may have left the team, or been blocked, since). Otherwise it is not found.
    private async Task<MediaDto> Replay(Actor actor, MediaObject media, string hash, CancellationToken ct)
    {
        if (media.RequestHash != hash) throw new RuleException(409, "This idempotency key was used for a different upload.");
        if (media.DeletedAt is not null) throw ContentAccess.NotFound();
        if (media.PostId is { } postId) await access.ReadPost(actor, postId, ct);
        return views.View(media, actor);
    }
}
