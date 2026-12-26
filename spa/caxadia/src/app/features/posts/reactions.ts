import { Injectable, inject } from '@angular/core';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import type { Post } from '@/api/types';

/** What a person says of a post with one press. `coming` is to the event it announces. */
export type Reaction = 'like' | 'repost' | 'bookmark' | 'coming';

/** The post with this reaction added or taken back, and its count with it (bookmarks are private: no count). */
function withReaction(post: Post, action: Reaction, on: boolean): Post {
  const step = on ? 1 : -1;
  switch (action) {
    case 'like':
      return { ...post, liked: on, likeCount: Math.max(0, post.likeCount + step) };
    case 'repost':
      return { ...post, reposted: on, repostCount: Math.max(0, post.repostCount + step) };
    case 'bookmark':
      return { ...post, bookmarked: on };
    case 'coming': {
      const { event } = post;
      if (!event) return post;
      const comingCount = Math.max(0, event.comingCount + step);
      return { ...post, event: { ...event, coming: on, comingCount } };
    }
  }
}

function isOn(post: Post, action: Reaction): boolean {
  switch (action) {
    case 'like':
      return post.liked;
    case 'repost':
      return post.reposted;
    case 'bookmark':
      return post.bookmarked;
    case 'coming':
      return !!post.event?.coming;
  }
}

/** Likes, reposts, bookmarks and who comes to an event, for every place that shows a post. */
@Injectable({ providedIn: 'root' })
export class Reactions {
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly saving = new Set<string>();

  /**
   * Turns a reaction on or off. The button and its count change at once through `show`, which gets
   * the change to make to the post as it is then; if saving fails, the change is taken back and the
   * error thrown. A second press while the first is being saved does nothing. Signed out, it signs in.
   */
  async toggle(
    post: Post,
    action: Reaction,
    show: (change: (post: Post) => Post) => void
  ): Promise<void> {
    if (!this.session.me()) return this.session.auth.login();
    const key = `${action}/${post.id}`,
      on = !isOn(post, action);
    if (this.saving.has(key)) return;
    this.saving.add(key);
    show((current) => withReaction(current, action, on));
    try {
      const path = `/posts/${post.id}/${action}`;
      if (on) await this.api.put(path);
      else await this.api.delete(path);
    } catch (e) {
      show((current) => withReaction(current, action, !on));
      throw e;
    } finally {
      this.saving.delete(key);
    }
  }
}
