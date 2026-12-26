import { Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { LoadMore, pagedList } from '@jagveerllc/platform/lists';
import { ToastService } from '@jagveerllc/platform/ui';
import { Api } from '@/core/api';
import { Icon } from '@/shared/components/icon';
import type { Feed, Post } from '@/api/types';
import { PostCard } from './post-card';

/** The posts and articles that this person can go on writing (`/drafts`): their own and their teams', scheduled ones too. */
@Component({
  selector: 'app-drafts-page',
  imports: [RouterLink, PostCard, Icon, LoadMore],
  template: `<div class="reading-column">
    <div class="page-heading">
      <div>
        <h1>Drafts</h1>
      </div>
    </div>
    <p class="page-intro">
      What you and your teams haven’t published yet. Only people who can edit it see it.
    </p>
    @if (list.loading() && !list.items().length) {
      <div class="loading-state" role="status">Loading drafts…</div>
    }
    @if (list.error()) {
      <div class="banner error" role="alert">
        {{ list.error()
        }}<button type="button" class="quiet-button" (click)="list.load()">Try again</button>
      </div>
    }
    @for (post of list.items(); track post.id) {
      <app-post-card [post]="post" (changed)="update(post, $event)" />
    }
    <app-load-more [list]="list" />
    @if (!list.loading() && !list.error() && !list.items().length) {
      <div class="empty-state">
        <div class="empty-orbit"><app-icon name="edit" /></div>
        <h2>No drafts</h2>
        <p>Save or schedule a post or an article, and it waits here until it is published.</p>
        <a class="btn btn-secondary" routerLink="/">Write a post</a>
      </div>
    }
  </div>`,
})
export class DraftsPage {
  private readonly api = inject(Api);
  private readonly toast = inject(ToastService);
  readonly list = pagedList<Post>({
    fetch: (cursor) => this.api.get<Feed>('/drafts', { cursor }),
    noun: ['draft', 'drafts'],
  });

  constructor() {
    void this.list.load();
  }

  update({ id }: Post, post: Post | null): void {
    this.list.replace(id, post?.status === 'draft' ? post : null);
    if (post?.status === 'published') this.toast.success('Posted.');
  }
}
