using Caxadia.Application.Abstractions;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Media;

/// <summary>
/// Media projections for <c>PostViews</c>. The caller has already decided the posts are readable (ContentAccess); every URL is
/// signed for the viewer, who the content route re-checks. One query for a page of posts.
/// </summary>
public sealed class MediaViews(ICaxadiaDbContext db, MediaUrls urls)
{
    public MediaDto View(MediaObject media, Actor viewer) =>
        new(media.Id, urls.For(media.Id, viewer), media.AltText, media.Width, media.Height, media.ContentType);

    /// <summary>Readable posts' images, in order, by post id (every id has an entry).</summary>
    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<MediaDto>>> ForPosts(IReadOnlyCollection<Guid> postIds, Actor viewer, CancellationToken ct)
    {
        var ids = postIds.Distinct().ToList();
        var media = await db.MediaObjects.AsNoTracking()
            .Where(m => m.PostId != null && ids.Contains(m.PostId.Value) && !m.OfLink && m.DeletedAt == null)
            .OrderBy(m => m.PostId).ThenBy(m => m.Position)
            .ToListAsync(ct);
        var byPost = media.ToLookup(m => m.PostId!.Value);
        return ids.ToDictionary(id => id, id => (IReadOnlyList<MediaDto>)byPost[id].Select(m => View(m, viewer)).ToArray());
    }
}
