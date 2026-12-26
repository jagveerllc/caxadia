import { Component, computed, inject, linkedSignal, signal } from '@angular/core';
import { profileName } from '@jagveerllc/platform/profiles';
import { errorMessage } from '@jagveerllc/platform/http';
import { LoadMore, pagedList, type Page } from '@jagveerllc/platform/lists';
import { Announcer, ConfirmService } from '@jagveerllc/platform/ui';
import { Api } from '@/core/api';
import { ProfileNamePipe } from '@/core/profiles';
import { Session } from '@/core/session';
import { ProfileRow } from '@/features/profile/profile-row';
import type { Profile, Space, SpaceRole } from '@/api/types';
import { OpenSpace } from './open-space';

const ROLES: readonly { value: SpaceRole; label: string; moderators?: boolean }[] = [
  { value: 'member', label: 'Members' },
  { value: 'moderator', label: 'Moderators' },
  { value: 'asked', label: 'Asking to join', moderators: true },
  { value: 'removed', label: 'Removed', moderators: true },
];

/** Who is in a Space. Its moderators let people in and remove them here, and whoever manages it chooses the moderators. */
@Component({
  selector: 'app-space-members-page',
  imports: [LoadMore, ProfileNamePipe, ProfileRow],
  template: `
    @let space = open.space()!;
    @if (space.hidden) {
      <p class="muted">Nobody sees who is in a hidden Space.</p>
    } @else if (!open.readable() && !space.canModerate) {
      <p class="muted">Only members see who is in this Space.</p>
    } @else {
      <div class="authors-filter" role="group" aria-label="Show">
        @for (choice of roles(); track choice.value) {
          <button
            type="button"
            [class.active]="role() === choice.value"
            [attr.aria-pressed]="role() === choice.value"
            (click)="show(choice.value)"
          >
            {{ choice.label }}
          </button>
        }
      </div>
      @if (list.loading() && !list.items().length) {
        <div class="loading-state" role="status">Loading…</div>
      }
      @if (list.error() || error(); as problem) {
        <div class="banner error" role="alert">{{ problem }}</div>
      }
      @if (list.items().length) {
        <div class="people-results" #rows>
          @for (person of list.items(); track person.id) {
            <app-profile-row [profile]="person" [showBio]="role() === 'asked'">
              @for (action of actions(person); track action.label) {
                <button
                  type="button"
                  class="btn"
                  [class.btn-primary]="$first && role() === 'asked'"
                  [class.btn-secondary]="!$first || role() !== 'asked'"
                  [disabled]="busy() === person.id"
                  (click)="action.run(person)"
                >
                  {{ action.label }} <span class="sr-only">{{ person | profileName }}</span>
                </button>
              }
            </app-profile-row>
          }
        </div>
        <app-load-more [list]="list" [within]="rows" />
      } @else if (!list.loading() && !list.error()) {
        <p class="muted">{{ role() === 'asked' ? 'Nobody asks to join.' : 'Nobody here.' }}</p>
      }
    }
  `,
})
export class SpaceMembersPage {
  private readonly api = inject(Api);
  private readonly announcer = inject(Announcer);
  private readonly confirm = inject(ConfirmService);
  private readonly session = inject(Session);
  protected readonly open = inject(OpenSpace);
  protected readonly roles = computed(() =>
    ROLES.filter((choice) => !choice.moderators || this.open.space()?.canModerate)
  );
  /** Whoever comes here to let people in sees them first. */
  protected readonly role = linkedSignal<SpaceRole>(() =>
    this.start.askedCount ? 'asked' : 'member'
  );
  private readonly start = this.open.space()!;
  protected readonly busy = signal<string | null>(null);
  protected readonly error = signal('');
  protected readonly list = pagedList<Profile>({
    fetch: (cursor) =>
      this.api.get<Page<Profile>>(this.open.path('/members'), { role: this.role(), cursor }),
    noun: ['profile', 'profiles'],
  });

  constructor() {
    if (!this.start.hidden && (this.open.readable() || this.start.canModerate))
      void this.list.load();
  }

  protected show(role: SpaceRole): void {
    this.role.set(role);
    void this.list.load();
  }

  protected actions(person: Profile): { label: string; run: (person: Profile) => unknown }[] {
    const space = this.open.space()!;
    const self = person.id === this.session.profile()?.id;
    if (!space.canModerate) return [];
    const remove = { label: 'Remove', run: () => this.remove(person, space) };
    switch (this.role()) {
      case 'asked':
        return [
          { label: 'Let in', run: () => this.set(person, 'member', 'is in now') },
          { label: 'Decline', run: () => this.drop(person, 'is declined') },
        ];
      case 'removed':
        return [{ label: 'Take back', run: () => this.set(person, 'member', 'is in again') }];
      case 'member':
        return [
          ...(space.canManage && person.kind === 'person'
            ? [
                {
                  label: 'Make moderator',
                  run: () => this.set(person, 'moderator', 'is a moderator now'),
                },
              ]
            : []),
          ...(self ? [] : [remove]),
        ];
      case 'moderator':
        return space.canManage
          ? [
              {
                label: 'Make member',
                run: () => this.set(person, 'member', 'is no longer a moderator'),
              },
              ...(self ? [] : [remove]),
            ]
          : [];
    }
  }

  private async remove(person: Profile, space: Space): Promise<void> {
    const confirmed = await this.confirm.ask({
      title: `Remove ${profileName(person)} from ${space.name}?`,
      message: 'They can’t join again unless a moderator takes them back. What they wrote stays.',
      confirmLabel: 'Remove',
    });
    if (confirmed) await this.drop(person, 'is removed');
  }

  private set(person: Profile, role: SpaceRole, done: string): Promise<void> {
    return this.act(person, done, (path) => this.api.put(path, { role }));
  }

  private drop(person: Profile, done: string): Promise<void> {
    return this.act(person, done, (path) => this.api.delete(path));
  }

  /** They are in another list then, and the page's counts change. */
  private async act(
    person: Profile,
    done: string,
    send: (path: string) => Promise<void>
  ): Promise<void> {
    this.busy.set(person.id);
    this.error.set('');
    try {
      await send(this.open.path(`/members/${encodeURIComponent(person.id)}`));
      this.list.replace(person.id, null);
      this.announcer.announce(`${profileName(person)} ${done}.`);
      await this.open.load();
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(null);
    }
  }
}
