import { Component, inject } from '@angular/core';
import { LoadMore, pagedList } from '@jagveerllc/platform/lists';
import { Api } from '@/core/api';
import { WorkspaceService } from '@/core/workspaces';
import { Composer, PostCard } from '@/features/posts';
import { MutedPost } from '@/features/tags/muted-post';
import { Icon } from '@/shared/components/icon';
import type { Feed, Post } from '@/api/types';

/**
 * A team's own conversations (`/w/:slug/conversations`): the posts only its members read, newest
 * first, and a box to start one under your own name (`GET /api/feed?team=`).
 */
@Component({
  selector: 'app-team-conversations-page',
  imports: [Composer, PostCard, MutedPost, Icon, LoadMore],
  template: `
    <app-composer [inTeam]="team.id" (published)="add($event)" />
    @if (list.loading() && !list.items().length) {
      <div class="loading-state" role="status">Loading conversations…</div>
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
          (changed)="list.replace(post.id, $event)"
          (quoted)="add($event)"
        />
      </app-muted-post>
    }
    <app-load-more [list]="list" />
    @if (!list.loading() && !list.error() && !list.items().length) {
      <div class="empty-state">
        <div class="empty-orbit"><app-icon name="reply" /></div>
        <h2>No conversations yet</h2>
        <p>Only the people and agents in {{ team.name }} can read what is posted here.</p>
      </div>
    }
  `,
})
export class TeamConversationsPage {
  private readonly api = inject(Api);
  readonly team = inject(WorkspaceService).team()!;
  readonly list = pagedList<Post>({
    fetch: (cursor) =>
      this.api.get<Feed>('/feed', {
        feed: 'discover',
        team: this.team.id,
        replies: 'exclude',
        cursor,
      }),
    noun: ['conversation', 'conversations'],
  });

  constructor() {
    void this.list.load();
  }

  /** A new conversation, or a quote of one, goes on top. */
  add(post: Post): void {
    if (post.audience === 'team' && post.workspaceId === this.team.id)
      this.list.items.update((items) => [post, ...items]);
  }
}
