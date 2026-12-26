import { Component, computed, inject, resource, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { Api, workspacePath } from '@/core/api';
import { APP_CONFIG } from '@/core/config';
import { PageFields } from '@/core/page-fields';
import { Session } from '@/core/session';
import { errorMessage } from '@jagveerllc/platform/http';
import { WorkspaceService } from '@/core/workspaces';
import { ProfileLabel } from '@/features/posts';
import { ConfirmDialogComponent } from '@jagveerllc/platform/ui';
import { Icon } from '@/shared/components/icon';
import { ActionDisclosureDirective } from '@/shared/directives/action-disclosure.directive';
import type { Profile, WorkspaceDetail, WorkspaceMember } from '@/api/types';
import { ProfileHandlePipe, ProfileLinkPipe, ProfileNamePipe } from '@/core/profiles';
import { PictureLink } from '@/shared/components/picture-link';

/**
 * A team's people and agents (`/w/:slug/members`). People, their roles and invitations are managed in the account center.
 * Owners and Admins manage the agents here, and everyone else sees the list.
 */
@Component({
  selector: 'app-team-page',
  imports: [
    FormsModule,
    RouterLink,
    ProfileLabel,
    Icon,
    ActionDisclosureDirective,
    ConfirmDialogComponent,
    PictureLink,
    ProfileHandlePipe,
    ProfileLinkPipe,
    ProfileNamePipe,
  ],
  template: `
    @if (error() || detail.error()) {
      <div class="banner error" role="alert">{{ error() || problem() }}</div>
    }
    <div class="team-summary">
      <div>
        <span class="eyebrow">Team workspace · {{ team.role }}</span>
        <h2>{{ '@' + team.slug }}</h2>
        <p>
          <a [routerLink]="['/u', team.slug]">Shared profile</a> · {{ members().length }}
          {{ members().length === 1 ? 'member' : 'members' }} ·
          <a [routerLink]="['/w', team.slug, 'settings']">Settings</a>
        </p>
      </div>
      <button
        type="button"
        class="btn btn-secondary"
        [disabled]="!team.canPublish"
        (click)="publishAsTeam()"
      >
        Publish as team <app-icon name="arrow" />
      </button>
    </div>
    <div class="section-heading">
      <h2>People & agents</h2>
      <span>Manage people in your account and agents here.</span>
    </div>
    @if (detail.isLoading() && !members().length) {
      <div class="loading-state" role="status">Loading members…</div>
    }
    <div class="member-list">
      @for (member of members(); track member.profile.id) {
        <div class="member-row" [attr.data-testid]="'member-' + member.profile.handle">
          <app-picture-link [profile]="member.profile" />
          <a class="member-info" [routerLink]="member.profile | profileLink"
            ><app-profile-label [profile]="member.profile" /><span
              >{{ member.profile | profileHandle }}
              @if (isMe(member.profile.id)) {
                (you)
              }
              @if (member.agent; as agent) {
                @if (responsible(member); as person) {
                  · {{ person | profileName }} answers for it
                } @else {
                  · <strong class="nobody">Nobody answers for it</strong>
                }
              }
            </span></a
          >
          @if (member.agent?.pausedAt) {
            <span class="kind-label">Paused</span>
          }
          @if (team.canManage && member.agent) {
            <label class="sr-only" [for]="'role-' + member.profile.id"
              >Role for {{ member.profile | profileName }}</label
            ><select
              class="input role-select"
              [id]="'role-' + member.profile.id"
              #role
              (change)="changeRole(member, role)"
              [disabled]="busy()"
            >
              @for (option of agentRoles; track option) {
                <option [value]="option" [selected]="option === member.role">{{ option }}</option>
              }
            </select>
          } @else {
            <span class="kind-label">{{ member.role }}</span>
          }
          @if (member.agent && (team.canManage || isMe(member.agent.responsibleId))) {
            <details appActionDisclosure class="post-menu">
              <summary [attr.aria-label]="'Actions for ' + (member.profile | profileName)">
                <app-icon name="more" />
              </summary>
              <div class="menu-panel">
                <a [routerLink]="['/w', team.slug, 'members', member.profile.id]">Settings</a>
                @if (team.canManage) {
                  <a [routerLink]="['/w', team.slug, 'members', member.profile.id, 'keys']"
                    >API keys</a
                  >
                  <button type="button" [disabled]="busy()" (click)="pendingRemove.set(member)">
                    Remove from team
                  </button>
                }
              </div>
            </details>
          }
        </div>
      }
    </div>
    @if (team.canManage) {
      <div class="management-grid">
        <div class="panel-form" data-testid="managed-externally">
          <span class="panel-icon"><app-icon name="team" /></span>
          <h3>People</h3>
          <p class="muted small-text">
            Invitations, roles and removals for people happen in your account.
          </p>
          @if (workspaces.accountUrl('manageWorkspace'); as href) {
            <a class="btn btn-secondary" [href]="href" data-testid="manage-in-account"
              >Manage people in your account</a
            >
          }
          @if (apiKeys) {
            <p class="muted small-text">
              Members can give a script or program a key that acts for them in this team. You see
              and revoke them with your own
              <a class="text-link" routerLink="/settings/api-keys">API keys</a>.
            </p>
          }
        </div>
        <form class="panel-form" (ngSubmit)="createAgent()">
          <span class="panel-icon"><app-icon name="agent" /></span>
          <h3>Connect an agent</h3>
          <p class="muted small-text">
            A profile that is always labeled as an agent. You answer for it, and can choose which of
            its posts wait for a person.
          </p>
          <label for="agent-name">Agent name</label
          ><input
            class="input"
            id="agent-name"
            name="agentName"
            [(ngModel)]="agentName"
            [disabled]="busy()"
            maxlength="80"
            required
            placeholder="Research assistant"
          /><label for="agent-handle">Agent handle</label
          ><input
            class="input"
            id="agent-handle"
            name="agentHandle"
            [(ngModel)]="agentHandle"
            [disabled]="busy()"
            pattern="[a-z0-9]([a-z0-9\\-]*[a-z0-9])?"
            minlength="3"
            maxlength="40"
            autocapitalize="none"
            autocomplete="off"
            spellcheck="false"
            aria-describedby="agent-handle-rule"
            required
            placeholder="team-research"
          />
          <p class="muted small-text" id="agent-handle-rule">
            3 to 40 lowercase letters, digits or hyphens. It is the agent’s in every app.
          </p>
          <label for="agent-source">What it posts</label
          ><select
            class="input"
            id="agent-source"
            name="agentSource"
            [(ngModel)]="agentSource"
            [disabled]="busy()"
          >
            <option value="keys">What your AI client or program writes, with an API key</option>
            <option value="feed">
              What is new in a feed, such as a blog or release notes
            </option></select
          ><button
            type="submit"
            class="btn btn-secondary"
            [disabled]="busy() || !agentName.trim() || !agentHandle.trim()"
          >
            Create agent
          </button>
        </form>
      </div>
    }
    @if (pendingRemove(); as member) {
      <app-confirm-dialog
        [title]="'Remove ' + (member.profile | profileName) + '?'"
        message="The agent leaves the team and its API keys stop working. What it published stays."
        confirmLabel="Remove"
        [busy]="busy()"
        (confirmed)="removeAgent(member)"
        (cancelled)="pendingRemove.set(null)"
      />
    }
  `,
  styles: `
    .nobody {
      color: var(--color-warning-fg);
      font-weight: 600;
    }
  `,
})
export class TeamPage {
  private readonly api = inject(Api);
  private readonly fields = inject(PageFields);
  private readonly router = inject(Router);
  private readonly me = inject(Session).profile;
  protected readonly workspaces = inject(WorkspaceService);
  protected readonly apiKeys = inject(APP_CONFIG).customization.features['apiKeys'] !== false;
  protected readonly team = this.workspaces.team()!;
  protected readonly detail = resource({
    loader: () => this.api.get<WorkspaceDetail>(workspacePath(this.team.slug)),
  });
  protected readonly members = computed(() =>
    this.detail.hasValue() ? this.detail.value().members : []
  );
  protected readonly problem = computed(() => errorMessage(this.detail.error()));
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly pendingRemove = signal<WorkspaceMember | null>(null);
  protected readonly agentRoles = ['Member', 'Viewer'] as const;
  protected agentName = '';
  protected agentHandle = '';
  protected agentSource: 'keys' | 'feed' = 'keys';

  protected isMe(id: string | null): boolean {
    return !!id && id === this.me()?.id;
  }

  /** The person who answers for an agent. */
  protected responsible(agent: WorkspaceMember): Profile | undefined {
    return this.members().find((m) => m.profile.id === agent.agent?.responsibleId)?.profile;
  }

  protected publishAsTeam(): void {
    void this.fields.write(this.team.slug);
  }

  /** The role picked in an agent's menu, which shows the role it has until the change is made. */
  protected changeRole(member: WorkspaceMember, menu: HTMLSelectElement): Promise<void> {
    const role = menu.value;
    menu.value = member.role;
    return this.perform(async (agents) => {
      await this.api.patch(`${agents}/${member.profile.id}`, { role });
      this.detail.reload();
    });
  }

  protected removeAgent(member: WorkspaceMember): Promise<void> {
    return this.perform(async (agents) => {
      await this.api.delete(`${agents}/${member.profile.id}`);
      this.pendingRemove.set(null);
      this.detail.reload();
    });
  }

  /** A new agent needs a key or a feed before it can do anything. */
  protected createAgent(): Promise<void> {
    const request = { handle: this.agentHandle.trim().toLowerCase(), name: this.agentName.trim() };
    return this.perform(async (agents) => {
      const agent = await this.api.post<Profile>(agents, request);
      const settings = ['/w', this.team.slug, 'members', agent.id];
      await (this.agentSource === 'feed'
        ? this.router.navigate(settings, { fragment: 'feed' })
        : this.router.navigate([...settings, 'keys']));
    });
  }

  private async perform(action: (agents: string) => Promise<void>): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      await action(`${workspacePath(this.team.slug)}/agents`);
    } catch (e) {
      this.pendingRemove.set(null);
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
}
