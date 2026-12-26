import { Component, inject, signal } from '@angular/core';
import { errorMessage } from '@jagveerllc/platform/http';
import { Announcer } from '@jagveerllc/platform/ui';
import { Api, workspacePath } from '@/core/api';
import { WorkspaceService } from '@/core/workspaces';
import type { Workspace } from '@/api/types';

/** `/w/:slug/settings/conversations`: who writes in a team's own conversations, for its Owners and Admins. */
@Component({
  selector: 'app-conversation-settings-page',
  template: `
    @if (workspaces.current(); as team) {
      <div class="page">
        <div class="page-header">
          <div>
            <h1 class="page-title">Conversations</h1>
            <p class="page-subtitle">
              Owners, Admins and Members write in the team’s own conversations. Viewers read them.
            </p>
          </div>
        </div>
        @if (error()) {
          <div class="banner error mb-6" role="alert">{{ error() }}</div>
        }
        <section class="card">
          <div class="setting setting-inline">
            <label class="text-sm font-medium text-fg" for="viewers-can-reply"
              >Viewers can reply</label
            >
            <input
              #viewers
              id="viewers-can-reply"
              type="checkbox"
              role="switch"
              class="switch"
              [checked]="team.viewersCanReply"
              [disabled]="saving()"
              (change)="letViewersReply(team, viewers)"
            />
          </div>
        </section>
      </div>
    }
  `,
})
export class ConversationSettingsPage {
  readonly workspaces = inject(WorkspaceService);
  private readonly api = inject(Api);
  private readonly announcer = inject(Announcer);
  readonly saving = signal(false);
  readonly error = signal('');

  async letViewersReply(team: Workspace, box: HTMLInputElement): Promise<void> {
    const viewersCanReply = box.checked;
    this.saving.set(true);
    this.error.set('');
    try {
      const saved = await this.api.patch<Workspace>(workspacePath(team.slug), { viewersCanReply });
      this.workspaces.setWorkspaces(
        this.workspaces.workspaces().map((w) => (w.id === saved.id ? saved : w))
      );
      this.announcer.announce(`Viewers can${viewersCanReply ? '' : '’t'} reply. Saved.`);
    } catch (e) {
      // Show what is still stored.
      box.checked = !viewersCanReply;
      this.error.set(errorMessage(e));
    } finally {
      this.saving.set(false);
    }
  }
}
