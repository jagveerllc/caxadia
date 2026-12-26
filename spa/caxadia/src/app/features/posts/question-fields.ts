import {
  Component,
  ElementRef,
  Injector,
  afterNextRender,
  inject,
  input,
  output,
  viewChildren,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Icon } from '@/shared/components/icon';
import { localInput } from './post-date';
import type { Writing, WrittenPoll } from './writing';

/** The most options of a poll. The server refuses more. */
const MAX_OPTIONS = 4;

/** What a new post asks its readers, as it is written: the options of a poll, or the time and place of an event. */
@Component({
  selector: 'app-question-fields',
  imports: [FormsModule, Icon],
  template: `
    @if (writing().poll(); as poll) {
      <fieldset class="question" [disabled]="disabled()">
        <legend>Poll</legend>
        @for (option of poll.options; track $index; let i = $index) {
          <div class="question-option">
            <input
              #box
              class="input"
              [attr.aria-label]="'Option ' + (i + 1)"
              [placeholder]="'Option ' + (i + 1)"
              maxlength="60"
              autocomplete="off"
              [(ngModel)]="poll.options[i]"
            />
            @if (poll.options.length > 2) {
              <button
                type="button"
                class="icon-button"
                [attr.aria-label]="'Remove option ' + (i + 1)"
                title="Remove this option"
                (click)="removeOption(poll, i)"
              >
                <app-icon name="close" />
              </button>
            }
          </div>
        }
        <div class="question-foot">
          @if (poll.options.length < most) {
            <button type="button" class="quiet-button" (click)="addOption(poll)">
              Add an option
            </button>
          }
          <label
            >Open for
            <select class="select text-xs" [(ngModel)]="poll.days">
              @for (days of lengths; track days) {
                <option [ngValue]="days">{{ days }} {{ days === 1 ? 'day' : 'days' }}</option>
              }
            </select></label
          >
          <button type="button" class="quiet-button" (click)="writing().poll.set(null); left()">
            Remove poll
          </button>
        </div>
      </fieldset>
    }
    @if (writing().event(); as event) {
      <fieldset class="question" [disabled]="disabled()">
        <legend>Event</legend>
        <div class="question-times">
          <label
            >Starts<input
              #box
              class="input"
              type="datetime-local"
              required
              [min]="now()"
              [(ngModel)]="event.start"
          /></label>
          <label
            >Ends, if you know<input
              class="input"
              type="datetime-local"
              [min]="event.start"
              [(ngModel)]="event.end"
          /></label>
        </div>
        <label
          >Where<input
            class="input"
            maxlength="120"
            autocomplete="off"
            placeholder="A place or a link"
            [(ngModel)]="event.place"
        /></label>
        <div class="question-foot">
          <span class="small-text">Times are in your time zone ({{ timeZone }}).</span>
          @if (!published()) {
            <button type="button" class="quiet-button" (click)="writing().event.set(null); left()">
              Remove event
            </button>
          } @else {
            <span class="small-text">People who are coming hear of a new time or place.</span>
          }
        </div>
      </fieldset>
    }
  `,
  styles: `
    .question {
      display: grid;
      gap: 0.5rem;
      min-width: 0;
      margin: 0.6rem 0 0;
      padding: 0.6rem 0.8rem 0.8rem;
      border: 1px solid var(--color-line-strong);
      border-radius: 0.7rem;
    }
    .question legend {
      padding: 0 0.3rem;
      font-size: 0.75rem;
      font-weight: 600;
      color: var(--color-fg-2);
    }
    .question label {
      font-size: 0.75rem;
      color: var(--color-fg-2);
    }
    .question-option {
      display: flex;
      align-items: center;
      gap: 0.4rem;
    }
    .question-option .input {
      min-width: 0;
      flex: 1;
    }
    .question-times {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(min(12rem, 100%), 1fr));
      gap: 0.5rem;
    }
    .question-foot label {
      display: flex;
      align-items: center;
      gap: 0.5rem;
    }
    .question-foot {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 0.4rem 1rem;
      color: var(--color-fg-3);
    }
  `,
})
export class QuestionFields {
  readonly writing = input.required<Writing>();
  readonly disabled = input(false);
  /** The post is out already: its event can move, but not go. */
  readonly published = input(false);
  /** Options were added or removed, or the whole question. What is typed is an `input` event. */
  readonly changed = output<void>();
  /** The question is gone, and the focus with it. */
  readonly removed = output<void>();
  private readonly injector = inject(Injector);
  private readonly boxes = viewChildren<ElementRef<HTMLInputElement>>('box');
  protected readonly most = MAX_OPTIONS;
  protected readonly lengths = [1, 3, 7, 14];
  protected readonly timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone;

  focus(index = 0): void {
    afterNextRender(() => queueMicrotask(() => this.boxes()[index]?.nativeElement.focus()), {
      injector: this.injector,
    });
  }

  protected now(): string {
    return localInput(new Date());
  }

  protected addOption(poll: WrittenPoll): void {
    poll.options.push('');
    this.focus(poll.options.length - 1);
    this.changed.emit();
  }

  protected removeOption(poll: WrittenPoll, index: number): void {
    poll.options.splice(index, 1);
    this.focus(Math.max(0, index - 1));
    this.changed.emit();
  }

  protected left(): void {
    this.changed.emit();
    this.removed.emit();
  }
}
