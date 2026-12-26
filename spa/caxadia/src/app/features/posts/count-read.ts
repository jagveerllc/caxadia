import { DestroyRef, Directive, ElementRef, Injectable, inject, input } from '@angular/core';
import { onAccountChange } from '@/core/account-change';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import type { Post } from '@/api/types';

/** How long a post is on the screen before it counts as read, and how long reads wait to be sent together. */
const READ_MS = 2_000;
const SEND_MS = 10_000;
/** The server takes this many at once. */
const SEND_IDS = 100;

/** The posts read since the app was opened, each told to the server once. It keeps only how many did, never who. */
@Injectable({ providedIn: 'root' })
export class Reads {
  private readonly api = inject(Api);
  private readonly known = new Set<string>();
  private unsent: string[] = [];
  private timer?: ReturnType<typeof setTimeout>;

  constructor() {
    onAccountChange(() => {
      clearTimeout(this.timer);
      this.timer = undefined;
      this.unsent = [];
      this.known.clear();
    });
    // The last chance before the page may be closed.
    document.addEventListener('visibilitychange', () => {
      if (document.visibilityState === 'hidden') this.send();
    });
  }

  add(id: string): void {
    if (this.known.has(id)) return;
    this.known.add(id);
    this.unsent.push(id);
    this.timer ??= setTimeout(() => this.send(), SEND_MS);
  }

  private send(): void {
    clearTimeout(this.timer);
    this.timer = undefined;
    // One that doesn't arrive isn't worth a message.
    while (this.unsent.length)
      this.api
        .post('/posts/reads', { ids: this.unsent.splice(0, SEND_IDS) })
        .catch(() => undefined);
  }
}

/** Counts a post as read once it was in the middle of the screen for two seconds. Null counts nothing. */
@Directive({ selector: '[appCountRead]' })
export class CountRead {
  readonly post = input.required<Post | null>({ alias: 'appCountRead' });
  private readonly reads = inject(Reads);
  private readonly session = inject(Session);
  private timer?: ReturnType<typeof setTimeout>;

  constructor() {
    const observer = new IntersectionObserver(
      (entries) => {
        clearTimeout(this.timer);
        if (entries.at(-1)?.isIntersecting) this.timer = setTimeout(() => this.count(), READ_MS);
      },
      { rootMargin: '-20% 0px' }
    );
    observer.observe(inject<ElementRef<HTMLElement>>(ElementRef).nativeElement);
    inject(DestroyRef).onDestroy(() => {
      observer.disconnect();
      clearTimeout(this.timer);
    });
  }

  private count(): void {
    const post = this.post();
    // The server leaves out what doesn't count. Most of that isn't sent at all.
    if (post?.status !== 'published' || post.readCount !== undefined || !this.session.me()) return;
    if (document.visibilityState === 'visible') this.reads.add(post.id);
  }
}
