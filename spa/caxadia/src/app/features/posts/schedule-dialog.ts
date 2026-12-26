import { Component, OnInit, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Dialog } from '@jagveerllc/platform/ui';
import { localInput } from './post-date';

/** Asks when a draft is published. */
@Component({
  selector: 'app-schedule-dialog',
  imports: [FormsModule, Dialog],
  template: `
    <app-dialog
      heading="When should it be published?"
      panelClass="max-w-md"
      (closed)="closed.emit()"
    >
      <form class="contents" (ngSubmit)="choose()">
        <div class="dialog-body schedule">
          <label for="publish-at">Date and time</label
          ><input
            id="publish-at"
            name="publishAt"
            type="datetime-local"
            class="input"
            aria-describedby="publish-at-note"
            [min]="earliest()"
            [(ngModel)]="time"
            required
          />
          <p id="publish-at-note" class="muted small-text">
            It is saved as a draft and published then as {{ author() }}. Times are in your time zone
            ({{ timeZone }}).
          </p>
          @if (error()) {
            <p class="form-error" role="alert">{{ error() }}</p>
          }
        </div>
        <div class="dialog-footer">
          @if (current()) {
            <button type="button" class="btn btn-ghost" (click)="chosen.emit(null)">
              Cancel schedule
            </button>
          }
          <button type="submit" class="btn btn-primary">
            {{ current() ? 'Change schedule' : 'Schedule' }}
          </button>
        </div>
      </form>
    </app-dialog>
  `,
  styles: `
    .schedule {
      display: grid;
      gap: 0.4rem;
    }
    .schedule label {
      font-size: 0.75rem;
      color: var(--color-fg-2);
    }
  `,
})
export class ScheduleDialog implements OnInit {
  /** When it is published as things are; null while it isn't scheduled. */
  readonly current = input<string | null>(null);
  readonly author = input.required<string>();
  /** The time, or null to publish it at no time. */
  readonly chosen = output<string | null>();
  readonly closed = output<void>();
  protected readonly error = signal('');
  protected readonly timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone;
  /** As `datetime-local` writes it: local time, without a zone. */
  time = '';

  ngOnInit(): void {
    const current = this.current();
    this.time = localInput(current ? new Date(current) : tomorrowMorning());
  }

  /** The earliest time on offer: now, in local time. */
  protected earliest(): string {
    return localInput(new Date());
  }

  choose(): void {
    const when = new Date(this.time);
    if (when.getTime() > Date.now()) this.chosen.emit(when.toISOString());
    else this.error.set('Choose a time in the future.');
  }
}

/** The first suggestion: 9 in the morning, tomorrow. */
function tomorrowMorning(): Date {
  const date = new Date();
  date.setDate(date.getDate() + 1);
  date.setHours(9, 0, 0, 0);
  return date;
}
