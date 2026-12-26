import { DestroyRef, Injectable, effect, inject, signal, untracked } from '@angular/core';
import { DeviceDrafts } from '@jagveerllc/platform/auth';
import { onAccountChange } from '@/core/account-change';
import { WorkspaceService } from '@/core/workspaces';
import type { Post, QuotePolicy, ReplyPolicy, Workspace } from '@/api/types';
import { QUOTE_CHOICES, REPLY_CHOICES } from './interactions';
import { Writing, WrittenPost, type WrittenEvent, type WrittenPoll } from './writing';

/** What stays on the device: everything but the images. `thread` is the text of the posts after the first. */
type UnsentPost = Pick<ComposerDraft, 'body' | 'team' | 'replies' | 'quotes'> & {
  thread?: string[];
  poll?: WrittenPoll | null;
  event?: WrittenEvent | null;
};

/** What a box is for: a new post, or with one of these a reply, a quote, or one in a team's own conversations or a Space. */
export interface Place {
  replyTo?: string | null;
  quoteOf?: string;
  inTeam?: string | null;
  inSpace?: string;
}

/** Something unsent in a composer, with who sees it and how it stands with sending it. */
export class ComposerDraft extends Writing {
  /** `name` is the draft's on the device. */
  constructor(
    public workspaceId?: string,
    public authorId?: string,
    public name = '',
    unsent: Partial<Pick<UnsentPost, 'body' | 'poll' | 'event'>> & { thread?: WrittenPost[] } = {}
  ) {
    super(unsent.thread, unsent.poll, unsent.event, unsent.body);
  }
  override clear(): void {
    super.clear();
    this.fingerprint = '';
    this.error.set('');
  }
  /** The team whose members alone will read it, by workspace id; null for everyone. */
  team: string | null = null;
  replies: ReplyPolicy = 'anyone';
  quotes: QuotePolicy = 'anyone';
  readonly busy = signal(false);
  readonly error = signal('');
  requestKey = crypto.randomUUID();
  fingerprint = '';
}

/**
 * Keeps unsent posts, replies and quotes per publishing identity: in this tab across navigation with their images, and
 * without them on the device, for when the page is loaded again.
 */
@Injectable({ providedIn: 'root' })
export class PostDrafts {
  readonly buffers = new Map<string, ComposerDraft>();
  private readonly device = inject(DeviceDrafts);

  constructor() {
    const clear = () => {
      for (const buffer of this.buffers.values()) buffer.clear();
      this.buffers.clear();
    };
    onAccountChange(clear);
    const workspaces = inject(WorkspaceService);
    effect(() => {
      if (workspaces.status() !== 'ready') return;
      const current = workspaces.workspaces();
      untracked(() => {
        for (const [key, draft] of this.buffers) {
          if (
            !current.some(
              (w) => w.id === draft.workspaceId && w.externalId === draft.authorId && w.canPublish
            )
          ) {
            draft.clear();
            this.buffers.delete(key);
          }
        }
      });
    });
    inject(DestroyRef).onDestroy(clear);
  }

  /** What this identity has unsent in this place: from this tab, or what the device still has of it. */
  open(workspace: Workspace, place: Place = {}): ComposerDraft {
    const name = this.name(workspace, place);
    let draft = this.buffers.get(name);
    if (!draft) {
      draft = this.stored(workspace, name);
      this.buffers.set(name, draft);
    }
    return draft;
  }

  /** What is written goes on as another identity's, unless that one already has something unsent in this place. */
  move(from: Workspace, to: Workspace, place: Place): void {
    const draft = this.open(from, place);
    const name = this.name(to, place);
    if (
      !this.open(to, place)
        .posts()
        .every((post) => post.blank())
    )
      return;
    this.buffers.delete(draft.name);
    this.device.remove(draft.name);
    this.buffers.set(name, draft);
    Object.assign(draft, { workspaceId: to.id, authorId: to.externalId, name });
    this.keep(draft);
  }

  /** The text of a deleted post goes back into the box for a new one, below what is unsent there. */
  rewrite(workspace: Workspace, post: Post, team: string | null): void {
    const draft = this.open(workspace);
    draft.body = [draft.body.trim(), post.body].filter(Boolean).join('\n\n');
    if (!draft.poll() && !draft.event()) draft.takeQuestion(post);
    Object.assign(draft, {
      team,
      replies: post.replyPolicy ?? 'anyone',
      quotes: post.quotePolicy ?? 'anyone',
    });
    this.keep(draft);
  }

  private name({ id }: Workspace, { replyTo, quoteOf, inTeam, inSpace }: Place): string {
    const what = quoteOf
      ? `quote.${quoteOf}`
      : replyTo
        ? `reply.${replyTo}`
        : inTeam
          ? `conversation.${inTeam}`
          : inSpace
            ? `space.${inSpace}`
            : 'new';
    return `post.${what}.${id}`;
  }

  private stored(workspace: Workspace, name: string): ComposerDraft {
    const unsent = this.device.read<Partial<UnsentPost>>(name)?.value;
    const thread = Array.isArray(unsent?.thread) ? unsent.thread : [];
    const body = typeof unsent?.body === 'string' ? unsent.body : undefined;
    const draft = new ComposerDraft(workspace.id, workspace.externalId, name, {
      body,
      thread: thread.map((body) => new WrittenPost(String(body))),
      poll: unsent?.poll,
      event: unsent?.event,
    });
    if (unsent && body !== undefined) {
      if (typeof unsent.team === 'string') draft.team = unsent.team;
      draft.replies = REPLY_CHOICES.find((c) => c.value === unsent.replies)?.value ?? 'anyone';
      draft.quotes = QUOTE_CHOICES.find((c) => c.value === unsent.quotes)?.value ?? 'anyone';
    }
    return draft;
  }

  /** Stores what was just written, or forgets it once the box is empty. */
  keep(draft: ComposerDraft): void {
    const { name, body, team, replies, quotes } = draft;
    if (!name) return;
    const thread = draft.thread().map((post) => post.body);
    const poll = draft.poll(),
      event = draft.event();
    if (poll || event || [body, ...thread].some((text) => text.trim()))
      this.device.write(name, {
        body,
        team,
        replies,
        quotes,
        ...(thread.length ? { thread } : {}),
        ...(poll ? { poll } : {}),
        ...(event ? { event } : {}),
      } satisfies UnsentPost);
    else this.device.remove(name);
  }

  releaseEmpty(used: Set<ComposerDraft>): void {
    for (const [key, buffer] of this.buffers) {
      if (used.has(buffer) && !buffer.busy() && buffer.posts().every((post) => post.blank()))
        this.buffers.delete(key);
    }
  }
}
