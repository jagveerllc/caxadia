import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Announcer } from '@jagveerllc/platform/ui';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import { errorMessage } from '@jagveerllc/platform/http';
import { LoadMore, pagedList } from '@jagveerllc/platform/lists';
import { PostCard, normalizeTag } from '@/features/posts';
import { Icon } from '@/shared/components/icon';
import type { Feed, Post } from '@/api/types';
import { MutedPost } from './muted-post';
import { MutedWordsService } from './muted-words.service';
import { TrendingTags } from './trending-tags';

/**
 * A tag's page, `/tags/:tag`: the readable posts that carry it, newest first, from
 * `GET /api/feed?tag=` (the same access rules as every feed), with a button that mutes or
 * unmutes the tag for a signed-in reader. The address is the tag's normalized form.
 */
@Component({
  selector: 'app-tag-page',
  imports: [RouterLink, PostCard, Icon, LoadMore, MutedPost, TrendingTags],
  template: `
    <div class="page-grid">
      <section class="timeline-column">
        <div class="page-heading">
          <div>
            <span class="eyebrow">Tag</span>
            <h1 class="tag-title">{{ tag() ? '#' + tag() : 'Not a tag' }}</h1>
          </div>
          @if (tag() && session.me()) {
            <button
              type="button"
              class="btn btn-secondary"
              [disabled]="muteBusy()"
              (click)="toggleMute()"
            >
              {{ muted() ? 'Unmute' : 'Mute' }}<span class="sr-only"> #{{ tag() }}</span>
            </button>
          }
        </div>
        @if (muteError()) {
          <div class="banner error" role="alert">{{ muteError() }}</div>
        }
        @if (!tag()) {
          <div class="empty-state">
            <div class="empty-orbit"><app-icon name="search" /></div>
            <h2>That isn’t a tag.</h2>
            <p>A tag is up to 50 letters, digits and underscores, with at least one letter.</p>
            <a class="btn btn-secondary" routerLink="/explore"
              >Explore the network <app-icon name="arrow"
            /></a>
          </div>
        } @else {
          @if (muted()) {
            <p class="banner">
              You muted #{{ tag() }}: its posts are folded here and in your feeds.
            </p>
          }
          @if (loading() && !items().length) {
            <div class="loading-state" role="status">
              <span class="loading-dot"></span>Loading posts…
            </div>
          }
          @if (error()) {
            <div class="banner error" role="alert">
              {{ error()
              }}<button type="button" class="quiet-button" (click)="load()">Try again</button>
            </div>
          }
          @for (post of items(); track post.id) {
            <app-muted-post [post]="post">
              <app-post-card [post]="post" (changed)="update(post.id, $event)" />
            </app-muted-post>
          }
          <app-load-more [list]="list" />
          @if (!loading() && !error() && !items().length) {
            <div class="empty-state">
              <div class="empty-orbit"><app-icon name="search" /></div>
              <span class="eyebrow">Keep exploring</span>
              <h2>No posts with #{{ tag() }} yet.</h2>
              <p>Use it in a post and it will show here.</p>
            </div>
          }
          @if (items().length && !cursor()) {
            <p class="feed-end">That’s every post with #{{ tag() }}.</p>
          }
        }
      </section>
      <aside class="context-column">
        <app-trending-tags />
      </aside>
    </div>
  `,
})
export class TagPage {
  private readonly api = inject(Api);
  readonly session = inject(Session);
  private readonly mutes = inject(MutedWordsService);
  private readonly announcer = inject(Announcer);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  /** The tag, normalized; null when the address isn't one. */
  readonly tag = signal<string | null>(null);
  readonly list = pagedList<Post>({
    fetch: (cursor) =>
      this.api.get<Feed>('/feed', { feed: 'discover', tag: this.tag() ?? undefined, cursor }),
    noun: ['post', 'posts'],
  });
  readonly items = this.list.items;
  readonly loading = this.list.loading;
  readonly error = this.list.error;
  readonly cursor = this.list.cursor;
  readonly muteBusy = signal(false);
  readonly muteError = signal('');
  readonly muted = computed(() => {
    const tag = this.tag();
    return !!tag && this.mutes.tags().has(tag);
  });

  constructor() {
    this.route.paramMap.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((params) => {
      const raw = params.get('tag') ?? '';
      const tag = normalizeTag(raw);
      if (tag && tag !== raw) {
        this.tag.set(tag);
        void this.router.navigate(['/tags', tag], { replaceUrl: true });
        return;
      }
      this.tag.set(tag);
      this.muteError.set('');
      if (tag) void this.load();
      else this.list.clear();
    });
    void this.loadMutes();
  }

  async load(): Promise<void> {
    if (this.tag()) await this.list.load();
  }

  async toggleMute(): Promise<void> {
    const tag = this.tag();
    if (!tag || this.muteBusy()) return;
    this.muteBusy.set(true);
    this.muteError.set('');
    try {
      const existing = this.mutes.words().find((w) => w.value === `#${tag}`);
      if (existing) {
        await this.mutes.remove(existing);
        this.announcer.announce(`Unmuted #${tag}.`);
      } else {
        await this.mutes.add(`#${tag}`);
        this.announcer.announce(`Muted #${tag}. Its posts are folded in your feeds.`);
      }
      void this.load();
    } catch (e) {
      this.muteError.set(errorMessage(e));
    } finally {
      this.muteBusy.set(false);
    }
  }

  update(id: string, post: Post | null): void {
    this.list.replace(id, post?.status === 'published' ? post : null);
  }

  /** The reader's muted words, so the button knows whether this tag is one (signed in only). */
  private async loadMutes(): Promise<void> {
    try {
      await this.session.init();
      if (this.session.me() && !this.mutes.loaded()) await this.mutes.load();
    } catch {
      // The button still works: muting again just keeps the existing mute.
    }
  }
}
