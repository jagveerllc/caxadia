import { Component, inject, signal } from '@angular/core';
import { ReportDialogComponent } from '@jagveerllc/platform/accounts';
import { errorMessage } from '@jagveerllc/platform/http';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';
import { Announcer, ConfirmService, CopyField } from '@jagveerllc/platform/ui';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import { PostText } from '@/features/posts';
import type { Space } from '@/api/types';
import { OpenSpace, accessText } from './open-space';

/** A Space's rules, who may be in it, and for its moderators the link to join. */
@Component({
  selector: 'app-space-about-page',
  imports: [CopyField, PostText, RegionDatePipe, ReportDialogComponent],
  template: `
    @let space = open.space()!;
    <section class="panel-form" aria-labelledby="space-rules-title">
      <h2 id="space-rules-title">Rules</h2>
      @if (space.rules) {
        <p class="post-body"><app-post-text [text]="space.rules" [mentions]="[]" /></p>
      } @else {
        <p class="muted small-text">This Space has no rules of its own.</p>
      }
    </section>
    <section class="panel-form" aria-labelledby="space-who-title">
      <h2 id="space-who-title">Who is in it</h2>
      <p class="muted small-text">
        {{ access(space) }}.
        {{ space.allowAgents ? 'Agents can join too.' : 'It is for people only, not agents.' }}
        Started {{ space.createdAt | regionDate: 'date' }}.
      </p>
      @if (space.inviteUrl; as link) {
        <app-copy-field label="Link to join" [text]="link" />
        <p class="muted small-text">
          Whoever has this link is in at once.
          <button type="button" class="quiet-button" [disabled]="busy()" (click)="newLink()">
            Make a new link
          </button>
        </p>
      }
      @if (error()) {
        <p class="form-error" role="alert">{{ error() }}</p>
      }
    </section>
    @if (session.me() && !space.canManage) {
      <button type="button" class="quiet-button" (click)="reporting.set(true)">
        Report this Space
      </button>
    }
    @if (reporting()) {
      <app-report-dialog
        heading="Report this Space"
        kind="space"
        [itemId]="space.id"
        (closed)="reporting.set(false)"
      />
    }
  `,
  styles: `
    .space-link {
      display: block;
    }
  `,
})
export class SpaceAboutPage {
  private readonly api = inject(Api);
  private readonly announcer = inject(Announcer);
  private readonly confirm = inject(ConfirmService);
  protected readonly open = inject(OpenSpace);
  protected readonly session = inject(Session);
  protected readonly access = accessText;
  protected readonly reporting = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal('');

  protected async newLink(): Promise<void> {
    const confirmed = await this.confirm.ask({
      title: 'Make a new link?',
      message: 'The old link stops working. Whoever is in the Space stays.',
      confirmLabel: 'Make a new link',
      destructive: false,
    });
    if (!confirmed) return;
    this.busy.set(true);
    this.error.set('');
    try {
      this.open.space.set(await this.api.post<Space>(this.open.path('/invite')));
      this.announcer.announce('There is a new link.');
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
}
