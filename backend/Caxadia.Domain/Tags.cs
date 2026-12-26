namespace Caxadia.Domain;

// A #hashtag in a published post or article. Tag is normalized (NFKC, lower case, without the #). Rows are
// recomputed whenever the post is published or its published text changes, and removed when it stops being published;
// who may read the post is decided by ContentAccess at read time, never here.
public sealed class PostTag
{
    public Guid PostId { get; set; }
    public string Tag { get; set; } = "";
}

// A word, phrase or #tag a person muted. Their feeds collapse posts that contain it, and show them on
// request. Value is normalized (NFKC, lower case, whitespace collapsed); a value starting with # is a tag and matches only
// posts with that tag. Expired rows are ignored and removed on the next change.
public sealed class MutedWord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ProfileId { get; set; } = "";
    public string Value { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
}
