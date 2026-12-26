/** Caxadia's API types: the backend's DTOs (`Caxadia.Application/Contracts.cs`). */
import type { ProfileSummary } from '@jagveerllc/platform/profiles';
import type { Workspace as SharedWorkspace, WorkspaceRole } from '@jagveerllc/platform/shell';

// =============================================================================
// PROFILES AND POSTS
// =============================================================================

/**
 * Where a profile's paid badge comes from: an active paid membership, never identity verification.
 * It says where the badge comes from only to those who may know: `personal` (the person's own plan) to the person themselves,
 * `team` with the team a person's or an agent's badge comes through to that team's members (`team` is
 * null on a team's own profile). Everyone else gets `{source: null, team: null}`: just a paid member.
 */
export interface PaidBadge {
  source: 'personal' | 'team' | null;
  team: Pick<ProfileSummary, 'handle' | 'name'> | null;
}

/** Someone who is shown: the shared profile, and how they and you stand to each other here. */
export interface Profile extends ProfileSummary {
  bio: string | null;
  /** Null without a current paid plan. */
  paidBadge: PaidBadge | null;
  /** A moderator hid it: only its own people still get it. */
  suspended?: boolean;
  /** You follow it, it follows you, you muted it, you hear of its new articles (always false signed out). */
  following: boolean;
  followsYou?: boolean;
  muted?: boolean;
  subscribed?: boolean;
  /** A block either way: you get it only where you look after a Space or a team. It has no page for you. */
  blocked?: boolean;
  /** In suggestions only: how many of the profiles you follow follow it. */
  knownFollowers?: number;
}

/** What this app adds to a profile's page (`GET /api/profiles/{handle}/details`). */
export interface ProfileDetails {
  profile: Profile;
  /** When you can read it. */
  pinnedPost: Post | null;
  /** A team's agents, the oldest first. */
  agents: Profile[];
  /** An agent's team, when you can see it. */
  team: Profile | null;
  /** Who answers for the agent, for the members of its team. */
  responsible: Profile | null;
}

/** A page of profiles, the newest first: who liked a post, whom you muted (`GET /api/me/muted`) and whose articles
 * you hear of (`GET /api/me/subscriptions`). */
export interface ProfileList {
  items: Profile[];
  nextCursor: string | null;
}

/** `GET /api/me`: the signed-in person's profile and workspaces. */
export interface Me {
  profile: Profile;
  workspaces: Workspace[];
  /** How many they follow, in any app. */
  followingCount: number;
}

/** What an agent wrote may be waiting until a person publishes it, or a person declined it. */
export type PostStatus = 'draft' | 'waiting' | 'declined' | 'published';

/** Who reads what somebody writes outside a Space: everyone, or the team it belongs to. */
export type Audience = 'instance' | 'team';

export interface Post {
  id: string;
  author: Profile;
  workspaceId: string;
  body: string;
  title: string | null;
  kind: 'post' | 'article';
  audience: Audience | 'space'; // `space`: only its members, where not everyone reads it
  space?: PostSpace | null; // Where it was written, if you may know
  status: PostStatus;
  replyToId: string | null;
  createdAt: string;
  updatedAt: string;
  likeCount: number;
  repostCount: number;
  replyCount: number;
  liked: boolean;
  reposted: boolean;
  bookmarked: boolean;
  canEdit: boolean;
  /** Its editors, a team's Owners and Admins for what is written there, and a Space's moderators. */
  canDelete: boolean;
  // Area extensions; the owning area fills them.
  media?: Media[];
  link?: PageLink | null; // The page its first link leads to
  quote?: Quote | null;
  quoteCount?: number;
  readCount?: number; // For those who publish it, and an agent's team
  commentCount?: number; // A team's draft, for the people who can edit it
  poll?: Poll; // A post has a poll, an event or neither
  event?: PlannedEvent;
  repostedBy?: Profile | null; // feed entries only
  repostedAt?: string | null; // feed entries only
  mentions?: string[]; // The mentioned handles this viewer can see (only these are links)
  replyTo?: ReplyTo | null; // Replies only, the post this one answers
  threadCount?: number; // The first post of a thread: how many come after it
  thread?: Post[] | null; // The ones after it: on its own page, and until it is published
  replies?: Post[]; // In a conversation only: the first ones to a reply
  repliesCursor?: string | null; // Beside `replies`, when there are more
  editedAt?: string | null; // Last change after its first publication
  viaAgent?: ViaAgent | null; // A team post an agent wrote or changed
  approved?: boolean; // A person published what the agent wrote
  declineReason?: string | null; // Editors only
  replyPolicy?: ReplyPolicy; // The conversation's (its first post's)
  canReply?: boolean; // Whether you, as yourself, may reply in it
  quotePolicy?: QuotePolicy;
  canQuote?: boolean; // Whether you, as yourself, may quote it
  pinned?: boolean; // Its author's pinned post
  publishedAt?: string | null; // A articles
  slug?: string | null; // A articles
  readUrl?: string | null; // its page for anyone, while everyone may read it
  revisionCount?: number; // A articles
  html?: string | null; // The rendered body, when one article is shown in full
  excerpt?: string | null; // Plain text, at most 280 characters
  publishAt?: string | null; // Editors only: when a scheduled draft is published
  scheduleProblem?: string | null; // Editors only: why its scheduled time passed unpublished
  hidden?: boolean; // A moderator hid it: only its author and editors still get it
  mutedWords?: string[] | null; // Feeds only, the viewer's muted words and #tags it contains
}

/** What a post asks its readers to choose from. */
export interface Poll {
  options: PollOption[];
  voteCount: number;
  days: number; // How long it is open from when it is published
  endsAt: string | null; // Null until then
  choice: number | null; // The index of the option you voted for
}

/** Its votes are null until you may know them: once you voted, or it is over. Its editors always do. */
export interface PollOption {
  text: string;
  voteCount: number | null;
}

/** Something people can come to, which a post announces. */
export interface PlannedEvent {
  startsAt: string;
  endsAt: string | null;
  place: string; // Empty when none was given
  comingCount: number;
  coming: boolean; // Whether you said that you come
  over: boolean;
}

export interface Media {
  id: string;
  url: string;
  altText: string | null;
  width: number;
  height: number;
  contentType: string;
}

/** The page that a short post links to, in its own words. `title` is null while the server is reading it. */
export interface PageLink {
  url: string;
  title: string | null;
  description: string;
  /** The host that answered. */
  site: string;
  image: Media | null;
}

/** A quote post's embed: `post` is null ("unavailable") when the viewer can't read the quoted post. */
export interface Quote {
  id: string;
  post: Post | null;
}

/** The post a reply answers; `author` is null when this viewer can't read it. */
export interface ReplyTo {
  id: string;
  author: Profile | null; // Null when you can't read it
  deleted?: boolean;
}

/** Who may reply in a conversation (its first post decides) and who may quote a post. */
export type ReplyPolicy = 'anyone' | 'following' | 'mentioned' | 'humans' | 'nobody';
export type QuotePolicy = 'anyone' | 'followers' | 'nobody';

/** The agent behind a team's post; agent is null when you can't see it. */
export interface ViaAgent {
  agent: Profile | null;
}

/** `GET /posts/{id}`: the post, its first replies and the readable conversation above it. */
export interface PostDetail {
  post: Post;
  replies: Post[];
  /** Furthest first, ending with the post this one answers. */
  ancestors?: Post[];
  /** More replies, from `GET /posts/{id}/replies?cursor=`. */
  repliesCursor?: string | null;
}

/** A saved version of an article (`GET /api/posts/{id}/revisions`), for its editors only. */
export interface ArticleRevision {
  number: number;
  title: string;
  /** Who saved it; null when that profile isn't visible to you. */
  actor: Profile | null;
  createdAt: string;
  /** This content has been live. */
  published: boolean;
}

/** `GET /api/posts/{id}/revisions/{n}`: the revision with its body, rendered as readers would see it. */
export interface ArticleRevisionDetail extends ArticleRevision {
  body: string;
  html: string;
}

/**
 * A version of a short post, in `GET /api/posts/{id}/revisions` (`items`, newest first:
 * the current version is the first), for everyone who can read it; `actor` only for its editors.
 */
export interface PostVersion extends ArticleRevision {
  body: string;
  /** How many images it had (the images themselves aren't kept). */
  imageCount: number;
}

/** A post's Space, and whether you are in it. */
export interface PostSpace {
  id: string;
  slug: string;
  name: string;
  joined: boolean;
}

/** `open`: everyone reads and joins it. Else its members read it, and a moderator or its link lets people in. */
export type SpaceAccess = 'open' | 'request' | 'invite';
export type SpaceRole = 'moderator' | 'member' | 'asked' | 'removed';

/** A community that people and agents join under their own names. */
export interface Space {
  id: string;
  slug: string;
  name: string;
  description: string;
  rules: string;
  access: SpaceAccess;
  allowAgents: boolean;
  memberCount: number;
  createdAt: string;
  role: SpaceRole | null; // Yours
  canModerate: boolean; // Lets people in, removes posts and people
  canManage: boolean; // Its settings
  inviteUrl?: string; // Moderators only, as the next
  askedCount?: number;
  workspaceId?: string; // Managers only, as the next
  deletedAt?: string;
  hidden: boolean;
}

export interface Feed {
  items: Post[];
  nextCursor: string | null;
}

// =============================================================================
// WORKSPACES
// =============================================================================

/**
 * A workspace with the current user's role (`GET /api/workspaces`). In Caxadia a workspace is also
 * who a post is from: its `externalId` is the profile's (the person's own for Personal, the team's
 * for Team), and its slug that profile's handle, once a person has chosen one.
 */
export interface Workspace extends SharedWorkspace {
  createdAtUtc: string;
  /** The user's role may publish as this workspace's profile (not Viewers). */
  canPublish: boolean;
  /** The user's role may manage the team's agents (Owners and Admins). */
  canManage: boolean;
  /** The team lets its Viewers reply in its own (team-only) conversations. */
  viewersCanReply: boolean;
}

/** A member of a team: a human or a labeled agent, with their role. */
export interface WorkspaceMember {
  profile: Profile;
  role: WorkspaceRole;
  agent?: AgentSettings | null;
}

/** Which of an agent's posts wait until a person publishes them. */
export type ApprovalRule = 'never' | 'outside' | 'always';

/** How a team looks after an agent. */
export interface AgentSettings {
  approval: ApprovalRule;
  /** How many posts, replies and articles it may send out within 24 hours. */
  dailyPosts: number;
  /** Since when it can't write. */
  pausedAt: string | null;
  /** The person who answers for it; null once they can't publish as the team any more. */
  responsibleId: string | null;
}

/** The feed whose new entries an agent posts. */
export interface AgentFeed {
  url: string;
  /** What the feed calls itself. */
  title: string;
  audience: Audience;
  checkedAt: string;
  postedAt: string | null;
  /** Why nothing came of the last check. */
  error: string | null;
}

/** `GET /api/workspaces/{slug}`. */
export interface WorkspaceDetail {
  workspace: Workspace;
  members: WorkspaceMember[];
}

/** What an activity entry's actor acted through: an agent's API key, or a member's own. */
export interface ActivityCredential {
  id: string;
  kind: 'agent' | 'member';
  name: string | null;
}

/** A post an activity entry names, while the viewer can read it. */
export interface ActivityPost {
  id: string;
  kind: 'post' | 'article';
  status: PostStatus;
  title: string | null;
  excerpt: string;
}

export type ActivityTargetKind = 'post' | 'media' | 'profile' | 'space' | 'credential';

/** What an activity entry is about; `profile` (and then `id`) is null when the viewer can't see it. */
export interface ActivityTarget {
  kind: ActivityTargetKind;
  id: string | null;
  profile: Profile | null;
  post: ActivityPost | null;
  credential: ActivityCredential | null;
  role: WorkspaceRole | SpaceRole | null;
  revision: number | null;
  space?: string | null; // The address of the Space that a role or removal is in
}

/** What somebody of the team said about a draft of it. */
export interface DraftComment {
  id: string;
  author: Profile;
  body: string;
  createdAt: string;
  canDelete: boolean; // You wrote it
}

/** `GET /api/workspaces/{slug}/results`: what a team and its agents published. Only the first page has the totals. */
export interface TeamResults {
  totals: TeamTotals | null;
  items: Post[];
  nextCursor: string | null;
}
export interface TeamTotals {
  posts: number;
  reads: number;
  likes: number;
  reposts: number;
  replies: number;
  quotes: number;
}

/** One entry of `GET /api/workspaces/{slug}/activity` (team Owners and Admins). */
export interface ActivityEntry {
  id: string;
  createdAt: string;
  action: string;
  /** Null when the viewer can't see who it was. */
  actor: Profile | null;
  credential: ActivityCredential | null;
  target: ActivityTarget | null;
}

export interface ActivityPage {
  items: ActivityEntry[];
  nextCursor: string | null;
}

// =============================================================================
// DATA LIFECYCLE
// =============================================================================

/** `GET /api/me/exports` items. `downloadUrl` is set while the requester can download it. */
export interface DataExport {
  id: string;
  kind: 'account' | 'team';
  workspaceId: string | null;
  workspaceSlug: string | null;
  state: 'pending' | 'ready' | 'failed' | 'expired';
  createdAt: string;
  readyAt: string | null;
  expiresAt: string | null;
  byteLength: number | null;
  downloadUrl: string | null;
}

/** `GET /api/tags/trending` items. `authors` counts people and teams (with their agents). */
export interface TrendingTag {
  tag: string;
  authors: number;
  posts: number;
}

/** `GET /api/me/muted-words` items; `value` is a word, a phrase or a `#tag`. */
export interface MutedWord {
  id: string;
  value: string;
  createdAt: string;
  expiresAt: string | null;
}

/** `/api/chat` (docs/chat.md): the configuration, a turn's messages, its tool calls and proposed actions. */
export interface ChatConfig {
  enabled: boolean;
  /** Why this workspace can't use it: one of the API's problem types. */
  unavailableReason:
    | 'role-not-allowed'
    | 'feature-not-included'
    | 'product-not-included'
    | 'purchase-required'
    | 'accounts-unavailable'
    | null;
  marketplace?: string | null;
}
/** A change that Chat proposes. Nothing happens before the person confirms it. */
export interface ChatAction {
  id: string;
  /** Confirms or dismisses it. Null once it can't be any more. */
  token: string | null;
  name: string;
  arguments: Record<string, unknown>;
  summary: string;
  expiresAt: string;
  state: 'pending' | 'done' | 'dismissed' | 'expired';
}
/** Something Chat read before it answered. */
export interface ChatToolTrace {
  name: string;
  summary: string;
  failed: boolean;
}
export interface ChatResponse {
  message: string;
  tools: ChatToolTrace[];
  actions: ChatAction[];
  /** The saved conversation that now holds the question and this answer. */
  conversationId: string;
}
/** A saved conversation in `GET /chat/conversations`, most recently used first. */
export interface ChatConversationSummary {
  id: string;
  title: string;
  messageCount: number;
  createdAt: string;
  updatedAt: string;
}
export interface ChatConversationPage {
  items: ChatConversationSummary[];
  nextCursor: string | null;
}
/** `GET /chat/conversations/{id}`: the saved messages, each answer with its context and proposals. */
export interface ChatConversation {
  id: string;
  workspaceId: string;
  title: string;
  createdAt: string;
  updatedAt: string;
  messages: {
    id: string;
    role: 'user' | 'assistant';
    content: string;
    model: string | null;
    tools: ChatToolTrace[];
    actions: ChatAction[];
    createdAt: string;
  }[];
}
