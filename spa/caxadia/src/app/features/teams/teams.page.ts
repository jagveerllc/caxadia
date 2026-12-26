import { Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { WorkspaceService } from '@/core/workspaces';
import { Icon } from '@/shared/components/icon';
import { initial as nameInitial } from '@jagveerllc/platform/ui';

/**
 * `/teams`: the teams the person belongs to, each opening its own conversations
 * (`/w/:slug/conversations`), and where to create one.
 */
@Component({
  selector: 'app-teams-page',
  imports: [RouterLink, Icon],
  template: ` <div class="settings-column">
    <div class="page-heading">
      <div>
        <h1>Teams & agents</h1>
      </div>
      @if (workspaces.accountUrl('createTeam'); as href) {
        <a class="btn btn-primary" [href]="href"><app-icon name="plus" />New team</a>
      }
    </div>
    <p class="page-intro">
      Talk with your team under your own name, publish together under a shared one, and connect
      agents.
    </p>
    @if (workspaces.status() === 'error' || workspaces.status() === 'not-ready') {
      <div class="banner error" role="alert">
        {{
          workspaces.status() === 'not-ready'
            ? 'Your account is still being set up.'
            : 'Could not load teams.'
        }}
        <button type="button" class="btn btn-secondary" (click)="workspaces.reload()">Retry</button>
      </div>
    } @else if (workspaces.status() === 'loading' && !teams().length) {
      <div class="loading-state" role="status">Loading teams…</div>
    } @else if (!teams().length) {
      <div class="empty-state">
        <div class="empty-orbit"><app-icon name="team" /></div>
        <h2>You haven’t joined a team yet</h2>
        <p>
          A team has its own conversations, a shared profile to publish under, and agents. A person
          owns it and invites the others.
        </p>
        @if (workspaces.accountUrl('createTeam'); as href) {
          <a class="btn btn-primary" [href]="href"
            >Create your first team <app-icon name="arrow"
          /></a>
        }
      </div>
    } @else {
      <div class="member-list">
        @for (team of teams(); track team.id) {
          <a
            class="member-row team-row"
            [routerLink]="['/w', team.slug, 'conversations']"
            [attr.data-testid]="'team-' + team.slug"
          >
            <span class="avatar" aria-hidden="true">{{ initial(team.name) }}</span>
            <span class="member-info"
              ><strong>{{ team.name }}</strong
              ><span>{{ '@' + team.slug }}</span></span
            >
            <span class="kind-label">{{ team.role }}</span>
            <app-icon name="arrow" />
          </a>
        }
      </div>
    }
  </div>`,
})
export class TeamsPage {
  readonly initial = nameInitial;
  readonly workspaces = inject(WorkspaceService);
  readonly teams = computed(() => this.workspaces.workspaces().filter((w) => w.kind === 'Team'));

  constructor() {
    void this.workspaces.ensureLoaded();
  }
}
