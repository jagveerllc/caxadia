import { Component, inject } from '@angular/core';
import { LoadMore, pagedList, type Page } from '@jagveerllc/platform/lists';
import { Api, workspacePath } from '@/core/api';
import { WorkspaceService } from '@/core/workspaces';
import { Icon } from '@/shared/components/icon';
import type { Post } from '@/api/types';
import { WaitingPost } from './waiting-post';

/**
 * What the team's agents wrote and a person has to publish (`/w/:slug/approvals`), as far as the person may decide about it,
 * the oldest first.
 */
@Component({
  selector: 'app-team-approvals-page',
  imports: [Icon, LoadMore, WaitingPost],
  template: `
    <p class="page-intro">
      What an agent wrote and a person has to publish. Nobody else sees it until then.
    </p>
    @if (list.error(); as error) {
      <div class="banner error" role="alert">
        {{ error }}<button type="button" class="quiet-button" (click)="reload()">Try again</button>
      </div>
    }
    @for (post of list.items(); track post.id) {
      <app-waiting-post
        [post]="post"
        (changed)="list.replace(post.id, $event)"
        (outdated)="reload()"
      />
    } @empty {
      @if (list.loading()) {
        <div class="loading-state" role="status">Loading…</div>
      } @else if (!list.error() && !list.cursor()) {
        <div class="empty-state">
          <div class="empty-orbit"><app-icon name="badge" /></div>
          <h2>Nothing waits for you</h2>
          <p>
            Each agent's settings say which of its posts a person has to publish. They are under
            People & agents.
          </p>
        </div>
      }
    }
    <app-load-more [list]="list" />
  `,
})
export class TeamApprovalsPage {
  private readonly api = inject(Api);
  private readonly path = `${workspacePath(inject(WorkspaceService).team()!.slug)}/waiting`;
  protected readonly list = pagedList<Post>({
    fetch: (cursor) => this.api.get<Page<Post>>(this.path, { cursor }),
    noun: ['post', 'posts'],
  });

  constructor() {
    void this.list.load();
  }

  protected reload(): Promise<boolean> {
    return this.list.load({ keep: true });
  }
}
