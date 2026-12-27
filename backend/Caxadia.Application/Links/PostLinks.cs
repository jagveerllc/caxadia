using Caxadia.Application.Abstractions;
using Caxadia.Application.Common;
using Caxadia.Application.Media;
using Caxadia.Application.Tags;
using Caxadia.Domain;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Links;

/// <summary>
/// The card of the page that a short post's first link leads to (<c>PostDto.Link</c>). A post with images or a quote has
/// none, and neither has a link into this app. <see cref="LinkPreviewJob"/> reads the page once the post is published:
/// nobody else is told of an address that is only in a draft, or in a post that waits for a person.
/// </summary>
public sealed class PostLinks(ICaxadiaDbContext db, InstanceConfiguration instance, Site site, MediaViews media, TimeProvider time)
{
    public const string Feature = "linkPreviews";

    // How long a post says that its card is on its way.
    private static readonly TimeSpan Pending = TimeSpan.FromMinutes(1);

    // What ends a sentence rather than an address, as the app links it (features/posts/post-text.ts).
    private const string Trailing = ".,;:!?'\")]}";

    /// <summary>The first address in a short post's text, or null when it has none or leads into this app.</summary>
    public string? First(string text) =>
        PostTags.UrlPattern().Match(text) is { Success: true } match
        && Uri.TryCreate(match.Value.TrimEnd(Trailing.ToCharArray()), UriKind.Absolute, out var url)
        && url.AbsoluteUri.Length <= PostLink.MaxUrl && !site.Has(url) ? url.AbsoluteUri : null;

    /// <summary>Called before saving a created or updated post: queues the page of a published one's first link when that changed.</summary>
    public async Task Sync(Post post, CancellationToken ct)
    {
        var url = instance.Enabled(Feature) && post is { Status: "published", Kind: "post", QuoteOfId: null } ? First(post.Body) : null;
        if (url is not null && await HasImages(post.Id, ct)) url = null;
        var current = await db.PostLinks.Where(l => l.PostId == post.Id).Select(l => l.Url).SingleOrDefaultAsync(ct);
        if (url == current) return;
        if (current is not null) await Remove(post.Id, ct);
        if (url is not null) db.PostLinks.Add(new PostLink { PostId = post.Id, Url = url });
    }

    // As this save leaves them: loading keeps what it has already changed.
    private async Task<bool> HasImages(Guid postId, CancellationToken ct)
    {
        await db.MediaObjects.Where(m => m.PostId == postId && !m.OfLink).LoadAsync(ct);
        return db.MediaObjects.Local.Any(m => m.PostId == postId && !m.OfLink && m.DeletedAt is null);
    }

    /// <summary>Removes a post's card. The job may be saving it at this moment: deleting the row first waits for its picture.</summary>
    public async Task Remove(Guid postId, CancellationToken ct)
    {
        await db.PostLinks.Where(l => l.PostId == postId).ExecuteDeleteAsync(ct);
        var now = time.GetUtcNow();
        await db.MediaObjects.Where(m => m.PostId == postId && m.OfLink && m.DeletedAt == null).ExecuteUpdateAsync(set => set.SetProperty(m => m.DeletedAt, now), ct);
    }

    /// <summary>Readable posts' cards by post id, in one query. One whose page is still being read has no title yet.</summary>
    public async Task<IReadOnlyDictionary<Guid, LinkDto>> ForPosts(IReadOnlyCollection<Guid> postIds, Actor viewer, CancellationToken ct)
    {
        var since = time.GetUtcNow() - Pending;
        var links = await db.PostLinks.AsNoTracking().Where(l => postIds.Contains(l.PostId) && (l.Title != null || l.QueuedAt > since))
            .Select(l => new { Link = l, Image = db.MediaObjects.FirstOrDefault(m => m.PostId == l.PostId && m.OfLink && m.DeletedAt == null) })
            .ToListAsync(ct);
        return links.ToDictionary(l => l.Link.PostId, l => new LinkDto(l.Link.Url, l.Link.Title, l.Link.Description, l.Link.Site, l.Image is { } image ? media.View(image, viewer) : null));
    }
}
