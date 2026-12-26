import { Component, effect, inject, input, output } from '@angular/core';
import { Api } from '@/core/api';
import type { PageLink, Post } from '@/api/types';

/** When to look again for a page that the server is still reading, in milliseconds. */
const LOOK_AGAIN = [4_000, 6_000, 15_000];

/**
 * The page that a post's first link leads to: its title, a few words and a picture, all as the server
 * read them. They are that page's own words, so the host always stands above them. Shows nothing
 * until the server has read the page.
 */
@Component({
  selector: 'app-link-card',
  template: `
    @if (link().title; as title) {
      <a
        class="link-card"
        [href]="link().url"
        target="_blank"
        rel="noopener noreferrer nofollow ugc"
      >
        @if (link().image; as image) {
          <img [src]="image.url" alt="" loading="lazy" />
        }
        <span class="link-words">
          <span class="link-site">{{ link().site }}</span>
          <strong dir="auto">{{ title }}</strong>
          @if (link().description; as description) {
            <span class="link-description" dir="auto">{{ description }}</span>
          }
        </span>
      </a>
    }
  `,
  styles: `
    .link-card {
      display: flex;
      align-items: stretch;
      margin: 0 0 0.8rem;
      border: 1px solid var(--color-line-strong);
      border-radius: 0.7rem;
      overflow: hidden;
      color: var(--color-fg-2);
      font-size: 0.75rem;
      line-height: 1.6;
    }
    .link-card:hover {
      background: var(--color-surface-3);
    }
    img {
      flex: none;
      width: clamp(5rem, 28%, 9rem);
      min-height: 5rem;
      object-fit: cover;
      background: var(--color-surface-2);
    }
    .link-words {
      display: flex;
      flex-direction: column;
      gap: 0.15rem;
      min-width: 0;
      padding: 0.7rem 0.9rem;
      overflow-wrap: anywhere;
    }
    .link-site {
      color: var(--color-fg-3);
    }
    strong {
      color: var(--color-fg);
      font-size: 0.8125rem;
    }
    strong,
    .link-description {
      display: -webkit-box;
      -webkit-box-orient: vertical;
      -webkit-line-clamp: 2;
      overflow: hidden;
    }
  `,
})
export class LinkCard {
  readonly link = input.required<PageLink>();
  readonly postId = input.required<string>();
  /** The server has read the page: the post with its card. */
  readonly ready = output<PageLink>();
  private readonly api = inject(Api);

  constructor() {
    effect((onCleanup) => {
      if (this.link().title) return;
      const id = this.postId();
      let timer: ReturnType<typeof setTimeout> | undefined;
      let stopped = false;
      const look = (attempt: number) => {
        if (attempt === LOOK_AGAIN.length) return;
        timer = setTimeout(async () => {
          // A failed look isn't worth a message: the post itself is there.
          const found = await this.api.get<{ post: Post }>(`/posts/${id}`).catch(() => null);
          if (stopped) return;
          if (found?.post.link?.title) this.ready.emit(found.post.link);
          else if (!found || found.post.link) look(attempt + 1);
        }, LOOK_AGAIN[attempt]);
      };
      look(0);
      onCleanup(() => {
        stopped = true;
        clearTimeout(timer);
      });
    });
  }
}
