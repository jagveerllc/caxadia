using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Entitlements;
using Caxadia.Application.Workspaces;
using Jagveer.Platform.Runtime.Downloads;
using Jagveer.Platform.Runtime.Workspaces;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Caxadia.Application.Media;

/// <summary>
/// What each workspace's images take, against its plan's <c>storage_mb</c>. Every stored row counts, a deleted one too
/// until the cleanup job removes its bytes, so uploading and deleting in a loop can't get past the limit. Uploads that run
/// at the same moment may pass it together by their own size; the write quota bounds how many that can be.
/// </summary>
public sealed class ImageStorage(ICaxadiaDbContext db, IOptions<MediaOptions> options, TimeProvider time)
{
    public async Task<long> Used(Guid workspaceId, CancellationToken ct) =>
        await db.MediaObjects.Where(m => m.WorkspaceId == workspaceId).SumAsync(m => (long?)m.ByteLength, ct) ?? 0;

    /// <exception cref="LimitReachedException"><paramref name="bytes"/> more would pass the plan's limit.</exception>
    public async Task RequireRoom(Guid workspaceId, long bytes, CancellationToken ct)
    {
        var workspace = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == workspaceId, ct);
        if (workspace.PlanAt(time.GetUtcNow()).Limit(EntitlementKeys.Limits.StorageMb) is not { } max) return;
        if (await Used(workspaceId, ct) + bytes <= max * 1024L * 1024) return;
        throw new LimitReachedException(EntitlementKeys.Limits.StorageMb, max,
            $"{(workspace.Kind == "team" ? "This team has" : "You have")} used all {FileTooLargeException.FormatSize(max * 1024L * 1024)} that the plan has for images. " +
            "Delete posts with images to make room (their space is free again after about an hour), or upgrade.");
    }

    /// <exception cref="TooManyUnattachedImagesException">The uploader has too many images no post uses.</exception>
    public async Task RequireFewUnattached(string uploaderId, CancellationToken ct)
    {
        var max = options.Value.MaxUnattachedImages;
        if (await db.MediaObjects.CountAsync(m => m.UploaderId == uploaderId && m.PostId == null, ct) >= max)
            throw new TooManyUnattachedImagesException(max);
    }
}

/// <summary>
/// Counts what is sent of a workspace's images against its plan's <c>monthly_delivery_mb</c>. Its members can go on to twice as much.
/// </summary>
public sealed class ImageDownloads(ICaxadiaDbContext db, DownloadMeter meter, TimeProvider time, MediaStore store)
{
    /// <exception cref="ProblemException">429: the month's downloads are used up, or this visitor's share of what has no limit.</exception>
    public async Task<Stream> OpenAsync(MediaContent image, CancellationToken ct)
    {
        var workspace = await db.Workspaces.AsNoTracking().Where(w => w.Id == image.Image.WorkspaceId)
            .Select(w => new { w.ProfileId, w.Plan, Member = db.Memberships.Any(m => m.WorkspaceId == w.Id && m.ProfileId == image.ViewerId) }).SingleAsync(ct);
        var limit = DownloadMeter.LimitOf(WorkspaceEntitlements.Read(workspace.Plan, time.GetUtcNow()));
        await meter.CountAsync(workspace.ProfileId, limit, workspace.Member, image.Image.ByteLength, ct);
        return await store.OpenReadAsync(image.Image, ct);
    }
}

/// <summary>
/// What a workspace's images take of its plan (<c>GET /api/workspaces/{slug}/files/usage</c>), for its members. Human only.
/// </summary>
public sealed record GetFilesUsageQuery(Actor Actor, string Slug) : IRequest<FilesUsage>;

public sealed class GetFilesUsageQueryHandler(ICaxadiaDbContext db, ContentAccess access, ImageStorage storage, DownloadMeter downloads) : IRequestHandler<GetFilesUsageQuery, FilesUsage>
{
    public async Task<FilesUsage> Handle(GetFilesUsageQuery request, CancellationToken ct)
    {
        ContentAccess.RequireHuman(request.Actor);
        var workspaceId = await WorkspaceLookup.IdBySlug(db, request.Slug, ct);
        await access.RequireMembership(request.Actor, workspaceId, false, ct);
        var profileId = await db.Workspaces.Where(w => w.Id == workspaceId).Select(w => w.ProfileId).SingleAsync(ct);
        return await downloads.UsageAsync(profileId, await storage.Used(workspaceId, ct), ct);
    }
}
