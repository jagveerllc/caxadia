import { Component, computed, inject, input, output } from '@angular/core';
import { RouterLink } from '@angular/router';
import { formatDate } from '@jagveerllc/platform/i18n';
import { profileName } from '@jagveerllc/platform/profiles';
import { saveBlob } from '@jagveerllc/platform/ui';
import { Icon } from '@/shared/components/icon';
import type { PlannedEvent, Post } from '@/api/types';
import { calendarFile } from './calendar-file';
import { PostLinks } from './post-link';
import { PostText } from './post-text';

const TIME = { hour: 'numeric', minute: '2-digit' } as const;
const DAY = { weekday: 'short', month: 'short', day: 'numeric', year: 'numeric' } as const;
/** With the zone: who reads it can be somewhere else than who wrote it. */
const ZONED = { ...TIME, timeZoneName: 'short' } as const;

/** The event a post announces: when and where it is, who comes, and a way into one's own calendar. */
@Component({
  selector: 'app-event-card',
  imports: [Icon, PostText, RouterLink],
  template: `
    <div class="event" role="group" aria-label="Event">
      <app-icon name="calendar" />
      <div class="event-words">
        <strong>{{ when() }}</strong>
        @if (event().place; as place) {
          <span><app-post-text [text]="place" /></span>
        }
        <div class="event-foot">
          @if (event().over) {
            <span>This event is over.</span>
          } @else if (answerable()) {
            <button
              type="button"
              class="btn btn-sm"
              [class.btn-primary]="!event().coming"
              [class.btn-secondary]="event().coming"
              [attr.aria-pressed]="event().coming"
              (click)="coming.emit()"
            >
              @if (event().coming) {
                <app-icon name="badge" />
              }
              I’m coming
            </button>
          }
          @if (event().comingCount; as count) {
            <a [routerLink]="['/posts', post().id, 'coming']"
              >{{ count }} {{ event().over ? 'said that they were coming' : 'coming' }}</a
            >
          }
          @if (post().status === 'published' && !event().over) {
            <button type="button" class="quiet-button" (click)="toCalendar()">
              Add to calendar
            </button>
          }
        </div>
      </div>
    </div>
  `,
  styles: `
    .event {
      display: flex;
      gap: 0.75rem;
      margin: 0 0 0.8rem;
      padding: 0.8rem 1rem;
      border: 1px solid var(--color-line-strong);
      border-radius: 0.7rem;
      font-size: 0.8rem;
    }
    .event > app-icon {
      flex-shrink: 0;
      width: 1.2rem;
      height: 1.2rem;
      color: var(--color-fg-3);
    }
    .event-words {
      display: grid;
      gap: 0.25rem;
      min-width: 0;
      color: var(--color-fg-2);
      overflow-wrap: anywhere;
    }
    .event-words strong {
      color: var(--color-fg);
    }
    .event-foot {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 0.4rem 1rem;
      margin-top: 0.3rem;
    }
    .event-foot app-icon {
      width: 0.9rem;
      height: 0.9rem;
    }
  `,
})
export class EventCard {
  readonly event = input.required<PlannedEvent>();
  readonly post = input.required<Post>();
  /** Whether this person may say that they come. */
  readonly answerable = input(false);
  /** "I'm coming" was pressed. */
  readonly coming = output<void>();
  private readonly links = inject(PostLinks);
  /** "Thu, Jan 8, 2026, 6:00 PM to 8:00 PM GMT+1" */
  protected readonly when = computed(() => {
    const { startsAt, endsAt } = this.event();
    if (!endsAt) return formatDate(startsAt, { ...DAY, ...ZONED });
    const sameDay = formatDate(startsAt, DAY) === formatDate(endsAt, DAY);
    return `${formatDate(startsAt, { ...DAY, ...TIME })} to ${formatDate(endsAt, sameDay ? ZONED : { ...DAY, ...ZONED })}`;
  });

  protected toCalendar(): void {
    const post = this.post();
    const [title] = post.body.trim().split('\n');
    const file = calendarFile({
      ...this.event(),
      id: post.id,
      title: (title || `Event of ${profileName(post.author)}`).slice(0, 120),
      text: post.body,
      link: this.links.for(post),
    });
    saveBlob(new Blob([file], { type: 'text/calendar;charset=utf-8' }), 'event.ics');
  }
}
