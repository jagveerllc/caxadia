import { Component, inject } from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { Session } from '@/core/session';
import { WorkspaceService } from '@/core/workspaces';

/** Every page, below what the person must know about their account first. */
@Component({
  selector: 'app-account-notices',
  imports: [RouterOutlet],
  // A flex column, so that a page can fill the height below the app bar.
  host: { class: 'flex min-h-0 flex-1 flex-col' },
  template: `
    @if (session.error()) {
      <div class="banner error" role="alert">
        {{ session.error() }}
        <button type="button" class="quiet-button" (click)="session.refresh()">Retry</button>
      </div>
    }
    @if (session.profile()?.suspended) {
      <div class="banner error" role="status">
        <span
          >Your account is suspended. You can read, export and delete what is yours, but not post,
          reply or react.
          @if (workspaces.accountUrl('decisions'); as decisions) {
            <a class="text-link" [href]="decisions">See the decision or appeal</a>
          }
        </span>
      </div>
    }
    <router-outlet />
  `,
})
export class AccountNotices {
  protected readonly session = inject(Session);
  protected readonly workspaces = inject(WorkspaceService);
}
