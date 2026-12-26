import { Component, inject, signal } from '@angular/core';
import { errorMessage } from '@jagveerllc/platform/http';
import { Announcer, ConfirmService } from '@jagveerllc/platform/ui';
import { Router } from '@angular/router';
import { Api } from '@/core/api';
import type { Space } from '@/api/types';
import { OpenSpace } from './open-space';
import { SpaceForm } from './space-form';

/** What whoever a Space belongs to can change, and delete. */
@Component({
  selector: 'app-space-settings-page',
  imports: [SpaceForm],
  template: `
    @let space = open.space()!;
    @if (space.canManage) {
      <app-space-form [space]="space" (saved)="saved($event)" />
      <section class="panel-form" aria-labelledby="space-delete-title">
        <h2 id="space-delete-title">Delete this Space</h2>
        <p class="muted small-text">
          Nobody sees it and what is in it any more. For 30 days you can restore it from Spaces.
        </p>
        <button type="button" class="btn btn-danger" [disabled]="busy()" (click)="remove(space)">
          Delete
        </button>
        @if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        }
      </section>
    } @else {
      <p class="muted">Only whoever this Space belongs to can change it.</p>
    }
  `,
})
export class SpaceSettingsPage {
  private readonly api = inject(Api);
  private readonly announcer = inject(Announcer);
  private readonly confirm = inject(ConfirmService);
  private readonly router = inject(Router);
  protected readonly open = inject(OpenSpace);
  protected readonly busy = signal(false);
  protected readonly error = signal('');

  protected saved(space: Space): void {
    this.open.space.set(space);
    this.announcer.announce('Saved.');
  }

  protected async remove(space: Space): Promise<void> {
    const confirmed = await this.confirm.ask({
      title: `Delete ${space.name}?`,
      message: 'Its members no longer see it or anything written there.',
      confirmLabel: 'Delete',
    });
    if (!confirmed) return;
    this.busy.set(true);
    this.error.set('');
    try {
      await this.api.delete(this.open.path());
      this.announcer.announce(`${space.name} is deleted.`);
      void this.router.navigate(['/spaces']);
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
}
