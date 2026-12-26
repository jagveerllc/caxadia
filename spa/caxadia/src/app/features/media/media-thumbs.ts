import { Component, input } from '@angular/core';
import type { Media } from '@/api/types';

/**
 * Small, non-interactive previews of a post's images, for places that are themselves one link (a
 * quoted post's embed). The full images and their viewer are on the post.
 */
@Component({
  selector: 'app-media-thumbs',
  template: `
    @if (media().length) {
      <span class="media-thumbs">
        @for (item of media(); track item.id) {
          <img
            [src]="item.url"
            [alt]="item.altText || 'Image without a description'"
            loading="lazy"
          />
        }
      </span>
    }
  `,
  styles: `
    .media-thumbs {
      display: flex;
      gap: 0.3rem;
      margin-top: 0.4rem;
    }
    img {
      width: 4rem;
      height: 4rem;
      object-fit: cover;
      border-radius: 0.4rem;
      background: var(--color-surface-2);
    }
  `,
})
export class MediaThumbs {
  readonly media = input<readonly Media[]>([]);
}
