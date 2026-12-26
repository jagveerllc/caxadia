import { Component, effect, inject, untracked } from '@angular/core';
import { LoadMore, pagedList } from '@jagveerllc/platform/lists';
import { Api } from '@/core/api';
import { Composer, PostCard } from '@/features/posts';
import { MutedPost } from '@/features/tags/muted-post';
import { Icon } from '@/shared/components/icon';
import type { Feed, Post } from '@/api/types';
import { OpenSpace } from './open-space';

/** What starts a conversation in a Space, the newest first, and for its members a box to start one (`GET /api/feed?space=`). */
@Component({
  selector: 'app-space-posts-page',
  imports: [Composer, Icon, LoadMore, MutedPost, PostCard],
  template: `
    @let space = open.space()!;
    @if (space.hidden) {
      <p class="muted">What is written here comes back when a moderator shows the Space again.</p>
    } @else if (!open.readable()) {
      <div class="empty-state">
        <div class="empty-orbit"><app-icon name="lock" /></div>
        <h2>Only members read what is written here.</h2>
      </div>
    } @else {
      @if (open.joined()) {
        <app-composer
          [inSpace]="space"
          [closed]="space.access !== 'open'"
          (published)="add($event)"
        />
      }
      @if (list.loading() && !list.items().length) {
        <div class="loading-state" role="status">Loading posts…</div>
      }
      @if (list.error()) {
        <div class="banner error" role="alert">
          {{ list.error()
          }}<button type="button" class="quiet-button" (click)="list.load()">Try again</button>
        </div>
      }
      @for (post of list.items(); track post.id) {
        <app-muted-post [post]="post">
          <app-post-card
            [post]="post"
            [showSpace]="false"
            (changed)="list.replace(post.id, $event)"
            (quoted)="add($event)"
          />
        </app-muted-post>
      }
      <app-load-more [list]="list" />
      @if (!list.loading() && !list.error() && !list.items().length) {
        <div class="empty-state">
          <div class="empty-orbit"><app-icon name="reply" /></div>
          <h2>Nothing here yet</h2>
          <p>
            {{ open.joined() ? 'Start the first conversation.' : 'Join to start the first one.' }}
          </p>
        </div>
      }
    }
  `,
})
export class SpacePostsPage {
  private readonly api = inject(Api);
  protected readonly open = inject(OpenSpace);
  protected readonly list = pagedList<Post>({
    fetch: (cursor) =>
      this.api.get<Feed>('/feed', {
        feed: 'discover',
        space: this.open.space()!.id,
        replies: 'exclude',
        cursor,
      }),
    noun: ['post', 'posts'],
  });

  constructor() {
    // Joining and leaving changes what there is to read, and what can be done with it.
    effect(() => {
      this.open.joined();
      if (this.open.readable() && !this.open.space()?.hidden)
        untracked(() => void this.list.load());
    });
  }

  /** A new post, or a quote that is in here too, goes on top. */
  protected add(post: Post): void {
    if (post.status === 'published' && post.space?.id === this.open.space()?.id)
      this.list.items.update((items) => [post, ...items]);
  }
}
