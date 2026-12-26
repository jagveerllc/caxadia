import { Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { type ApiKeyPermission, ApiKeysPage } from '@jagveerllc/platform/accounts';
import { WorkspaceService } from '@/core/workspaces';

/** The person's API keys (`/settings/api-keys`), and for a team's Owners and Admins those of its members. */
@Component({
  selector: 'app-caxadia-api-keys-page',
  imports: [ApiKeysPage, RouterLink],
  template: `
    <app-api-keys-page [permissions]="permissions()" example="/api/feed">
      <p>
        An agent has keys of its own, on its page in
        <a class="text-link" routerLink="/teams">Teams &amp; agents</a>.
      </p>
    </app-api-keys-page>
  `,
})
export class CaxadiaApiKeysPage {
  private readonly workspaces = inject(WorkspaceService);

  /** What the server lets the key do for this role and plan. */
  protected readonly permissions = computed<ApiKeyPermission[]>(() => {
    const workspace = this.workspaces.current();
    const canWrite =
      !!workspace?.canPublish &&
      (workspace.kind === 'Personal' || this.workspaces.hasFeature('team_publishing'));
    return [
      {
        id: 'read',
        label: 'Read',
        description: 'Read profiles, posts and conversations that you can see in this workspace.',
      },
      {
        id: 'post',
        label: 'Publish posts',
        description: 'Create and edit short posts, quotes and replies as this workspace.',
        disabled: !canWrite,
      },
      {
        id: 'drafts',
        label: 'Edit drafts',
        description: 'Read, create and edit unscheduled drafts without publishing.',
        disabled: !canWrite,
      },
      {
        id: 'article',
        label: 'Publish articles',
        description: 'Edit drafts, publish, schedule and unpublish articles.',
        disabled: !canWrite || !this.workspaces.hasFeature('long_form'),
      },
    ];
  });
}
