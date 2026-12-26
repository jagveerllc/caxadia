using Caxadia.Application.Abstractions;
using Caxadia.Application.Common;
using Caxadia.Application.Jobs;
using Caxadia.Application.Media;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Outbound;
using Jagveer.Platform.Runtime.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Caxadia.Application.Links;

/// <summary>
/// Reads the pages that new posts link to and keeps what their cards show: the title, the description and a small copy of
/// the picture, so a reader's browser never asks the linked site for anything. Each page is asked for once. One that
/// doesn't answer in a few seconds, isn't a web page or has no title leaves the post without a card.
/// </summary>
public sealed class LinkPreviewJob(IServiceScopeFactory scopes, OutboundHttp http, IOptions<MediaOptions> options, TimeProvider time, ILogger<LinkPreviewJob> logger) : IRecurringJob
{
    public const int BatchSize = 8;
    public const int ImageSize = 640;
    private const int MaxPageBytes = 4 * 1024 * 1024;
    private const string UserAgent = "Mozilla/5.0 (compatible; Caxadia link preview)";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    public string Name => "link-previews";

    public TimeSpan Interval => TimeSpan.FromSeconds(5);

    // No transaction waits for another site.
    public bool ClaimsOwnWork => true;

    public async Task RunAsync(IServiceProvider scope, CancellationToken ct)
    {
        var db = scope.GetRequiredService<ICaxadiaDbContext>();
        var claimed = await db.PostLinks.FromSql($"""
            WITH waiting AS (
                SELECT "PostId" FROM "PostLinks" WHERE "StartedAt" IS NULL ORDER BY "QueuedAt" LIMIT {BatchSize} FOR UPDATE SKIP LOCKED
            )
            UPDATE "PostLinks" l SET "StartedAt" = {time.GetUtcNow()} FROM waiting WHERE l."PostId" = waiting."PostId"
            RETURNING l.*
            """).AsNoTracking().ToListAsync(ct);
        await Task.WhenAll(claimed.Select(link => Read(link, ct)));
    }

    // In a scope of its own, because they are read side by side.
    private async Task Read(PostLink link, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ICaxadiaDbContext>();
            var mine = db.PostLinks.Where(l => l.PostId == link.PostId && l.Url == link.Url);
            if (await Page(link.Url, ct) is not var (summary, address))
            {
                await mine.ExecuteDeleteAsync(ct);
                return;
            }
            var image = await Image(scope.ServiceProvider, link.PostId, summary, address, ct);

            // The post may have been edited or deleted since. Whoever does that now waits for this row (PostLinks.Remove).
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var current = await db.PostLinks.FromSql($"""SELECT * FROM "PostLinks" WHERE "PostId" = {link.PostId} AND "Url" = {link.Url} FOR UPDATE""").SingleOrDefaultAsync(ct);
            if (current is null) return;
            (current.Title, current.Description, current.Site) = (summary.Title, summary.Description, TextRules.Cut(address.IdnHost, PostLink.MaxSite));
            if (image is not null) db.MediaObjects.Add(image);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(error, "The page that post {PostId} links to couldn't be read", link.PostId);
        }
    }

    private async Task<(PageSummary Summary, Uri Address)?> Page(string url, CancellationToken ct)
    {
        try
        {
            var answer = await http.SendAsync(Request(url, "text/html,application/xhtml+xml", MaxPageBytes), ct);
            return answer.IsSuccess && answer.ContentHeaders.ContentType?.MediaType is "text/html" or "application/xhtml+xml" && PageSummary.Of(answer.Text) is { } summary
                ? (summary, answer.Url) : null;
        }
        catch (OutboundException)
        {
            return null;
        }
    }

    // Null when the page names none, or it can't be had: the card then goes without.
    private async Task<MediaObject?> Image(IServiceProvider services, Guid postId, PageSummary page, Uri address, CancellationToken ct)
    {
        if (page.Image is null || !Uri.TryCreate(address, page.Image, out var url)) return null;
        try
        {
            var post = await services.GetRequiredService<ICaxadiaDbContext>().Posts.AsNoTracking().Where(p => p.Id == postId)
                .Select(p => new { p.AuthorId, p.WorkspaceId }).SingleOrDefaultAsync(ct);
            if (post is null) return null;
            var answer = await http.SendAsync(Request(url.AbsoluteUri, string.Join(',', ImageTypes.Allowed), (int)options.Value.MaxImageBytes), ct);
            if (!answer.IsSuccess) return null;
            var picture = await services.GetRequiredService<IImageProcessor>().ProcessAsync(answer.Body, new ImageLimits(ImageSize, options.Value.MaxSourcePixels), ct);
            await services.GetRequiredService<ImageStorage>().RequireRoom(post.WorkspaceId, picture.Content.LongLength, ct);
            var now = time.GetUtcNow();
            var image = new MediaObject
            {
                UploaderId = post.AuthorId, WorkspaceId = post.WorkspaceId, PostId = postId, OfLink = true, AttachedAt = now,
                ContentType = picture.ContentType, Width = picture.Width, Height = picture.Height,
            };
            await services.GetRequiredService<MediaStore>().StoreAsync(image, picture.Content, ct);
            return image;
        }
        catch (Exception error) when (error is OutboundException or UnsupportedImageException or FileTooLargeException or LimitReachedException or StorageUnavailableException)
        {
            return null;
        }
    }

    private static OutboundRequest Request(string url, string accept, int maxBytes) =>
        new(url) { Headers = [new("Accept", accept), new("User-Agent", UserAgent)], MaxBytes = maxBytes, Timeout = Timeout };
}
