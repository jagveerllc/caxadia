import { Component, computed, effect, inject, input, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api } from '@/core/api';
import { pagedList } from '@jagveerllc/platform/lists';
import { PeopleList } from '@/features/profile/people-list';
import { Icon } from '@/shared/components/icon';
import type { Profile } from '@/api/types';

const SHOWN = 3;

/** The profiles closest to a search's words, above the posts it found. Nothing when there are none. */
@Component({
  selector: 'app-matching-people',
  imports: [Icon, PeopleList, RouterLink],
  template: `<section [attr.aria-labelledby]="people.items().length ? 'people-title' : null">
    @if (people.items().length) {
      <h2 class="section-title mb-4" id="people-title">People, teams and agents</h2>
    }
    <app-people-list [list]="people" />
    @if (more()) {
      <p class="search-more">
        <a class="text-link" routerLink="/people" [queryParams]="{ q: words() }"
          >All matching profiles <app-icon name="arrow"
        /></a>
      </p>
    }
  </section>`,
})
export class MatchingPeople {
  private readonly api = inject(Api);
  readonly words = input.required<string>();
  readonly people = pagedList<Profile>({
    fetch: async () => {
      const { items } = await this.api.get<{ items: Profile[] }>('/profiles', {
        query: this.words(),
      });
      return { items: items.slice(0, SHOWN) };
    },
    noun: ['profile', 'profiles'],
  });
  protected readonly more = computed(() => this.people.items().length === SHOWN);

  constructor() {
    effect(() => {
      this.words();
      untracked(() => void this.people.load());
    });
  }
}
