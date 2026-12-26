namespace Caxadia.Domain;

// A profile @mentioned in a published post or article body. A row exists only for a profile that can read the post;
// it is recomputed whenever the post is published or its published body changes.
public sealed class Mention
{
    public Guid PostId { get; set; }
    public string ProfileId { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}
