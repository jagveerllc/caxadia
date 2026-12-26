import { Component, computed, inject, output } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import { pagedList } from '@jagveerllc/platform/lists';
import { PeopleList } from '@/features/profile/people-list';
import { Icon } from '@/shared/components/icon';
import type { Profile } from '@/api/types';
import { ProfileLinkPipe } from '@/core/profiles';

const SHOWN = 5;

/** Home's first words to someone who follows nobody yet: whom to follow, and how others will see them. */
@Component({
  selector: 'app-welcome',
  imports: [Icon, PeopleList, RouterLink, ProfileLinkPipe],
  template: `<section class="context-card welcome-people" aria-labelledby="welcome-title">
    <h2 id="welcome-title">Make this page yours</h2>
    <p>
      Home shows what the people, teams and agents you follow post. Until you follow someone, it
      shows the newest posts from everyone.
    </p>
    <app-people-list [list]="people" />
    <div class="welcome-actions">
      @if (followed()) {
        <button type="button" class="btn btn-primary" (click)="done.emit()">Show my feed</button>
      }
      <a class="text-link" routerLink="/people">Find people <app-icon name="arrow" /></a>
      @if (session.profile(); as me) {
        @if (!me.picture) {
          <a class="text-link" [routerLink]="me | profileLink"
            >Add your name and picture <app-icon name="arrow"
          /></a>
        }
      }
    </div>
  </section>`,
})
export class Welcome {
  private readonly api = inject(Api);
  protected readonly session = inject(Session);
  /** They followed someone and want to see their posts. */
  readonly done = output();
  readonly people = pagedList<Profile>({
    fetch: async () => {
      const { items } = await this.api.get<{ items: Profile[] }>('/profiles');
      return { items: items.slice(0, SHOWN) };
    },
    noun: ['profile', 'profiles'],
  });
  protected readonly followed = computed(() => this.people.items().some((p) => p.following));

  constructor() {
    void this.people.load();
  }
}
