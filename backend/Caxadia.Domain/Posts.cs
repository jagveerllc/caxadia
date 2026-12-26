namespace Caxadia.Domain;

public sealed class Post
{
    /// <summary>The most a short post may have, counted as a reader does (grapheme clusters).</summary>
    public const int MaxShortCharacters = 500;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string AuthorId { get; set; } = "";
    public string ActorId { get; set; } = "";
    // The workspace it belongs to: its author's, or for a post a person wrote in a team's own conversations, that team's.
    public Guid WorkspaceId { get; set; }
    public string Body { get; set; } = "";
    public string? Title { get; set; }
    public string Kind { get; set; } = "post";
    // instance (everyone); team; or space, for the members of one that not everyone reads.
    public string Audience { get; set; } = "instance";
    // The Space it was written in. Its replies are in there too, a quote of it need not be.
    public Guid? SpaceId { get; set; }
    // published; draft (never a reply or quote); or, for what an agent wrote, waiting until a person publishes it, and
    // declined when they didn't.
    public string Status { get; set; } = "published";
    public Guid? ReplyToId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    // The last time its title, body or images changed after it was first published (null when never). Shown as
    // "Edited", so a post can't be rewritten after people reacted to it without saying so.
    public DateTimeOffset? EditedAt { get; set; }
    // The agent that wrote this team post or last changed it (null when only humans have). Shown on the post, so
    // a team's voice never hides an agent, and read by the feeds' humans-only and agents-only filters.
    public string? AgentId { get; set; }
    // The agent behind a post that waits for a person or was declined.
    public string Writer => AgentId ?? AuthorId;
    // The person who published what an agent wrote (until an agent changes it again), or what one said when they declined it.
    public string? ApprovedById { get; set; }
    public string? DeclineReason { get; set; }
    // Who may reply in the conversation this post starts (Interactions.ReplyPolicies), set on its first post
    // only; a reply follows its conversation's (ThreadRootId's) policy. Who may quote this post (QuotePolicies).
    public string ReplyPolicy { get; set; } = "anyone";
    public string QuotePolicy { get; set; } = "anyone";
    // The first post of the conversation a reply belongs to (null on that first post and on other non-replies).
    public Guid? ThreadRootId { get; set; }
    // Its place in a thread that was written in one go: 1 for the post after the first, and so on; 0 for the first one and
    // any other post. Until it is published the whole thread is changed through its first post (PostThreads).
    public int ThreadPosition { get; set; }
    public DateTimeOffset? HiddenAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public string? IdempotencyKey { get; set; }
    public string? RequestHash { get; set; }
    // The post this one quotes (no foreign key, like ReplyToId: a quote outlives a purged original and shows
    // it as unavailable).
    public Guid? QuoteOfId { get; set; }
    // Articles: set from the title at first publish, unique per author, never changed (/read/{handle}/{slug}).
    public string? Slug { get; set; }
    // Articles: a new article's first revision, inserted with the post (ArticleSaves); nothing reads it.
    public List<ArticleRevision> Revisions { get; set; } = [];
    // A draft due to be published at PublishAt (null when not scheduled). ScheduledPublishing
    // publishes it then as ScheduledById, through ScheduledCredentialId (an agent's credential or an API key;
    // null when signed in to the app) with that actor's rights at that moment. ScheduleProblem says why the last
    // scheduled publication didn't happen (it then stays a draft); cleared when scheduled again or published.
    public DateTimeOffset? PublishAt { get; set; }
    public string? ScheduledById { get; set; }
    public Guid? ScheduledCredentialId { get; set; }
    public string? ScheduleProblem { get; set; }
    // What it asks its readers, at most one of the two: to choose one of PollOptions within PollDays after it was published, or
    // to come to something. Their answers are reactions, of the kinds vote and coming.
    public string[]? PollOptions { get; set; }
    public int? PollDays { get; set; }
    public DateTimeOffset? PollEndsAt => PollDays is { } days ? PublishedAt?.AddDays(days) : null;
    public DateTimeOffset? EventAt { get; set; }
    public DateTimeOffset? EventEndsAt { get; set; }
    public string? EventPlace { get; set; }
    // One that doesn't say when it ends is over after three hours.
    public DateTimeOffset? EventOverAt => EventEndsAt ?? EventAt?.AddHours(3);
}

// How often others read a post. Nothing says who they were.
public sealed class PostReads
{
    public Guid PostId { get; set; }
    public int Count { get; set; }
}

// What somebody of the team says about a post or article of the team that isn't published. Publishing it deletes them.
public sealed class DraftComment
{
    public const int MaxCharacters = 1000;

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PostId { get; set; }
    public string AuthorId { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class Reaction
{
    public string ProfileId { get; set; } = "";
    public Guid PostId { get; set; }
    public string Kind { get; set; } = "like";                               // like, repost, bookmark, coming or vote
    // A vote's option in the poll, from 0.
    public int? Choice { get; set; }
    // When the reaction was made. A repost's time is its Following-feed activity time.
    public DateTimeOffset CreatedAt { get; set; }
}
