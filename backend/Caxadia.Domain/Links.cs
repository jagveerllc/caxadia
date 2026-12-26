namespace Caxadia.Domain;

// The page that a short post's first link leads to. LinkPreviewJob reads it after the post was saved, and removes the row
// when there is nothing to show. Its picture is a MediaObject of the post, marked OfLink.
public sealed class PostLink
{
    public const int MaxUrl = 2000, MaxTitle = 200, MaxDescription = 300, MaxSite = 255;

    public Guid PostId { get; set; }
    public string Url { get; set; } = "";
    public DateTimeOffset QueuedAt { get; set; }
    // Set before the page is read, so one that takes the process down isn't tried again.
    public DateTimeOffset? StartedAt { get; set; }
    // Null until the page was read.
    public string? Title { get; set; }
    public string Description { get; set; } = "";
    // The host that answered, after redirects.
    public string Site { get; set; } = "";
}
