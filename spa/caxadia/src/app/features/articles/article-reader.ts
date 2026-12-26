import { Component, computed, inject, input } from '@angular/core';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';
import { Router, RouterLink } from '@angular/router';
import { MediaGrid } from '@/features/media';
import { ShareButton } from '@jagveerllc/platform/ui';
import { PostLinks, ProfileLabel } from '@/features/posts';
import { Icon } from '@/shared/components/icon';
import type { Post } from '@/api/types';
import { ProfileLinkPipe } from '@/core/profiles';
import { Session } from '@/core/session';
import { ArticleNotices } from '@/features/profile/article-notices';
import { PictureLink } from '@/shared/components/picture-link';

/**
 * One article in the wide reading layout: title, author, cover image and the body the server
 * rendered (`post.html`, the same renderer as the public reader page and the editor preview). The
 * SPA never renders article Markdown itself; Angular's sanitizer still runs on the HTML as a second
 * line of defence. The first image is the cover, the rest a gallery after the text, as on the
 * public reader page.
 * The server links the `@mentions` this viewer may see (`<a class="mention" href="/u/handle">`);
 * those open in the app without reloading it.
 */
@Component({
  selector: 'app-article-reader',
  imports: [
    ArticleNotices,
    RegionDatePipe,
    RouterLink,
    ProfileLabel,
    ProfileLinkPipe,
    Icon,
    MediaGrid,
    PictureLink,
    ShareButton,
  ],
  template: `
    <span class="eyebrow"
      >{{ status[post().status] }} ·
      {{ post().audience === 'team' ? 'Team only' : 'Everyone' }}</span
    >
    <h1 class="article-title">{{ post().title }}</h1>
    <div class="article-author">
      <app-picture-link [profile]="post().author" size="size-10" />
      <div>
        <a [routerLink]="post().author | profileLink"
          ><app-profile-label [profile]="post().author" /></a
        ><span class="muted small-text"
          >{{ post().publishedAt ?? post().createdAt | regionDate: 'longDate' }} ·
          @if (post().editedAt; as editedAt) {
            Updated {{ editedAt | regionDate: 'longDate' }} ·
          }
          {{ readingMinutes() }} min read</span
        >
      </div>
      <div class="article-tools">
        @if (post().status === 'published' && !post().hidden) {
          <app-share-button
            [title]="post().title ?? ''"
            [url]="links.for(post())"
            buttonClass="btn btn-ghost"
          />
        }
        @if (post().canEdit) {
          <a class="btn btn-ghost" [routerLink]="['/articles', post().id, 'edit']"
            ><app-icon name="edit" />Edit</a
          >
        }
      </div>
    </div>
    @if (cover().length) {
      <figure class="article-cover">
        <app-media-grid [media]="cover()" [postId]="post().id" />
      </figure>
    }
    @if (post().html; as html) {
      <div
        class="article-prose article-html"
        [innerHTML]="html"
        (click)="followMention($event)"
      ></div>
    } @else {
      <div class="article-prose article-html">
        <p class="article-plain">{{ post().body }}</p>
      </div>
    }
    <div class="article-gallery"><app-media-grid [media]="gallery()" [postId]="post().id" /></div>
    @if (offersNotices()) {
      <div class="article-gallery">
        <app-article-notices [author]="post().author" buttonClass="btn btn-secondary" />
      </div>
    }
  `,
})
export class ArticleReader {
  readonly post = input.required<Post>();
  protected readonly status = {
    draft: 'Unpublished draft',
    waiting: 'Waiting for approval',
    declined: 'Declined',
    published: 'Long-form',
  };
  readonly links = inject(PostLinks);
  private readonly router = inject(Router);
  private readonly session = inject(Session);
  /** To hear of the next one, below an article by somebody else. */
  readonly offersNotices = computed(() => {
    const me = this.session.me()?.profile.id;
    return !!me && me !== this.post().author.id && this.post().status === 'published';
  });
  /** The first attachment is the article's cover; the others follow the text as a gallery. */
  readonly cover = computed(() => this.post().media?.slice(0, 1) ?? []);
  readonly gallery = computed(() => this.post().media?.slice(1) ?? []);
  readonly readingMinutes = computed(() =>
    Math.max(1, Math.ceil(this.post().body.split(/\s+/).filter(Boolean).length / 220))
  );

  /**
   * A plain click on a mention or tag link routes in the app; modified clicks keep the browser's
   * default.
   */
  followMention(event: MouseEvent): void {
    if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey)
      return;
    const link = (event.target as Element | null)?.closest?.('a.mention, a.hashtag');
    const href = link?.getAttribute('href') ?? '';
    if (!/^\/(?:u\/[a-z0-9-]{3,40}|tags\/[A-Za-z0-9_%.~-]{1,600})$/.test(href)) return;
    event.preventDefault();
    void this.router.navigateByUrl(href);
  }
}
