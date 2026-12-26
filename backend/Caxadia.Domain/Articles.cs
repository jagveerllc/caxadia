namespace Caxadia.Domain;

// One saved version of an article's title and body: recorded when the article is created and on every
// save that changes either, numbered from 1 per article. Only the latest 200 are kept. Published is true once this
// content has been live.
// A short post's edit history uses the same rows (Title empty): its first edit records the version readers
// saw before it and the new one, each later edit the new one (PostHistory). ImageCount is how many images that version
// had (0 for articles, whose images aren't versioned).
public sealed class ArticleRevision
{
    public const int Kept = 200;

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PostId { get; set; }
    public int Number { get; set; }
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string ActorId { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public bool Published { get; set; }
    public int ImageCount { get; set; }
}
