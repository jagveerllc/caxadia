import { Component, computed, inject } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { WorkspaceService } from '@/core/workspaces';
import { Icon } from '@/shared/components/icon';

const SECTIONS = [
  { path: 'conversations', label: 'Conversations' },
  { path: 'members', label: 'People & agents' },
  { path: 'approvals', label: 'Approvals', needs: 'canPublish' },
  { path: 'results', label: 'Results', needs: 'canPublish' },
  { path: 'activity', label: 'Activity', needs: 'canManage' },
] as const;

/**
 * What the pages of a team have in common (`/w/:slug/conversations`, `members`, `approvals`, `results` and `activity`): its
 * name and the way between them. Another team in the switcher starts its page anew, so a late answer never lands on the wrong team.
 */
@Component({
  selector: 'app-team-layout',
  imports: [RouterLink, RouterLinkActive, RouterOutlet, Icon],
  template: `<div class="reading-column">
    <div class="page-heading">
      <div>
        <a class="back-link" routerLink="/teams"><app-icon name="back" />Teams & agents</a>
        <h1>{{ team()?.name ?? 'Team' }}</h1>
      </div>
    </div>
    @if (team(); as current) {
      <nav class="feed-tabs team-tabs" aria-label="Team sections">
        @for (section of sections(); track section.path) {
          <a
            [routerLink]="['/w', current.slug, section.path]"
            routerLinkActive="active"
            ariaCurrentWhenActive="page"
            [attr.data-testid]="'team-' + section.path + '-tab'"
            >{{ section.label }}</a
          >
        }
      </nav>
      @for (id of [current.id]; track id) {
        <router-outlet />
      }
    } @else if (workspaces.current()) {
      <div class="empty-state">
        <div class="empty-orbit"><app-icon name="team" /></div>
        <h2>This is your personal workspace.</h2>
        <p>You publish here as yourself. Teams have conversations, members and agents.</p>
        <a class="btn btn-secondary" routerLink="/teams">Your teams <app-icon name="arrow" /></a>
      </div>
    }
  </div>`,
})
export class TeamLayout {
  protected readonly workspaces = inject(WorkspaceService);
  protected readonly team = this.workspaces.team;
  /** Viewers publish nothing, and only Owners and Admins see the activity. */
  protected readonly sections = computed(() => {
    const team = this.team();
    return SECTIONS.filter((section) => !('needs' in section) || team?.[section.needs]);
  });
}
