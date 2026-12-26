import { NgTemplateOutlet } from '@angular/common';
import { Component, computed, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { errorMessage } from '@jagveerllc/platform/http';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';
import { Announcer } from '@jagveerllc/platform/ui';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import { Icon } from '@/shared/components/icon';
import type { Poll, Post } from '@/api/types';

/** A post's poll: its options to choose from while it is open, and the votes as soon as the server tells them. */
@Component({
  selector: 'app-poll-card',
  imports: [FormsModule, Icon, NgTemplateOutlet, RegionDatePipe],
  template: `
    <form class="poll" (ngSubmit)="vote()">
      <fieldset [disabled]="busy()">
        <legend class="sr-only">Poll</legend>
        @for (option of poll().options; track $index; let i = $index) {
          @if (open()) {
            <label class="poll-option">
              <input type="radio" name="choice" [value]="i" [(ngModel)]="choice" />
              <ng-container [ngTemplateOutlet]="words" [ngTemplateOutletContext]="{ option }" />
            </label>
          } @else {
            <p class="poll-option" [class.chosen]="poll().choice === i">
              <ng-container [ngTemplateOutlet]="words" [ngTemplateOutletContext]="{ option }" />
              @if (poll().choice === i) {
                <app-icon name="badge" /><span class="sr-only">(your vote)</span>
              }
            </p>
          }
        }
      </fieldset>
      <p class="poll-foot">
        @if (open()) {
          <button
            type="submit"
            class="btn btn-secondary btn-sm"
            [disabled]="busy() || choice === null"
          >
            Vote
          </button>
        }
        <span>{{ poll().voteCount }} {{ poll().voteCount === 1 ? 'vote' : 'votes' }}</span>
        @if (poll().endsAt; as endsAt) {
          <span>{{ over() ? 'Ended' : 'Ends' }} {{ endsAt | regionDate: 'monthDayTime' }}</span>
        } @else {
          <span
            >Open for {{ poll().days }} {{ poll().days === 1 ? 'day' : 'days' }} once it is
            published</span
          >
        }
        @if (open()) {
          <span>Your vote is secret and final.</span>
        }
      </p>
      @if (error()) {
        <p class="form-error" role="alert">{{ error() }}</p>
      }
    </form>
    <ng-template #words let-option="option">
      <span class="poll-text">{{ option.text }}</span>
      @if (option.voteCount !== null) {
        <span class="poll-share">{{ share(option.voteCount) }}%</span>
        <span class="poll-bar" [style.width.%]="share(option.voteCount)"></span>
      }
    </ng-template>
  `,
  styles: `
    .poll {
      margin: 0 0 0.8rem;
    }
    .poll fieldset {
      display: grid;
      gap: 0.4rem;
      min-width: 0;
    }
    .poll-option {
      position: relative;
      display: flex;
      align-items: center;
      gap: 0.5rem;
      min-height: 2.25rem;
      padding: 0.4rem 0.7rem;
      overflow: hidden;
      border: 1px solid var(--color-line-strong);
      border-radius: 0.6rem;
      font-size: 0.85rem;
    }
    .poll-option.chosen {
      border-color: var(--accent-fg);
    }
    .poll-option:has(input) {
      cursor: pointer;
    }
    .poll-option > :not(.poll-bar, .sr-only) {
      position: relative;
      z-index: 1;
    }
    .poll-text {
      min-width: 0;
      overflow-wrap: anywhere;
    }
    .poll-option app-icon {
      order: 1;
      flex-shrink: 0;
      width: 0.95rem;
      height: 0.95rem;
      color: var(--accent-fg);
    }
    .poll-share {
      order: 2;
      margin-left: auto;
      font-variant-numeric: tabular-nums;
    }
    .poll-bar {
      position: absolute;
      inset: 0 auto 0 0;
      background: var(--color-surface-3);
    }
    .poll-foot {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 0.3rem 0.9rem;
      margin-top: 0.5rem;
      color: var(--color-fg-3);
      font-size: 0.75rem;
    }
    @media (forced-colors: active) {
      .poll-option.chosen {
        border: 2px solid Highlight;
      }
      .poll-bar {
        border-bottom: 3px solid CanvasText;
      }
    }
  `,
})
export class PollCard {
  readonly poll = input.required<Poll>();
  readonly postId = input.required<string>();
  /** Whether this person may answer here at all. */
  readonly answerable = input(false);
  readonly changed = output<Poll>();
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly announcer = inject(Announcer);
  protected readonly over = computed(() => {
    const { endsAt } = this.poll();
    return !!endsAt && new Date(endsAt).getTime() <= Date.now();
  });
  /** Nobody votes twice. */
  protected readonly open = computed(
    () => this.answerable() && !this.over() && this.poll().choice === null
  );
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected choice: number | null = null;

  protected share(votes: number): number {
    return Math.round((100 * votes) / Math.max(1, this.poll().voteCount));
  }

  protected async vote(): Promise<void> {
    if (!this.session.me()) return this.session.auth.login();
    if (this.busy() || this.choice === null) return;
    this.busy.set(true);
    this.error.set('');
    try {
      const { poll } = await this.api.put<Post>(`/posts/${this.postId()}/vote`, {
        choice: this.choice,
      });
      this.announcer.announce('You voted.');
      this.changed.emit(poll!);
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
}
