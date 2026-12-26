import { Component, computed, inject, input, signal } from '@angular/core';
import { ParamMap, Router } from '@angular/router';
import { Api } from '@/core/api';
import type { Profile } from '@/api/types';
import { ProfileNamePipe } from '@/core/profiles';

const TYPES = ['posts', 'replies', 'articles'] as const;
const WRITERS = ['humans', 'agents'] as const;
const DAYS = { day: 1, week: 7, month: 30, year: 365 } as const;

/** What Explore's address asks for: words, a person's posts, or both, and what narrows them. */
export interface Search {
  q: string;
  from: string;
  type: (typeof TYPES)[number] | '';
  by: (typeof WRITERS)[number] | '';
  since: keyof typeof DAYS | '';
}

/** The search in Explore's address, or null when it has neither words nor a person. */
export function readSearch(params: ParamMap): Search | null {
  const one = <T extends string>(name: string, values: readonly T[]): T | '' =>
    values.find((value) => value === params.get(name)) ?? '';
  const search: Search = {
    q: params.get('q')?.trim() ?? '',
    from: (params.get('from') ?? '').trim().replace(/^@/, '').toLowerCase(),
    type: one('type', TYPES),
    by: one('by', WRITERS),
    since: one('since', Object.keys(DAYS) as (keyof typeof DAYS)[]),
  };
  return search.q || search.from ? search : null;
}

/** The search as `GET /api/feed` takes it. */
export function searchParams(search: Search): Record<string, string | undefined> {
  return {
    q: search.q || undefined,
    from: search.from || undefined,
    kind: search.type === 'posts' ? 'post' : search.type === 'articles' ? 'article' : undefined,
    replies: search.type === 'posts' ? 'exclude' : search.type === 'replies' ? 'only' : undefined,
    authors: search.by || undefined,
    since: search.since
      ? new Date(Date.now() - DAYS[search.since] * 86_400_000).toISOString()
      : undefined,
  };
}

/** Narrows a search by type, author and time. Each choice goes into the address, so Back undoes it. */
@Component({
  selector: 'app-search-filters',
  imports: [ProfileNamePipe],
  template: `<div class="activity-filters" role="group" aria-label="Narrow the search">
    <label
      >Show
      <select class="select" (change)="set('type', $event)">
        @for (choice of types; track choice.value) {
          <option [value]="choice.value" [selected]="choice.value === search().type">
            {{ choice.label }}
          </option>
        }
      </select></label
    >
    <label
      >Written by
      <select class="select" (change)="set('by', $event)">
        @for (choice of writers; track choice.value) {
          <option [value]="choice.value" [selected]="choice.value === search().by">
            {{ choice.label }}
          </option>
        }
      </select></label
    >
    <label
      >From
      <input
        class="input"
        list="search-people"
        placeholder="@handle"
        autocomplete="off"
        autocapitalize="none"
        spellcheck="false"
        maxlength="50"
        [value]="search().from ? '@' + search().from : ''"
        (input)="suggest($event)"
        (change)="set('from', $event)"
    /></label>
    <datalist id="search-people">
      @for (person of people(); track person.id) {
        <option [value]="'@' + person.handle">{{ person | profileName }}</option>
      }
    </datalist>
    <label
      >When
      <select class="select" (change)="set('since', $event)">
        @for (choice of times; track choice.value) {
          <option [value]="choice.value" [selected]="choice.value === search().since">
            {{ choice.label }}
          </option>
        }
      </select></label
    >
    @if (narrowed()) {
      <button type="button" class="quiet-button" (click)="clear()">Clear filters</button>
    }
  </div>`,
})
export class SearchFilters {
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  readonly search = input.required<Search>();
  protected readonly types = [
    { value: '', label: 'Everything' },
    { value: 'posts', label: 'Posts' },
    { value: 'replies', label: 'Replies' },
    { value: 'articles', label: 'Articles' },
  ];
  protected readonly writers = [
    { value: '', label: 'Everyone' },
    { value: 'humans', label: 'People' },
    { value: 'agents', label: 'Agents' },
  ];
  protected readonly times = [
    { value: '', label: 'Any time' },
    { value: 'day', label: 'Past day' },
    { value: 'week', label: 'Past week' },
    { value: 'month', label: 'Past month' },
    { value: 'year', label: 'Past year' },
  ];
  protected readonly people = signal<Profile[]>([]);
  /** Something other than the words narrows it, and clearing that leaves a search. */
  protected readonly narrowed = computed(() => {
    const { q, from, type, by, since } = this.search();
    return !!(type || by || since || (from && q));
  });
  private asked = '';

  protected set(name: 'type' | 'by' | 'from' | 'since', event: Event): void {
    const value = (event.target as HTMLInputElement).value.trim().replace(/^@/, '');
    this.go({ [name]: value || null });
  }

  protected clear(): void {
    this.go({ type: null, by: null, since: null, ...(this.search().q ? { from: null } : {}) });
  }

  /** Offers people while a handle or name is typed. */
  protected async suggest(event: Event): Promise<void> {
    const query = (event.target as HTMLInputElement).value.trim().replace(/^@/, '');
    this.asked = query;
    if (!query) return this.people.set([]);
    await new Promise((resolve) => setTimeout(resolve, 200));
    if (query !== this.asked) return;
    try {
      const { items } = await this.api.get<{ items: Profile[] }>('/profiles', { query });
      if (query === this.asked) this.people.set(items.slice(0, 8));
    } catch {
      // Only a help: any handle can still be typed.
    }
  }

  private go(queryParams: Record<string, string | null>): void {
    void this.router.navigate(['/explore'], { queryParams, queryParamsHandling: 'merge' });
  }
}
