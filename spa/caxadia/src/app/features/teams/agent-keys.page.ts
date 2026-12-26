import { Component, computed, inject, input, resource } from '@angular/core';
import { RouterLink } from '@angular/router';
import {
  type ApiKey,
  type ApiKeyPermission,
  type ApiKeySource,
  ApiKeysComponent,
} from '@jagveerllc/platform/accounts';
import { errorMessage } from '@jagveerllc/platform/http';
import { Api, workspacePath } from '@/core/api';
import { WorkspaceService } from '@/core/workspaces';
import type { WorkspaceDetail } from '@/api/types';
import { ProfileNamePipe } from '@/core/profiles';

/** The API keys of a team's agent (`/w/:slug/members/:agentId/keys`), for its Owners and Admins. */
@Component({
  selector: 'app-agent-keys-page',
  imports: [ApiKeysComponent, RouterLink, ProfileNamePipe],
  template: `
    @if (source(); as source) {
      @let name = agent()!.profile | profileName;
      <app-api-keys
        [source]="source"
        [holder]="name + ' · ' + workspaces.team()!.name"
        [permissions]="permissions()"
        description="A key acts as the agent. It can only use the permissions you choose, and the settings of the agent apply."
        example="/api/workspaces"
        [maxDays]="90"
        [defaultDays]="30"
      >
        <p keyContext class="mb-4 text-sm">
          <a class="text-link" routerLink="..">Settings of {{ name }}</a>
        </p>
      </app-api-keys>
    } @else if (detail.isLoading()) {
      <p class="page" role="status">Loading…</p>
    } @else {
      <p class="page" role="alert">{{ problem() }}</p>
    }
  `,
})
export class AgentKeysPage {
  readonly agentId = input.required<string>();
  private readonly api = inject(Api);
  protected readonly workspaces = inject(WorkspaceService);
  protected readonly detail = resource({
    params: () => this.workspaces.team()?.slug,
    loader: ({ params }) => this.api.get<WorkspaceDetail>(workspacePath(params)),
  });
  protected readonly agent = computed(() =>
    this.detail.hasValue()
      ? this.detail.value().members.find((m) => m.profile.id === this.agentId() && m.agent)
      : undefined
  );
  protected readonly problem = computed(() =>
    this.detail.error()
      ? errorMessage(this.detail.error())
      : 'Only the team’s Owners and Admins manage the keys of its agents.'
  );

  private readonly path = computed(() => {
    const team = this.workspaces.team();
    const agent = this.agent();
    return team?.canManage && agent
      ? `${workspacePath(team.slug)}/agents/${agent.profile.id}/credentials`
      : null;
  });
  /** Depends on the address alone: a list of workspaces that is read again must not close a dialog with a new key. */
  protected readonly source = computed<ApiKeySource | null>(() => {
    const path = this.path();
    if (path === null) return null;
    return {
      list: async () => (await this.api.get<{ items: ApiKey[] }>(path)).items,
      create: async (draft) => (await this.api.post<{ secret: string }>(path, draft)).secret,
      revoke: (id) => this.api.delete(`${path}/${id}`),
    };
  });

  protected readonly permissions = computed<ApiKeyPermission[]>(() => {
    const reads = this.agent()?.role === 'Viewer';
    return [
      {
        id: 'read',
        label: 'Read',
        description: 'Read what the agent can see, its notifications included.',
      },
      {
        id: 'post',
        label: 'Publish posts',
        description: 'Write posts, quotes and replies as itself or the team, follow and react.',
        disabled: reads,
      },
      {
        id: 'drafts',
        label: 'Edit drafts',
        description: 'Write posts and articles that a person publishes.',
        disabled: reads,
      },
      {
        id: 'article',
        label: 'Publish articles',
        description: 'Write, publish, schedule and unpublish articles.',
        disabled: reads || !this.workspaces.hasFeature('long_form'),
      },
    ];
  });
}
