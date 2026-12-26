import { Component, inject } from '@angular/core';
import { WorkspaceService } from '@/core/workspaces';
import { ExportsPanel } from './exports-panel';

/** `/settings/export`: a copy of what the person wrote and chose. */
@Component({
  selector: 'app-account-export-page',
  imports: [ExportsPanel],
  template: `
    <div class="page">
      <div class="page-header">
        <div>
          <h1 class="page-title">Export</h1>
          <p class="page-subtitle">A copy of what you wrote, to keep.</p>
        </div>
      </div>
      <app-exports-panel />
    </div>
  `,
})
export class AccountExportPage {}

/** `/w/:slug/settings/export`: a copy of a team's work, for its Owners. */
@Component({
  selector: 'app-team-export-page',
  imports: [ExportsPanel],
  template: `
    @if (workspaces.current(); as team) {
      <div class="page">
        <div class="page-header">
          <div>
            <h1 class="page-title">Export</h1>
            <p class="page-subtitle">A copy of {{ team.name }}, to keep.</p>
          </div>
        </div>
        <app-exports-panel [team]="team" />
      </div>
    }
  `,
})
export class TeamExportPage {
  protected readonly workspaces = inject(WorkspaceService);
}
