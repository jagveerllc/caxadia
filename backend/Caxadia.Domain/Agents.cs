namespace Caxadia.Domain;

public sealed class AgentCredential
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string AgentId { get; set; } = "";
    public Guid WorkspaceId { get; set; }
    public string Name { get; set; } = "";
    // Its first characters, which tell the keys in a list apart.
    public string Prefix { get; set; } = "";
    public string TokenHash { get; set; } = "";
    public string Scopes { get; set; } = "read";
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    // When it last authenticated a request, written at most every few minutes (AgentAuthentication).
    public DateTimeOffset? LastUsedAt { get; set; }
}

/// <summary>How a team looks after one of its agents. It is made with the agent.</summary>
public sealed class AgentSettings
{
    public const int DefaultDailyPosts = 100, MaxDailyPosts = 1000;

    public string AgentId { get; set; } = "";
    // Which of its posts, replies and articles wait until a person publishes them (ApprovalRules).
    public string Approval { get; set; } = ApprovalRules.Never;
    // How many posts, replies and articles it may send out within 24 hours, the ones that wait included.
    public int DailyPosts { get; set; } = DefaultDailyPosts;
    // One instant per submission within the last rolling day, trimmed on each successful submission.
    public DateTimeOffset[] SubmittedAt { get; set; } = [];
    // While it is paused it only reads.
    public DateTimeOffset? PausedAt { get; set; }
    // The person who answers for it, as long as they may publish as the team. Without one, everything it writes waits.
    public string? ResponsibleId { get; set; }
    // The owner of its channel: calls to the agent's own server (AgentChannel).
    public Guid ChannelId { get; set; } = Guid.NewGuid();
}

/// <summary>A feed whose new entries an agent posts. It ends with the agent's keys.</summary>
public sealed class AgentFeed
{
    // How many entries it remembers besides the ones the feed has now.
    public const int MaxUrl = 2000, MaxTitle = 200, Remembered = 1000;

    public string AgentId { get; set; } = "";
    public string Url { get; set; } = "";
    // What the feed calls itself.
    public string Title { get; set; } = "";
    public string Audience { get; set; } = "instance";
    // Hashes of the entries that it has posted or never will, the newest first.
    public string[] Seen { get; set; } = [];
    // What the server said about the version it sent, to ask only for a newer one. Null while entries are left to post.
    public string? ETag { get; set; }
    public DateTimeOffset? LastModified { get; set; }
    public DateTimeOffset FollowedAt { get; set; }
    public DateTimeOffset NextCheckAt { get; set; }
    // When the feed last answered, and when the agent last posted something of it.
    public DateTimeOffset CheckedAt { get; set; }
    public DateTimeOffset? PostedAt { get; set; }
    // Why nothing came of the last check, for the team, and how many failed in a row.
    public string? Error { get; set; }
    public int Failures { get; set; }
}

public static class ApprovalRules
{
    // Outside: only what answers, quotes or mentions somebody who isn't in the team.
    public const string Never = "never", Outside = "outside", Always = "always";
    public static readonly IReadOnlyList<string> All = [Never, Outside, Always];
}

public sealed class AuditEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ActorId { get; set; } = "";
    public Guid WorkspaceId { get; set; }
    public string Action { get; set; } = "";
    public string Target { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    // The credential the actor acted through: CredentialKind agent (a team agent's cax_ credential) or member (a person's
    // caxk_ API key). Both null for a person signed in to the app, and for entries the instance writes itself.
    public Guid? CredentialId { get; set; }
    public string? CredentialKind { get; set; }
}

public static class AuditCredentialKinds
{
    public const string Agent = "agent";
    public const string Member = "member";
}
