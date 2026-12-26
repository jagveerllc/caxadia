import { Component, computed, inject, signal } from '@angular/core';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, workspacePath } from '@/core/api';
import { errorMessage } from '@jagveerllc/platform/http';
import { WorkspaceService } from '@/core/workspaces';
import { LoadMore, pagedList } from '@jagveerllc/platform/lists';
import { ProfileLabel } from '@/features/posts';
import { Icon } from '@/shared/components/icon';
import type { ActivityEntry, ActivityPage, Profile, WorkspaceDetail } from '@/api/types';
import { activitySegments, viaText } from './activity-text';
import { profileName } from '@jagveerllc/platform/profiles';
import { ProfileLinkPipe, fullName } from '@/core/profiles';
import { PictureLink } from '@/shared/components/picture-link';

/** The page's filter, as the URL keeps it: everyone, people or agents, one member, or one API key. */
interface ActivityFilter {
  actors: 'humans' | 'agents' | null;
  actor: string | null;
  credential: string | null;
}

const PAGE_SIZE = 50;

/**
 * A team's activity (`/w/:slug/activity`, Owners and Admins): who did what, newest first, and for
 * an agent or a person's own token, which API key they acted through. The filter lives in the
 * URL (`actors`, `actor`, `credential`) so that an entry's link opens everything its key did.
 */
@Component({
  selector: 'app-team-activity-page',
  imports: [
    RegionDatePipe,
    FormsModule,
    RouterLink,
    PictureLink,
    ProfileLabel,
    ProfileLinkPipe,
    Icon,
    LoadMore,
  ],
  template: `
    @if (team.canManage) {
      <div class="activity-filters">
        <label for="activity-who">Show</label
        ><select
          class="input"
          id="activity-who"
          [ngModel]="choice()"
          (ngModelChange)="choose($event)"
          data-testid="activity-who"
        >
          <option value="">Everyone</option>
          <option value="humans">People</option>
          <option value="agents">Agents</option>
          @if (members().length) {
            <optgroup label="One member">
              @for (member of members(); track member.id) {
                <option [value]="'actor:' + member.id">
                  {{ fullName(member) }}
                </option>
              }
            </optgroup>
          }
          @if (filter().credential) {
            <option [value]="'credential:' + filter().credential">
              {{ credentialLabel() }}
            </option>
          }
        </select>
        @if (filter().actor || filter().credential) {
          <button type="button" class="btn btn-ghost" (click)="choose('')">Show everyone</button>
        }
      </div>
      @if (error()) {
        <div class="banner error" role="alert">
          {{ error()
          }}<button type="button" class="quiet-button" (click)="list.load()">Try again</button>
        </div>
      }
      @if (loading() && !items().length) {
        <div class="loading-state" role="status">Loading activity…</div>
      }
      <ol class="activity-log" data-testid="activity-log" #entries>
        @for (entry of items(); track entry.id) {
          <li [attr.data-action]="entry.action" data-testid="activity-entry">
            @if (entry.actor; as actor) {
              <app-picture-link [profile]="actor" />
            } @else {
              <span class="avatar" aria-hidden="true">?</span>
            }
            <div class="activity-text">
              <p>
                @if (entry.actor; as actor) {
                  <a [routerLink]="actor | profileLink"><app-profile-label [profile]="actor" /></a>
                } @else {
                  Someone you can’t see
                }
                @for (segment of segments(entry); track $index) {
                  @if (segment.link) {
                    <a [routerLink]="segment.link">{{ segment.text }}</a>
                  } @else {
                    {{ segment.text }}
                  }
                }
              </p>
              <p class="muted small-text">
                <time [attr.datetime]="entry.createdAt">{{
                  entry.createdAt | regionDate: 'dateTime'
                }}</time>
                @if (via(entry); as how) {
                  · {{ how }}
                  @if (
                    entry.credential?.kind === 'agent' &&
                    filter().credential !== entry.credential?.id
                  ) {
                    ·
                    <a
                      [routerLink]="['/w', team.slug, 'activity']"
                      [queryParams]="{ credential: entry.credential!.id }"
                      data-testid="activity-by-credential"
                      >everything it did</a
                    >
                  }
                }
              </p>
            </div>
          </li>
        }
      </ol>
      <app-load-more [list]="list" [within]="entries" />
      @if (!loading() && !error() && !items().length) {
        <div class="empty-state compact">
          <h2>
            {{
              filter().actors || filter().actor || filter().credential
                ? 'Nothing matches this filter.'
                : 'Nothing has happened in this team yet.'
            }}
          </h2>
        </div>
      }
    } @else {
      <div class="empty-state">
        <div class="empty-orbit"><app-icon name="lock" /></div>
        <h2>Only the team’s Owners and Admins see its activity.</h2>
        <a class="btn btn-secondary" [routerLink]="['/w', team.slug, 'members']"
          >People & agents <app-icon name="arrow"
        /></a>
      </div>
    }
  `,
})
export class TeamActivityPage {
  protected readonly fullName = fullName;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);

  readonly team = inject(WorkspaceService).team()!;
  readonly filter = signal<ActivityFilter>({ actors: null, actor: null, credential: null });
  readonly list = pagedList<ActivityEntry>({
    fetch: (cursor) => {
      const filter = this.filter();
      return this.api.get<ActivityPage>(`${workspacePath(this.team.slug)}/activity`, {
        actors: filter.actor || filter.credential ? undefined : (filter.actors ?? undefined),
        actor: filter.credential ? undefined : (filter.actor ?? undefined),
        credential: filter.credential ?? undefined,
        cursor,
        limit: PAGE_SIZE,
      });
    },
    noun: ['entry', 'entries'],
  });
  readonly items = this.list.items;
  readonly loading = this.list.loading;
  readonly error = this.list.error;
  readonly members = signal<Profile[]>([]);
  /** The select's value for the current filter. */
  readonly choice = computed(() => {
    const filter = this.filter();
    if (filter.credential) return `credential:${filter.credential}`;
    if (filter.actor) return `actor:${filter.actor}`;
    return filter.actors ?? '';
  });
  readonly credentialLabel = computed(() => {
    const id = this.filter().credential;
    const named = this.items().find((e) => e.credential?.id === id)?.credential?.name;
    return named ? `The API key “${named}”` : 'One API key';
  });
  readonly segments = activitySegments;
  readonly via = viaText;

  constructor() {
    if (!this.team.canManage) return;
    this.route.queryParamMap.pipe(takeUntilDestroyed()).subscribe((params) => {
      const actors = params.get('actors');
      this.filter.set({
        actors: actors === 'humans' || actors === 'agents' ? actors : null,
        actor: params.get('actor'),
        credential: params.get('credential'),
      });
      void this.list.load();
    });
    void this.loadMembers();
  }

  /** A choice from the select: everyone, people, agents, one member (`actor:<id>`) or a key. */
  choose(value: string): void {
    const [kind, id] = value.split(':');
    const queryParams =
      kind === 'actor'
        ? { actor: id }
        : kind === 'credential'
          ? { credential: id }
          : { actors: value === 'humans' || value === 'agents' ? value : null };
    void this.router.navigate([], { relativeTo: this.route, queryParams });
  }

  /** The members to filter by: people first, then agents, by name. */
  private async loadMembers(): Promise<void> {
    try {
      const detail = await this.api.get<WorkspaceDetail>(workspacePath(this.team.slug));
      const rank = (p: Profile) => (p.kind === 'agent' ? 1 : 0);
      this.members.set(
        detail.members
          .map((m) => m.profile)
          .sort((a, b) => rank(a) - rank(b) || profileName(a).localeCompare(profileName(b)))
      );
    } catch {
      // The filter still offers Everyone, People and Agents.
    }
  }
}
