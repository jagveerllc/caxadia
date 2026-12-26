namespace Caxadia.Domain;

// A write quota's counter for one bucket (actor:{profileId}:writes, team:{workspaceId}:posts, ...) and one fixed window.
// Incremented atomically with INSERT ... ON CONFLICT, so every replica shares it; old windows are deleted
// by a job.
public sealed class RateCounter
{
    public string Key { get; set; } = "";
    public DateTimeOffset WindowStart { get; set; }
    public int Count { get; set; }
}
