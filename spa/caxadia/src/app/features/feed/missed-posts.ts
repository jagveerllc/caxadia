import { Component, inject, input, resource } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api } from '@/core/api';
import type { Post } from '@/api/types';
import { ProfileNamePipe } from '@/core/profiles';

const LAST_VISIT_KEY = 'caxadia.home.visited';
/** Shorter than this it is still the same visit. */
const AWAY_MS = 8 * 60 * 60 * 1000;

/**
 * Notes on this device that Home is open now. After a while without it: when it was open before.
 * `returning` is for a page that was open all along, so that its next load still finds that out.
 */
export function visitHome(returning = false): string | null {
  try {
    const now = Date.now();
    const before = Number(localStorage.getItem(LAST_VISIT_KEY));
    const away = before > 0 && now - before >= AWAY_MS;
    if (!away || !returning) localStorage.setItem(LAST_VISIT_KEY, String(now));
    return away ? new Date(before).toISOString() : null;
  } catch {
    return null; // Storage may be unavailable (private browsing).
  }
}

const count = (value: number, one: string, many: string) =>
  value ? [`${value} ${value === 1 ? one : many}`] : [];

/** On top of Home after some time away: the posts there that others discussed or liked most. Nothing when there are none. */
@Component({
  selector: 'app-missed-posts',
  imports: [RouterLink, ProfileNamePipe],
  template: `
    @if (posts.hasValue() && posts.value().length) {
      <section class="context-card missed-posts" aria-labelledby="missed-title">
        <h2 id="missed-title">Since you were last here</h2>
        <ol class="card-list">
          @for (post of posts.value(); track post.id) {
            <li>
              <a [routerLink]="[post.kind === 'article' ? '/articles' : '/posts', post.id]"
                >{{ post.author | profileName }}: {{ excerpt(post) }}</a
              ><span class="sr-only">, </span><span>{{ reactions(post) }}</span>
            </li>
          }
        </ol>
      </section>
    }
  `,
})
export class MissedPosts {
  private readonly api = inject(Api);
  /** When they were here before. */
  readonly since = input.required<string>();
  readonly posts = resource({
    params: this.since,
    loader: async ({ params: since }) => {
      const { items } = await this.api.get<{ items: Post[] }>('/feed/highlights', { since });
      return items.filter((post) => this.reactions(post));
    },
  });

  protected excerpt(post: Post): string {
    const text = post.title ?? post.body;
    return text.length > 140 ? text.slice(0, 140) + '…' : text;
  }

  protected reactions(post: Post): string {
    return [
      ...count(post.replyCount, 'reply', 'replies'),
      ...count(post.likeCount, 'like', 'likes'),
      ...count(post.repostCount, 'repost', 'reposts'),
    ].join(', ');
  }
}
