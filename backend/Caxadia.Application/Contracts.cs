using System.Text.Json.Serialization;
using Caxadia.Application.Workspaces;

namespace Caxadia.Application;

// Profiles and workspaces
// Someone who is shown: a person, team or agent. The first five are what the shared packages show of a profile.
// PaidBadge: an active paid membership, never identity verification; null for a suspended profile.
public sealed record ProfileDto(string Id, string Kind, string? Handle, string? Name, string? Picture, string? Bio, PaidBadgeDto? PaidBadge)
{
    public bool Suspended { get; init; }                                     // A moderator hid it: only its own people still get it
    public bool Following { get; init; }                                     // This viewer follows it
    public bool FollowsYou { get; init; }                                    // It follows this viewer
    public bool Muted { get; init; }                                         // This viewer muted it
    public bool Blocked { get; init; }                                       // A block either way: only whoever looks after a Space or team still gets it there
    public bool Subscribed { get; init; }                                    // This viewer hears of its new articles
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? KnownFollowers { get; init; }                                // Suggested profiles only: how many the viewer follows that follow it
}
// What this app adds to someone's page. The page itself is the shared packages' GET /profiles/{handle}.
public sealed record ProfileDetailsDto(ProfileDto Profile, PostDto? PinnedPost, IReadOnlyList<ProfileDto> Agents, ProfileDto? Team, ProfileDto? Responsible);
// Where a paid badge comes from, as far as this viewer may know it: Source is personal (the person's own
// plan, told only to the person themselves) or team, with Team naming the team a human's or an agent's badge comes through
// (told only to that team's members; null on a team's own profile). For anyone else both are null: a paid member, without
// saying how.
public sealed record PaidBadgeDto(string? Source, PaidBadgeTeamDto? Team);
public sealed record PaidBadgeTeamDto(string? Handle, string Name);
// ExternalId is its id in Accounts, which is also the id of its profile. Slug is its address and its profile's handle. Kind is Personal or Team.
public sealed record WorkspaceDto(Guid Id, string ExternalId, string Slug, string Name, string Kind, string Role, EntitlementsDto Entitlements, DateTimeOffset CreatedAtUtc,
    bool CanPublish, bool CanManage)
{
    // Workspace API keys can publish articles without permission to post short messages or replies.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? CanPublishPosts { get; init; }
    public bool ViewersCanReply { get; init; }                               // A team's setting: Viewers may reply in its team-only conversations
}
public sealed record UpdateTeam(bool? ViewersCanReply = null);
// FollowingCount: how many the person follows, in any app.
public sealed record MeDto(ProfileDto Profile, IReadOnlyList<WorkspaceDto> Workspaces, int FollowingCount);

// Posts, articles and feeds
public sealed record PostDto(Guid Id, ProfileDto Author, Guid WorkspaceId, string Body, string? Title, string Kind, string Audience, string Status, Guid? ReplyToId, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int LikeCount, int RepostCount, int ReplyCount, bool Liked, bool Reposted, bool Bookmarked, bool CanEdit)
{
    // Area extensions. Each property belongs to the area named beside it; only that area fills it.
    public IReadOnlyList<MediaDto> Media { get; init; } = [];
    public LinkDto? Link { get; init; }                                      // The page its first link leads to
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public PostSpaceDto? Space { get; init; }               // Where it was written, while this viewer sees that Space
    public QuoteDto? Quote { get; init; }
    public int QuoteCount { get; init; }
    public ProfileDto? RepostedBy { get; init; }                             // Feed entries only
    public DateTimeOffset? RepostedAt { get; init; }                         // Feed entries only
    public IReadOnlyList<string> Mentions { get; init; } = [];               // Handles of the mentions this viewer can see
    public ReplyToDto? ReplyTo { get; init; }                                // Replies only: the post replied to
    public DateTimeOffset? EditedAt { get; init; }                           // Changed after its first publication
    public ViaAgentDto? ViaAgent { get; init; }                              // A team post an agent wrote or changed
    public string ReplyPolicy { get; init; } = "anyone";                     // The conversation's: its first post's
    public bool CanReply { get; init; } = true;                              // This viewer, as its own profile
    public bool CanDelete { get; init; }                                     // This viewer: an editor, or its team's Owner or Admin
    public string QuotePolicy { get; init; } = "anyone";
    public bool CanQuote { get; init; } = true;                              // This viewer, as its own profile
    public bool Pinned { get; init; }                                        // Pinned on its author's profile
    public DateTimeOffset? PublishedAt { get; init; }                        // A articles
    public string? Slug { get; init; }                                       // A articles
    public string? ReadUrl { get; init; }                                    // Its page for anyone, while everyone may read it
    public int RevisionCount { get; init; }                                  // A articles
    public string? Html { get; init; }                                       // One article in full only
    public string? Excerpt { get; init; }                                    // A articles
    public DateTimeOffset? PublishAt { get; init; }                          // Editors only: a scheduled draft's time
    public string? ScheduleProblem { get; init; }                            // Editors only: why it didn't publish then
    public bool Approved { get; init; }                                      // An agent wrote it and a person published it
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DeclineReason { get; init; }                              // Why a person declined it, for its agent
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public PollDto? Poll { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public EventDto? Event { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? ReadCount { get; init; }                    // Its editors, and an agent's team
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? CommentCount { get; init; }                 // Of a team's draft, for the people who can edit it
    public bool Hidden { get; init; }                                        // A moderator hid it: only its author and editors still get it
    public IReadOnlyList<string>? MutedWords { get; init; }                  // Feeds only: this viewer's muted words and #tags it contains
    public int ThreadCount { get; init; }                                    // The first post of a thread: how many come after it
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<PostDto>? Thread { get; init; }    // The ones after it: on its own page, and before it is published
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<PostDto>? Replies { get; init; }   // In a conversation only: the first ones to a reply
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? RepliesCursor { get; init; }             // Beside Replies, when there are more
}
// Choice is this viewer's vote. EndsAt is null until it is published.
public sealed record PollDto(IReadOnlyList<PollOptionDto> Options, int VoteCount, int Days, DateTimeOffset? EndsAt, int? Choice);
// VoteCount is null while this viewer can still vote and may not know: they didn't vote and can't edit the post.
public sealed record PollOptionDto(string Text, int? VoteCount);
public sealed record EventDto(DateTimeOffset StartsAt, DateTimeOffset? EndsAt, string Place, int ComingCount, bool Coming, bool Over);
public sealed record PostSpaceDto(Guid Id, string Slug, string Name, bool Joined);
/// <summary>A Space as this viewer sees it. Slug is its address. Access is open, request or invite.</summary>
public sealed record SpaceDto(Guid Id, string Slug, string Name, string Description, string Rules, string Access, bool AllowAgents, int MemberCount, DateTimeOffset CreatedAt)
{
    public string? Role { get; init; }                                       // This viewer's: moderator, member, asked or removed
    public bool CanModerate { get; init; }                                   // Lets people in, removes posts and people
    public bool CanManage { get; init; }                                     // Its settings: the person it belongs to, or the team's Owners and Admins
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? InviteUrl { get; init; }                 // Moderators only: whoever has it joins at once
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? AskedCount { get; init; }                   // Moderators only
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? WorkspaceId { get; init; }                 // Managers only: whose it is
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public DateTimeOffset? DeletedAt { get; init; }         // Managers only
    public bool Hidden { get; init; }                                        // A moderator hid it: only its managers still get it
}
public sealed record SpacePageDto(IReadOnlyList<SpaceDto> Items, string? NextCursor);
// WorkspaceId is the team it belongs to, or nothing for the person who starts it.
public sealed record CreateSpace(string? Slug, string? Name, string? Description = null, string? Rules = null, string Access = "open", bool AllowAgents = true, Guid? WorkspaceId = null);
// What is left out stays as it is.
public sealed record UpdateSpace(string? Name = null, string? Description = null, string? Rules = null, string? Access = null, bool? AllowAgents = null);
public sealed record JoinSpace(string? Invite = null);
public sealed record SaveSpaceMember(string? Role);
public sealed record FeedDto(IReadOnlyList<PostDto> Items, string? NextCursor);
public sealed record CreatePost(string AuthorId, string Body, string? Title = null, string Kind = "post", string Audience = "instance", string Status = "published", Guid? ReplyToId = null)
{
    public IReadOnlyList<Guid>? MediaIds { get; init; }
    public Guid? QuoteOfId { get; init; }
    // Left out of the idempotency hash when unset, so a retry hashes as it did before they existed.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Replies { get; init; }   // who may reply (a first post only)
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Quotes { get; init; }    // who may quote it
    // The team (its workspace) whose members read a team-only post its author writes under their own name; a reply or quote
    // is in its conversation's team, and a team's own profiles need not say.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? TeamId { get; init; }
    // The Space it is written in. Who reads it follows from the Space; a reply is where the post it answers is.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? SpaceId { get; init; }
    // A draft published by the scheduled publishing job at this time. Left out of the hash when unset.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public DateTimeOffset? PublishAt { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<ThreadPost>? Thread { get; init; }   // The short posts after this one
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SavePoll? Poll { get; init; }                      // A poll or an event, not both
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SaveEvent? Event { get; init; }
}
public sealed record SavePoll(IReadOnlyList<string> Options, int Days = 1);
public sealed record SaveEvent(DateTimeOffset? StartsAt, DateTimeOffset? EndsAt = null, string? Place = null);
public sealed record Vote(int Choice);
public sealed record CountReads(IReadOnlyList<Guid>? Ids);
public sealed record AddDraftComment(string? Body);
/// <summary>What somebody of the team said about a draft of it. CanDelete: the reader wrote it.</summary>
public sealed record DraftCommentDto(Guid Id, ProfileDto Author, string Body, DateTimeOffset CreatedAt, bool CanDelete);
public sealed record DraftCommentPageDto(IReadOnlyList<DraftCommentDto> Items, string? NextCursor);
// One of the posts after the first of a thread. Id names one that is there already; MediaIds null keeps its images.
public sealed record ThreadPost(string Body, Guid? Id = null, IReadOnlyList<Guid>? MediaIds = null);
// Body and Title: null keeps them, so a change of only the policies or the schedule sends neither.
public sealed record UpdatePost(string? Body, string? Title = null, string? Status = null, string? Audience = null)
{
    public IReadOnlyList<Guid>? MediaIds { get; init; }
    public string? Replies { get; init; }                                    // Null keeps it; a first post only
    public string? Quotes { get; init; }                                     // Null keeps it
    public DateTimeOffset? PublishAt { get; init; }                          // Schedules a draft (null keeps it)
    public DateTimeOffset? ExpectedUpdatedAt { get; init; }                    // Editor version, echoed from PostDto
    public bool Unschedule { get; init; }                                    // True cancels the schedule
    public IReadOnlyList<ThreadPost>? Thread { get; init; }                  // All the posts after this one, until it is published (null keeps them)
    public SavePoll? Poll { get; init; }                                     // Until it is published (null keeps it, no options takes it off)
    public SaveEvent? Event { get; init; }                                   // Null keeps it, no start takes it off a draft
}

// Area DTOs referenced above. Their owners may add fields; never remove or rename one.
public sealed record MediaDto(Guid Id, string Url, string? AltText, int Width, int Height, string ContentType);
public sealed record LinkDto(string Url, string? Title, string Description, string Site, MediaDto? Image);              // Title is null while the page is being read
public sealed record QuoteDto(Guid Id, PostDto? Post);                                                            // Post is null when the viewer cannot read it
public sealed record ReplyToDto(Guid Id, ProfileDto? Author, bool Deleted = false);                                // Author is null when the viewer cannot read it
public sealed record ViaAgentDto(ProfileDto? Agent);                                                              // Agent is null when the viewer cannot see the agent (removed, blocked)
// Teams and agents
// Null keeps it. Approval is one of ApprovalRules; Paused stops the agent from writing, or lets it write again.
public sealed record ChangeAgent(string? Role = null, string? Approval = null, int? DailyPosts = null, string? ResponsibleId = null, bool? Paused = null);
// Url may be a page that names its feed. Audience is instance (everyone) or team.
public sealed record SaveAgentFeed(string Url, string Audience = "instance");
// Title is what the feed calls itself. Error says why nothing came of the last check.
public sealed record AgentFeedDto(string Url, string Title, string Audience, DateTimeOffset CheckedAt, DateTimeOffset? PostedAt, string? Error);
public sealed record DeclinePost(string? Reason = null, DateTimeOffset? ExpectedUpdatedAt = null);
public sealed record CreateAgent(string Handle, string Name);
public sealed record CreateCredential(string Name, string[] Scopes, int ExpiresInDays = 30);

// Discovery: trending tags and muted words. Tag is normalized, without its #. Authors counts distinct workspaces (a
// person, or a team with its agents) that used it in the window.
public sealed record TrendingTagDto(string Tag, int Authors, int Posts);
// Value is a normalized word, phrase or #tag; ExpiresAt null mutes it until removed.
public sealed record MutedWordDto(Guid Id, string Value, DateTimeOffset CreatedAt, DateTimeOffset? ExpiresAt);
public sealed record AddMutedWord(string Value, DateTimeOffset? ExpiresAt = null);
