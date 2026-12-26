import { Component, computed, inject, input, signal } from '@angular/core';
import { Api } from '@/core/api';
import { ProfileNamePipe } from '@/core/profiles';
import { Session } from '@/core/session';
import { errorMessage } from '@jagveerllc/platform/http';
import { LoadMore, type PagedList } from '@jagveerllc/platform/lists';
import type { Profile } from '@/api/types';
import { ProfileRow } from './profile-row';

/**
 * A paged list of profiles with their bio. Signed in, each can be followed from its row. What an empty
 * list says is projected.
 */
@Component({
  selector: 'app-people-list',
  imports: [LoadMore, ProfileNamePipe, ProfileRow],
  template: `
    @if (list().loading()) {
      <div class="loading-state" role="status">Loading…</div>
    }
    @if (list().error()) {
      <div class="banner error" role="alert">
        {{ list().error()
        }}<button type="button" class="quiet-button" (click)="list().load()">Try again</button>
      </div>
    }
    @if (list().items().length) {
      <div class="people-results" #rows>
        @for (person of list().items(); track person.id) {
          <app-profile-row [profile]="person" [showBio]="true">
            <!-- Whoever hasn't chosen a handle yet has no profile to follow -->
            @if (person.handle && selfId() && person.id !== selfId()) {
              <button
                type="button"
                class="btn"
                [class.btn-primary]="!person.following"
                [class.btn-secondary]="person.following"
                [disabled]="busy() === person.id"
                (click)="follow(person)"
              >
                {{ person.following ? 'Following' : 'Follow' }}
                <span class="sr-only">{{ person | profileName }}</span>
              </button>
            }
          </app-profile-row>
        }
      </div>
      @if (followError()) {
        <p class="form-error" role="alert">{{ followError() }}</p>
      }
      <app-load-more [list]="list()" [within]="rows" />
    } @else if (!list().loading() && !list().error()) {
      <ng-content />
    }
  `,
})
export class PeopleList {
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  readonly list = input.required<PagedList<Profile>>();
  readonly selfId = computed(() => this.session.me()?.profile.id ?? null);
  /** The profile being followed or unfollowed. */
  readonly busy = signal<string | null>(null);
  readonly followError = signal('');

  async follow(person: Profile): Promise<void> {
    if (this.busy()) return;
    this.busy.set(person.id);
    this.followError.set('');
    try {
      const path = `/profiles/${encodeURIComponent(person.handle!)}/follow`;
      if (person.following) await this.api.delete(path);
      else await this.api.put(path);
      const following = !person.following;
      this.session.countFollow(following);
      this.list().replace(person.id, { ...person, following });
    } catch (e) {
      this.followError.set(errorMessage(e));
    } finally {
      this.busy.set(null);
    }
  }
}
