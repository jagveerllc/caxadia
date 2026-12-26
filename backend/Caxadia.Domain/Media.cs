namespace Caxadia.Domain;

// An uploaded image: unattached until a post or article takes it (PostId). Who may read it follows what it belongs to; the
// bytes are already re-encoded, so they carry no metadata. StorageKey is the object key with Storage:Provider=s3 or gcs; null means the bytes are a MediaBlob row.
public sealed class MediaObject
{
    public const int MaxAltTextCharacters = 1500;

    public Guid Id { get; set; } = Guid.NewGuid();
    // The actor's profile that uploaded it (a human or an agent; never a team profile), or for a link's picture the post's author.
    public string UploaderId { get; set; } = "";
    public Guid? PostId { get; set; }
    // The workspace whose storage it uses (the plan's storage_mb): the uploader's until a post takes it, then the
    // post's.
    public Guid WorkspaceId { get; set; }
    // The picture of the page that the post links to (PostLink), not one of the post's own images.
    public bool OfLink { get; set; }
    // Order within the post's media, from 0.
    public int Position { get; set; }
    public string ContentType { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public long ByteLength { get; set; }
    public string? StorageKey { get; set; }
    public string? AltText { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? AttachedAt { get; set; }
    // Removed from its post, or its post deleted. The cleanup job removes the bytes later.
    public DateTimeOffset? DeletedAt { get; set; }
    // Upload idempotency: a UUID key per uploader, and the SHA-256 of what was sent with it.
    public string? IdempotencyKey { get; set; }
    public string? RequestHash { get; set; }
}

// The bytes of a MediaObject with Storage:Provider=database, kept apart so media rows never load them.
public sealed class MediaBlob
{
    public Guid MediaId { get; set; }
    public byte[] Bytes { get; set; } = [];
}

// A durable tombstone. Only a committed entry for an unreferenced object authorizes its deletion. An upload writes one,
// due an hour later, before it stores the object, and removes it with the save that makes the image; an upload that dies
// in between leaves it for the cleanup job.
public sealed class PendingMediaDeletion
{
    public required string StorageKey { get; set; }
    // When it may be deleted from.
    public DateTimeOffset QueuedAt { get; set; }
}
