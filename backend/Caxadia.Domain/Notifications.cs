namespace Caxadia.Domain;

public sealed class Notification
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string RecipientId { get; set; } = "";
    public string ActorId { get; set; } = "";
    public Guid? PostId { get; set; }
    public string Kind { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
    // The profile it was addressed to: the recipient itself, or the team profile or team agent it was fanned out from.
    public string AddresseeId { get; set; } = "";
    // The team this notification was delivered for (fanned out from its team profile or one of its agents), or null when
    // it was addressed to the recipient itself. Only current members of that team see it.
    public Guid? WorkspaceId { get; set; }
    // The Space it is about, for whoever moderates it (space_request), came in (space_accepted) or has it now (space_yours).
    public Guid? SpaceId { get; set; }
    // The group a like, repost or follow belongs to, which is the Id of the group's first
    // notification (so a row whose GroupId is its own Id started its group); null for the kinds that aren't grouped. A
    // group is one recipient's notifications of one kind about one post (a follow: one followed profile) from its first
    // one for NotificationRules.GroupSpan.
    public Guid? GroupId { get; set; }
}

// What a profile hears about (NotificationRules.PreferenceKinds). A row exists only for a kind that isn't the default
// (`everyone`).
public sealed class NotificationPreference
{
    public string ProfileId { get; set; } = "";
    public string Kind { get; set; } = "";
    // `following`: only from profiles the recipient follows (or, for a team's notifications, that its team profile or
    // agent follows); `off`: never.
    public string Audience { get; set; } = NotificationRules.Everyone;
}

public static class NotificationRules
{
    // A notification repeating one that the same recipient got from the same actor, of the same kind and about the same
    // post within this window is not made again: like, unlike, like notifies once.
    public static readonly TimeSpan RepeatWindow = TimeSpan.FromHours(24);
    // How long after its first notification a group takes new ones (Mastodon 4.3's grouped notifications use 12 hours).
    public static readonly TimeSpan GroupSpan = TimeSpan.FromHours(12);
    public static readonly IReadOnlySet<string> GroupedKinds = new HashSet<string> { "like", "repost", "coming", "follow" };
    // The kinds a profile can quiet, in the order the app lists them.
    public static readonly IReadOnlyList<string> PreferenceKinds = ["like", "repost", "follow", "mention", "conversation"];
    // What people are told outside the app too, on their devices and by email: somebody wants something from them, an
    // event they are coming to is at another time or place, an article they asked to hear of is out, a Space let them in or
    // is theirs now, or their export is ready.
    public static readonly IReadOnlyList<string> UrgentKinds = ["mention", "reply", "quote", "conversation", "event_changed", "article", "waiting", "comment", "space_request", "space_accepted", "space_yours", "export_ready"];
    public const string Everyone = "everyone", Following = "following", Off = "off";
    public static readonly IReadOnlyList<string> Audiences = [Everyone, Following, Off];
}
