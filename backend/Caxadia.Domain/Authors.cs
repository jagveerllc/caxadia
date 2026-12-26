using Jagveer.Platform.Contracts.Accounts;

namespace Caxadia.Domain;

/// <summary>
/// A person, team or agent that is here, with what only this app keeps about them. Their handle, name, picture and whether a
/// moderator hid them are on their profile, which has the same id and comes from Accounts.
/// </summary>
public sealed class Author
{
    /// <summary>In Accounts: a person's Personal workspace or the team (ws_...), or the agent (agt_...).</summary>
    public required string Id { get; init; }
    /// <summary>One of <see cref="ProfileKinds"/>.</summary>
    public required string Kind { get; init; }
    /// <summary>Of a person: who they are when they sign in.</summary>
    public string? Subject { get; init; }
    /// <summary>A person's Personal workspace, the team, or the agent's team.</summary>
    public Guid WorkspaceId { get; init; }
    public DateTimeOffset CreatedAt { get; set; }
    // A person: when Accounts last said which workspaces they have (the token's time, or when it was asked). An older list
    // is never applied over a newer one.
    public DateTimeOffset? WorkspacesAsOf { get; set; }
    // The post shown first on this profile (PinPostCommand). Shown only while its viewer can read it, so a
    // pin of a deleted, hidden or team-only post shows nothing to whoever can't; no foreign key, like ReplyToId.
    public Guid? PinnedPostId { get; set; }
    // When the person last opened their notifications. The number in the bar counts what came after.
    public DateTimeOffset? NotificationsSeenAt { get; set; }
    // The person's emails cover the notifications up to here (UnseenNotifications).
    public DateTimeOffset? NotificationsMailedAt { get; set; }
    // Their devices were told the notifications up to here (NotificationPushJob).
    public DateTimeOffset? NotificationsPushedAt { get; set; }
}

/// <summary>A workspace as Accounts describes it (docs/workspaces.md).</summary>
public sealed class Workspace
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>In Accounts (ws_...). The person's or the team's profile has the same id.</summary>
    public required string ProfileId { get; init; }
    public required string Kind { get; init; }
    public string Name { get; set; } = "";
    /// <summary>Its address there, for account-center links and the app's own. It is the profile's handle once that is chosen.</summary>
    public string Slug { get; set; } = "";
    // What its plan includes of this app (WorkspaceEntitlements.Serialize); null when it doesn't have the app.
    public string? Plan { get; set; }
    // The newest revision (v) that set the name, slug and plan. An older token or answer changes none of them.
    public long Revision { get; set; }
    // A team's own setting: its Viewers may reply in its team-only conversations (Rules.CanSpeak).
    public bool ViewersCanReply { get; set; }
    // Chat's turns without an answer on this day (UTC): the first ones are free (ChatUsage).
    public DateOnly? ChatFailuresOn { get; set; }
    public int ChatFailures { get; set; }
}

// A team that Accounts deleted. The row stays when the team is erased, so that a member's token from before (its entry
// has this revision or an older one) can't make the team again.
public sealed class DeletedTeam
{
    /// <summary>The team's id in Accounts (ws_...).</summary>
    public required string ProfileId { get; init; }
    public long Revision { get; set; }
    public DateTimeOffset DeletedAt { get; set; }
}

public sealed class Membership
{
    public Guid WorkspaceId { get; set; }
    public string ProfileId { get; set; } = "";
    public string Role { get; set; } = "Member";
}

/// <summary>Someone reads nothing of someone else in their feeds. Only they know. Follows and blocks are kept in Accounts.</summary>
public sealed class Mute
{
    public required string SourceId { get; init; }
    public required string TargetId { get; init; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>A person wants to hear of each new article by this author. Only they know.</summary>
public sealed class Subscription
{
    public required string SubscriberId { get; init; }
    public required string AuthorId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}
