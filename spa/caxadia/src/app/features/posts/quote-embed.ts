import { Component, computed, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Icon } from '@/shared/components/icon';
import { MediaThumbs } from '@/features/media/media-thumbs';
import type { Quote } from '@/api/types';
import { PostDatePipe } from './post-date';
import { ProfileLabel } from './profile-label';
import { ProfileHandlePipe } from '@/core/profiles';

/**
 * The post a quote quotes, as the server resolved it for this viewer. When the viewer can't read
 * it (team-only, a draft, hidden, deleted or blocked) the server sends no post, and the embed says
 * only that it is unavailable.
 */
@Component({
  selector: 'app-quote-embed',
  imports: [RouterLink, PostDatePipe, Icon, ProfileLabel, MediaThumbs, ProfileHandlePipe],
  template: `
    @if (quote().post; as quoted) {
      <a
        class="quote-embed"
        [routerLink]="[quoted.kind === 'article' ? '/articles' : '/posts', quoted.id]"
      >
        <span class="quote-byline"
          ><app-profile-label [profile]="quoted.author" />
          @if (quoted.author | profileHandle; as handle) {
            <span class="post-handle">{{ handle }}</span>
          }
          <span class="post-date">· {{ quoted.createdAt | postDate }}</span></span
        >
        @if (quoted.audience === 'team') {
          <span class="audience-label"><app-icon name="lock" />Team only</span>
        } @else if (quoted.space; as space) {
          <span class="audience-label"><app-icon name="group" />In {{ space.name }}</span>
        }
        @if (quoted.kind === 'article') {
          <strong class="quote-title">{{ quoted.title }}</strong>
        }
        <span class="quote-text">{{ excerpt() }}</span>
        <app-media-thumbs [media]="quoted.media ?? []" />
      </a>
    } @else {
      <p class="quote-embed unavailable" role="note">
        <app-icon name="lock" />This post is unavailable.
      </p>
    }
  `,
})
export class QuoteEmbed {
  readonly quote = input.required<Quote>();
  readonly excerpt = computed(() => {
    const post = this.quote().post;
    // An article's own is plain text, not Markdown.
    if (post?.excerpt) return post.excerpt;
    const body = post?.body ?? '';
    return body.length > 280 ? body.slice(0, 280) + '…' : body;
  });
}
