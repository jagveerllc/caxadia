import { Component, computed, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { RegionNumberPipe } from '@jagveerllc/platform/i18n';
import type { Post } from '@/api/types';

/** "124 reads · 12 likes · 3 reposts · 1 quote" of a post. All but the reads lead to who they are from. */
@Component({
  selector: 'app-post-counts',
  imports: [RouterLink, RegionNumberPipe],
  template: `
    @if (counts().length) {
      <p class="post-counts">
        @for (item of counts(); track item.label) {
          @if (item.link) {
            <a [routerLink]="item.link"
              ><strong>{{ item.count | regionNumber }}</strong> {{ item.label }}</a
            >
          } @else {
            <span
              ><strong>{{ item.count | regionNumber }}</strong> {{ item.label }}</span
            >
          }
        }
      </p>
    }
  `,
  styles: `
    .post-counts {
      display: flex;
      flex-wrap: wrap;
      gap: 0.25rem 1.25rem;
      padding: 0.75rem 0;
      font-size: 0.8rem;
      color: var(--color-fg-3);
    }
    .post-counts strong {
      color: var(--color-fg);
    }
    .post-counts a:hover {
      text-decoration: underline;
    }
  `,
})
export class PostCounts {
  readonly post = input.required<Post>();
  /** Whether to count the replies too; off where they are listed below with their number. */
  readonly replies = input(false);
  readonly counts = computed(() => {
    const { id, readCount = 0, likeCount, repostCount, replyCount, quoteCount = 0 } = this.post();
    return [
      { count: readCount, label: readCount === 1 ? 'read' : 'reads' },
      { link: 'likes', count: likeCount, label: likeCount === 1 ? 'like' : 'likes' },
      { link: 'reposts', count: repostCount, label: repostCount === 1 ? 'repost' : 'reposts' },
      {
        link: '',
        count: this.replies() ? replyCount : 0,
        label: replyCount === 1 ? 'reply' : 'replies',
      },
      { link: 'quotes', count: quoteCount, label: quoteCount === 1 ? 'quote' : 'quotes' },
    ]
      .filter((item) => item.count)
      .map(({ link, ...item }) => ({
        ...item,
        link: link === undefined ? null : ['/posts', id, ...(link ? [link] : [])],
      }));
  });
}
