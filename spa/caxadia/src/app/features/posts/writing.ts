import { signal } from '@angular/core';
import { AttachmentBuffer } from '@/features/media/media-attach';
import type { Post } from '@/api/types';
import { localInput } from './post-date';

/** The most posts of a thread, the first one included. The server refuses more. */
export const MAX_THREAD = 25;

const characters = new Intl.Segmenter(undefined, { granularity: 'grapheme' });

export function countCharacters(value: string): number {
  return [...characters.segment(value)].length;
}

/** Where a post may end, the best first: after a paragraph, a line, a sentence, a word. */
const ENDS = [/\n\s*\n/g, /\n/g, /(?<=[.!?…]["'”’)\]]*)\s/g, /\s/g];

/** Breaks a long text into posts of at most `limit` characters, where a reader would pause. */
export function splitText(text: string, limit: number): string[] {
  const posts: string[] = [];
  let rest = text.trim();
  for (;;) {
    const beyond = [...characters.segment(rest)][limit]?.index;
    if (beyond === undefined) return [...posts, rest];
    const fits = rest.slice(0, beyond + 1);
    // Not after a few words only because they are a paragraph: a word's end is good wherever it is.
    const end =
      ENDS.map((pattern) => [...fits.matchAll(pattern)].pop()?.index ?? 0).find(
        (index, i) => index > (i === ENDS.length - 1 ? 0 : fits.length / 3)
      ) ?? beyond;
    posts.push(rest.slice(0, end).trimEnd());
    rest = rest.slice(end).trimStart();
  }
}

/** One post as it is written: its text and its images. */
export class WrittenPost {
  readonly images = new AttachmentBuffer();
  private readonly text;

  /** `id` is that of a post the server already has: one of a draft's thread. */
  constructor(
    body = '',
    readonly id?: string
  ) {
    this.text = signal(body);
  }

  /** A signal behind it, so that a box on the page shows what something else put here. */
  get body(): string {
    return this.text();
  }
  set body(body: string) {
    this.text.set(body);
  }

  blank(): boolean {
    return !this.body.trim() && !this.images.items().length;
  }
}

/** A poll as it is written. The boxes that nothing was written in aren't options. */
export interface WrittenPoll {
  options: string[];
  days: number;
}

/** An event as it is written. Its times are what `datetime-local` holds: local, without a zone. */
export interface WrittenEvent {
  start: string;
  end: string;
  place: string;
}

const asks = (poll: WrittenPoll | null, event: WrittenEvent | null) =>
  JSON.stringify([poll, event]);
const NOTHING_ASKED = asks(null, null);
const optionsOf = (poll: WrittenPoll): string[] =>
  poll.options.map((option) => option.trim()).filter(Boolean);
const instant = (local: string): string | null => (local ? new Date(local).toISOString() : null);

/**
 * What a person is writing: a post, and those after it if it starts a thread. A new one can also have a poll or an event.
 */
export class Writing extends WrittenPost {
  readonly thread;
  readonly poll;
  readonly event;
  /** What the server has of these two. It is sent only what changed. */
  private asked = NOTHING_ASKED;

  constructor(
    thread: WrittenPost[] = [],
    poll: WrittenPoll | null = null,
    event: WrittenEvent | null = null,
    body = ''
  ) {
    super(body);
    this.thread = signal(thread);
    this.poll = signal(poll);
    this.event = signal(event);
  }

  override blank(): boolean {
    return super.blank() && !this.poll() && !this.event();
  }

  posts(): WrittenPost[] {
    return [this, ...this.thread()];
  }

  /** A post that is saved already, to go on with. A published poll stays as it is. */
  load(post: Post): void {
    this.body = post.body;
    this.takeQuestion({ event: post.event, poll: post.poll?.endsAt ? undefined : post.poll });
    this.asked = this.asks();
    this.images.load(post.media ?? []);
    this.thread.set(
      (post.thread ?? []).map((next) => {
        const written = new WrittenPost(next.body, next.id);
        written.images.load(next.media ?? []);
        return written;
      })
    );
  }

  /** The poll or event of a post, as somebody would have written it. */
  takeQuestion({ poll, event }: Pick<Post, 'poll' | 'event'>): void {
    if (poll)
      this.poll.set({ options: poll.options.map((option) => option.text), days: poll.days });
    if (event)
      this.event.set({
        start: localInput(new Date(event.startsAt)),
        end: event.endsAt ? localInput(new Date(event.endsAt)) : '',
        place: event.place,
      });
  }

  clear(): void {
    for (const post of this.posts()) post.images.clear();
    this.body = '';
    this.thread.set([]);
    this.poll.set(null);
    this.event.set(null);
    this.asked = NOTHING_ASKED;
  }

  /** Whether there is something to post, and nothing of it is too long. A post with an image may have no text. */
  complete(limit: number): boolean {
    const poll = this.poll();
    return (
      (!!this.body.trim() || this.images.ids().length > 0) &&
      (!poll || optionsOf(poll).length > 1) &&
      this.event()?.start !== '' &&
      this.posts().every((post) => countCharacters(post.body) <= limit)
    );
  }

  /** What the server takes. The boxes of a thread that nothing was written in aren't posts. */
  content() {
    const poll = this.poll(),
      event = this.event();
    return {
      body: this.body,
      mediaIds: this.images.ids(),
      // A poll without options and an event without a start take off what was there.
      ...(this.asks() === this.asked
        ? {}
        : {
            poll: { options: poll ? optionsOf(poll) : [], ...(poll ? { days: poll.days } : {}) },
            event: event
              ? { startsAt: instant(event.start), endsAt: instant(event.end), place: event.place }
              : { startsAt: null },
          }),
      thread: this.thread()
        .filter((post) => !post.blank())
        .map(({ id, body, images }) => ({ ...(id ? { id } : {}), body, mediaIds: images.ids() })),
    };
  }

  /** Everything that would be lost, to compare with later. */
  snapshot(): string {
    return JSON.stringify([
      this.asks(),
      ...this.posts().map(({ body, images }) => [
        body,
        images.items().map((image) => [image.key, image.altText.trim()]),
      ]),
    ]);
  }

  private asks(): string {
    return asks(this.poll(), this.event());
  }
}
