namespace Caxadia.Domain;

// A data export: a ZIP of a person's own account (Kind account) or, for a team Owner, of the team
// (Kind team, WorkspaceId set). A background job builds it; only the person who asked can download it, until it expires.
public sealed class Export
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string RequestedById { get; set; } = "";
    // account or team.
    public string Kind { get; set; } = "account";
    public Guid? WorkspaceId { get; set; }
    // pending, ready, failed or expired.
    public string State { get; set; } = "pending";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReadyAt { get; set; }
    // When the file is deleted (Retention:ExportDays after it was ready); null keeps it.
    public DateTimeOffset? ExpiresAt { get; set; }
    // With an object store, the prefix its parts' keys start with; null while pending, and for a file kept as ExportBlob rows.
    public string? StorageKey { get; set; }
    public long? ByteLength { get; set; }
    // How many parts the file is stored in; null while pending.
    public int? Parts { get; set; }
    // How many times a build has started. Counted before the build, so one that takes the process down counts too.
    public int Attempts { get; set; }
}

// One part of an Export's ZIP with Storage:Provider=database, numbered from 0.
public sealed class ExportBlob
{
    public Guid ExportId { get; set; }
    public int Part { get; set; }
    public byte[] Bytes { get; set; } = [];
}
