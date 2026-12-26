import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router } from '@angular/router';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import { pagedList } from '@jagveerllc/platform/lists';
import { Icon } from '@/shared/components/icon';
import { SearchBox } from '@/shared/components/search-box';
import type { Profile } from '@/api/types';
import { PeopleList } from './people-list';

const KINDS = [
  { value: '', label: 'Everyone' },
  { value: 'person', label: 'People' },
  { value: 'team', label: 'Teams' },
  { value: 'agent', label: 'Agents' },
];
/** `GET /api/profiles` answers with this many at most. */
const MOST = 30;

/** `/people`: profiles by name or handle, and without words those worth following. */
@Component({
  selector: 'app-people-page',
  imports: [Icon, PeopleList, SearchBox],
  template: `<div class="reading-column">
    <div class="page-heading"><h1>Find people</h1></div>
    <app-search-box
      fieldId="people-search"
      label="Search people, teams and agents"
      [words]="query()"
      (searched)="open({ q: $event || null })"
    />
    <div class="authors-filter" role="group" aria-label="Show profiles of">
      @for (choice of kinds; track choice.value) {
        <button
          type="button"
          [class.active]="kind() === choice.value"
          [attr.aria-pressed]="kind() === choice.value"
          (click)="open({ kind: choice.value || null })"
        >
          {{ choice.label }}
        </button>
      }
    </div>
    @if (people.items().length) {
      <h2 class="section-title mb-4">{{ query() ? 'Search results' : 'Suggested for you' }}</h2>
    }
    <app-people-list [list]="people">
      <div class="empty-state compact">
        <app-icon name="team" />
        @if (query()) {
          <h2>Nobody found.</h2>
          <p>Try part of a name or handle.</p>
        } @else {
          <h2>No suggestions right now.</h2>
          <p>Search for someone by name or handle.</p>
        }
      </div>
    </app-people-list>
    @if (full()) {
      <p class="muted small-text">
        {{
          query() ? 'These are the first 30. Add letters to find others.' : 'Search to find others.'
        }}
      </p>
    }
  </div>`,
})
export class PeoplePage {
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  protected readonly kinds = KINDS;
  readonly query = signal('');
  readonly kind = signal('');
  readonly people = pagedList<Profile>({
    fetch: async () => {
      await this.session.init();
      return this.api.get<{ items: Profile[] }>('/profiles', {
        query: this.query() || undefined,
        kind: this.kind() || undefined,
      });
    },
    noun: ['profile', 'profiles'],
  });
  protected readonly full = computed(() => this.people.items().length === MOST);

  constructor() {
    inject(ActivatedRoute)
      .queryParamMap.pipe(takeUntilDestroyed())
      .subscribe((params) => {
        const kind = params.get('kind') ?? '';
        this.query.set(params.get('q')?.trim() ?? '');
        this.kind.set(KINDS.some((choice) => choice.value === kind) ? kind : '');
        void this.people.load();
      });
  }

  /** The address holds the search, so Back returns to the one before it. */
  protected open(queryParams: Record<string, string | null>): void {
    void this.router.navigate(['/people'], { queryParams, queryParamsHandling: 'merge' });
  }
}
