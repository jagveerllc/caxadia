import { Component, DestroyRef, inject, input, type OnInit, signal } from '@angular/core';
import { errorMessage } from '@jagveerllc/platform/http';
import { LoadMore, pagedList } from '@jagveerllc/platform/lists';
import { Api } from '@/core/api';
import { ProfileNamePipe } from '@/core/profiles';
import { ProfileRow } from '@/features/profile/profile-row';
import type { Profile, ProfileList } from '@/api/types';

/** A card of `/settings/feed`: profiles you chose for something here, the latest first, each with the button that takes it back. */
@Component({
  selector: 'app-chosen-profiles-panel',
  host: { class: 'block' },
  imports: [LoadMore, ProfileNamePipe, ProfileRow],
  template: `
    <section class="card" [attr.aria-labelledby]="choice() + '-title'">
      <h2 [id]="choice() + '-title'" class="card-title mb-1">{{ heading() }}</h2>
      <p class="mb-4 text-sm text-fg-2"><ng-content /></p>
      @if (error()) {
        <div class="banner error" role="alert">{{ error() }}</div>
      }
      @if (list.error(); as failed) {
        <div class="banner error" role="alert">
          {{ failed
          }}<button type="button" class="quiet-button" (click)="list.load()">Try again</button>
        </div>
      } @else if (list.loading() && !list.items().length) {
        <p class="text-sm text-fg-3" role="status">Loading…</p>
      } @else if (!list.items().length) {
        <p class="text-sm text-fg-3">{{ empty() }}</p>
      }
      <div class="relationship-list" [attr.data-testid]="choice()" #rows>
        @for (person of list.items(); track person.id) {
          <app-profile-row [profile]="person">
            <button
              type="button"
              class="btn btn-secondary"
              [disabled]="busy()"
              (click)="undo(person)"
            >
              {{ undoLabel() }} <span class="sr-only">{{ person | profileName }}</span>
            </button>
          </app-profile-row>
        }
      </div>
      <app-load-more [list]="list" [within]="rows" label="Show more" [quiet]="true" />
    </section>
  `,
})
export class ChosenProfilesPanel implements OnInit {
  readonly heading = input.required<string>();
  /** What the list is at in the API, under `/me`. */
  readonly path = input.required<string>();
  /** What one of them is at, under `/profiles/{handle}`. */
  readonly choice = input.required<string>();
  readonly undoLabel = input.required<string>();
  readonly empty = input.required<string>();

  private readonly api = inject(Api);
  readonly list = pagedList<Profile>({
    fetch: (cursor) => this.api.get<ProfileList>(`/me/${this.path()}`, { cursor }),
    noun: ['profile', 'profiles'],
  });
  readonly busy = signal(false);
  readonly error = signal('');
  private alive = true;

  constructor() {
    inject(DestroyRef).onDestroy(() => (this.alive = false));
  }

  ngOnInit(): void {
    void this.list.load();
  }

  async undo(person: Profile): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      await this.api.delete(`/profiles/${encodeURIComponent(person.handle!)}/${this.choice()}`);
      if (this.alive) this.list.replace(person.id, null);
    } catch (e) {
      if (this.alive) this.error.set(errorMessage(e));
    } finally {
      if (this.alive) this.busy.set(false);
    }
  }
}
