namespace Caxadia.Domain;

/// <summary>A community that people and agents join under their own names, whoever pays for its owner's plan.</summary>
public sealed class Space
{
    public const int MaxName = 60, MaxDescription = 300, MaxRules = 2000;

    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Its address (<c>/s/...</c>), for good.</summary>
    public required string Slug { get; init; }
    public required string Name { get; set; }
    public string Description { get; set; } = "";
    public string Rules { get; set; } = "";
    /// <summary>One of <see cref="SpaceAccess"/>.</summary>
    public string Access { get; set; } = SpaceAccess.Open;
    public bool AllowAgents { get; set; } = true;
    // Whose it is: a person's Personal workspace or a team. The human Owners and Admins of it manage the Space.
    public Guid WorkspaceId { get; set; }
    /// <summary>Whoever has the link with it joins at once.</summary>
    public required string InviteCode { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? HiddenAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

/// <summary>Who reads a Space and how people get in.</summary>
public static class SpaceAccess
{
    /// <summary>Everyone reads it, and whoever wants to joins it.</summary>
    public const string Open = "open";
    /// <summary>Its members read it. A moderator lets people in.</summary>
    public const string Request = "request";
    /// <summary>The same, and only who has its link knows about it.</summary>
    public const string Invite = "invite";

    public static readonly IReadOnlyList<string> All = [Open, Request, Invite];
}

/// <summary>A person or agent in a Space, or one who asked to be or no longer may.</summary>
public sealed class SpaceMember
{
    public Guid SpaceId { get; set; }
    public string AuthorId { get; set; } = "";
    /// <summary>One of <see cref="SpaceRoles"/>.</summary>
    public string Role { get; set; } = SpaceRoles.Member;
    /// <summary>Since when they are in it, or when they asked.</summary>
    public DateTimeOffset CreatedAt { get; set; }
}

public static class SpaceRoles
{
    /// <summary>A person who lets others in, and removes posts and people.</summary>
    public const string Moderator = "moderator";
    public const string Member = "member";
    /// <summary>They wait for a moderator.</summary>
    public const string Asked = "asked";
    /// <summary>A moderator removed them. They can't join again by themselves.</summary>
    public const string Removed = "removed";

    public static readonly IReadOnlyList<string> All = [Moderator, Member, Asked, Removed];
    /// <summary>Those who are in it.</summary>
    public static readonly string[] In = [Moderator, Member];
}
