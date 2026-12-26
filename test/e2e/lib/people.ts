// The people (lib/env.ts) as API clients, and the teams, agents and posts the specs
// make. Every name a spec creates carries a random suffix, so specs never depend on each other's data and can be re-run
// against a kept stack.
import { randomBytes, randomUUID } from 'node:crypto';
import { inAccounts, renew } from './accounts.ts';
import { Api, sleep } from './api.ts';
import { USERS, type User } from './env.ts';

export type Profile = {
  id: string;
  handle: string;
  name: string;
  kind: 'person' | 'agent' | 'team';
  following: boolean;
  picture: string | null;
};
export type Media = {
  id: string;
  url: string;
  altText: string | null;
  width: number;
  height: number;
  contentType: string;
};
export type Workspace = {
  id: string;
  /** Its ID in Accounts, and of the profile you publish as in it. */
  externalId: string;
  /** That profile's handle. */
  slug: string;
  name: string;
  kind: 'Personal' | 'Team';
  role: string;
  canPublish: boolean;
  canManage: boolean;
  viewersCanReply: boolean;
};
export type Post = {
  id: string;
  author: Profile;
  workspaceId: string;
  body: string;
  title: string | null;
  kind: 'post' | 'article';
  audience: 'instance' | 'team' | 'space';
  status: 'published' | 'draft';
  replyToId: string | null;
  canEdit: boolean;
  likeCount: number;
  repostCount: number;
  replyCount: number;
  liked: boolean;
  reposted: boolean;
  quote: { id: string; post: Post | null } | null;
  quoteCount: number;
  repostedBy: Profile | null;
  repostedAt: string | null;
  mentions: string[];
  media: Media[];
  publishedAt: string | null;
  slug: string | null;
  readUrl: string | null;
  revisionCount: number;
  html?: string | null;
  excerpt?: string | null;
  hidden?: boolean;
};
export type Feed = { items: Post[]; nextCursor: string | null };
export type Notification = {
  id: string;
  kind: string;
  actor: Profile;
  postId: string | null;
  createdAt: string;
  readAt: string | null;
  addresseeId: string;
  workspaceId: string | null;
  text: string;
  /** Several likes, reposts or follows. */
  group?: { count: number; actors: Profile[]; unread: number } | null;
};
export type NotificationPage = { items: Notification[]; nextCursor: string | null };

/** Lowercase letters and digits, for handles, team addresses and searchable text. */
export const suffix = (length = 6) =>
  [...randomBytes(length)].map((b) => 'abcdefghijklmnopqrstuvwxyz0123456789'[b % 36]).join('');

/** A unique, searchable marker for a spec's text: a leak check looks for it in every response. */
export const marker = (label: string) => `${label}${suffix(8)}`;

export type PostOptions = {
  as?: string;
  audience?: 'instance' | 'team';
  /** The team that alone reads a post under someone's own name. */
  teamId?: string;
  status?: 'published' | 'draft';
  kind?: 'post' | 'article';
  title?: string;
  replyToId?: string;
  quoteOfId?: string;
  mediaIds?: string[];
  poll?: { options: string[]; days?: number };
  event?: { startsAt: string; endsAt?: string; place?: string };
  spaceId?: string;
};

export class Person {
  readonly api: Api;
  profile!: Profile;
  workspaces: Workspace[] = [];

  constructor(readonly name: string) {
    this.api = new Api(name, { user: name });
  }

  get id(): string {
    return this.profile.id;
  }
  get handle(): string {
    return this.profile.handle;
  }
  get displayName(): string {
    return this.profile.name;
  }

  async load(): Promise<this> {
    const me = await this.api.ok('GET', '/me');
    this.profile = me.profile;
    this.workspaces = me.workspaces;
    return this;
  }

  /** Their next token, and so their workspaces as Accounts has them now. */
  refresh(): Promise<this> {
    renew(this.name);
    return this.load();
  }

  /** Publishes (201) as this person, or `as` a team or agent profile it may publish as. */
  async post(body: string, options: PostOptions = {}): Promise<Post> {
    return this.api.ok('POST', '/posts', this.postBody(body, options), 201);
  }
  /** The raw response of a publish that may be refused. */
  tryPost(body: string, options: PostOptions = {}) {
    return this.api.post<Post>('/posts', this.postBody(body, options));
  }
  private postBody(body: string, o: PostOptions) {
    return {
      authorId: o.as ?? this.id,
      body,
      audience: o.audience ?? 'instance',
      teamId: o.teamId,
      status: o.status ?? 'published',
      kind: o.kind ?? 'post',
      title: o.title,
      replyToId: o.replyToId,
      quoteOfId: o.quoteOfId,
      mediaIds: o.mediaIds,
      poll: o.poll,
      event: o.event,
      spaceId: o.spaceId,
    };
  }

  react(postId: string, kind: 'like' | 'repost' | 'bookmark', on = true) {
    return this.api.ok(on ? 'PUT' : 'DELETE', `/posts/${postId}/${kind}`, undefined, 204);
  }
  relate(handle: string, kind: 'follow' | 'block' | 'mute', on = true) {
    return this.api.ok(on ? 'PUT' : 'DELETE', `/profiles/${handle}/${kind}`, undefined, 204);
  }
  feed(query: Record<string, string | number | undefined> = {}) {
    return this.api.ok<Feed>('GET', `/feed?${new URLSearchParams(defined(query))}`);
  }
  notifications(query: Record<string, string | number | undefined> = {}) {
    return this.api.ok<NotificationPage>('GET', `/notifications?${new URLSearchParams(defined(query))}`);
  }
  /** The number in the bar: unread and newer than their last look at the list. */
  async news(): Promise<number> {
    return (await this.api.ok<{ count: number }>('GET', '/notifications/count')).count;
  }
}

const defined = (q: Record<string, string | number | undefined>) =>
  Object.fromEntries(
    Object.entries(q)
      .filter(([, v]) => v !== undefined)
      .map(([k, v]) => [k, String(v)])
  );

let everyone: Promise<Record<User, Person>> | null = null;

/** Everyone, signed in, with profiles loaded (once per worker). */
export function people(): Promise<Record<User, Person>> {
  everyone ??= (async () => {
    const entries = await Promise.all(USERS.map(async (name) => [name, await new Person(name).load()] as const));
    return Object.fromEntries(entries) as Record<User, Person>;
  })();
  return everyone;
}

export type Team = Workspace;

/** A team of `owner` and `members` made in Accounts, as the app shows it to its owner once everyone's token has it. */
export async function createTeam(owner: Person, label: string, members: [Person, string?][] = []): Promise<Team> {
  const slug = `${label}-${suffix(5)}`;
  const name = `${label[0]!.toUpperCase()}${label.slice(1)} ${slug.slice(-5)}`;
  const roles = Object.fromEntries(members.map(([member, role]) => [member.name, role ?? 'Member']));
  const { id } = await inAccounts<{ id: string }>('POST', '/teams', { name, slug, owner: owner.name, members: roles });
  for (const [member] of members) await member.refresh();
  await owner.refresh();
  return owner.workspaces.find((w) => w.externalId === id)!;
}

/** The team's first post for everyone. Until it has one, outsiders can't see its profile. */
export const introduce = (team: Team, by: Person) => by.post(marker('hello'), { as: team.externalId });

// Tokens are dated in whole seconds, and of two from the same second the app takes either as the newer. So the token with the
// change is made in the next one, or a browser that signed in just before could bring the old list back.
const nextSecond = () => sleep(1000 - (Date.now() % 1000));

/** Adds a person to the team, or changes their role. */
export async function setMember(team: Team, member: Person, role = 'Member'): Promise<void> {
  await inAccounts('PUT', `/workspaces/${team.externalId}/members/${member.name}`, { role });
  await nextSecond();
  await member.refresh();
}

export async function removeMember(team: Team, member: Person): Promise<void> {
  await inAccounts('DELETE', `/workspaces/${team.externalId}/members/${member.name}`);
  await nextSecond();
  await member.refresh();
}

export type Agent = Profile;
export type Credential = { id: string; token: string; api: Api };

export async function createAgent(manager: Person, team: Team, label = 'agent'): Promise<Agent> {
  const handle = `${label}-${suffix(5)}`;
  return manager.api.ok<Agent>(
    'POST',
    `/workspaces/${team.slug}/agents`,
    { handle, name: `Agent ${handle.slice(-5)}` },
    201
  );
}

/** A cax_ credential for the agent, with an API client that uses it. */
export async function credential(manager: Person, team: Team, agent: Agent, scopes: string[]): Promise<Credential> {
  const { secret, key } = await manager.api.ok(
    'POST',
    `/workspaces/${team.slug}/agents/${agent.id}/credentials`,
    { name: `e2e ${scopes.join('+')}`, scopes, expiresInDays: 1 },
    201
  );
  return { id: key.id, token: secret, api: new Api(`agent ${agent.handle}`, { bearer: secret }) };
}

export function revoke(manager: Person, team: Team, agent: Agent, credentialId: string) {
  return manager.api.ok(
    'DELETE',
    `/workspaces/${team.slug}/agents/${agent.id}/credentials/${credentialId}`,
    undefined,
    204
  );
}

/** An API key (caxk_) of the person for their Personal workspace, with an API client that uses it. */
export async function apiKey(owner: Person, scopes: string[]): Promise<Credential & { path: string }> {
  const path = `/workspaces/${owner.workspaces.find((w) => w.kind === 'Personal')!.slug}/api-keys`;
  const { secret, key } = await owner.api.ok(
    'POST',
    path,
    { name: `e2e ${scopes.join('+')}`, scopes: ['read', ...scopes], expiresInDays: 1 },
    201
  );
  return { path, id: key.id, token: secret, api: new Api(`API key ${key.id}`, { bearer: secret }) };
}

export const idempotencyKey = () => randomUUID();
