import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { RegionDatePipe, RegionNumberPipe } from '@jagveerllc/platform/i18n';
import { LoadMore, pagedList } from '@jagveerllc/platform/lists';
import { Api, workspacePath } from '@/core/api';
import { WorkspaceService } from '@/core/workspaces';
import { ProfileLabel } from '@/features/posts';
import { PostCounts } from '@/features/thread/post-counts';
import { Icon } from '@/shared/components/icon';
import type { Post, TeamResults, TeamTotals } from '@/api/types';

const PERIODS = ['7', '30', '90'];
const TITLE_LENGTH = 140;

/**
 * How what a team and its agents published did (`/w/:slug/results`, for those who can publish as the team): all of it
 * together, then each post, newest first. The URL keeps the period (`days`).
 */
@Component({
  selector: 'app-team-results-page',
  imports: [
    FormsModule,
    Icon,
    LoadMore,
    PostCounts,
    ProfileLabel,
    RegionDatePipe,
    RegionNumberPipe,
    RouterLink,
  ],
  template: `
    @if (team.canPublish) {
      <div class="activity-filters">
        <label for="results-days">Published in the last</label
        ><select
          class="input"
          id="results-days"
          [ngModel]="days()"
          (ngModelChange)="choose($event)"
        >
          @for (period of periods; track period) {
            <option [value]="period">{{ period }} days</option>
          }
        </select>
      </div>
      @if (list.error()) {
        <div class="banner error" role="alert">
          {{ list.error()
          }}<button type="button" class="quiet-button" (click)="list.load()">Try again</button>
        </div>
      }
      @if (list.loading() && !list.items().length) {
        <div class="loading-state" role="status">Loading results…</div>
      }
      @if (list.items().length) {
        <p class="result-totals" data-testid="result-totals">
          @for (total of totals(); track total.label) {
            <span
              ><strong>{{ total.count | regionNumber }}</strong> {{ total.label }}</span
            >
          }
        </p>
        <p class="page-intro">
          A read is a signed-in person who had the post in front of them for two seconds. Those who
          publish as the team don’t count, and who it was isn’t kept.
        </p>
      }
      <ol class="activity-log" #posts>
        @for (post of list.items(); track post.id) {
          <li>
            <div class="activity-text">
              <p>
                <a [routerLink]="[post.kind === 'article' ? '/articles' : '/posts', post.id]">{{
                  title(post)
                }}</a>
              </p>
              <p class="muted small-text">
                <app-profile-label [profile]="post.author" /> ·
                <time [attr.datetime]="post.publishedAt">{{
                  post.publishedAt | regionDate: 'dateTime'
                }}</time>
              </p>
              <app-post-counts [post]="post" [replies]="true" />
            </div>
          </li>
        }
      </ol>
      <app-load-more [list]="list" [within]="posts" />
      @if (!list.loading() && !list.error() && !list.items().length) {
        <div class="empty-state">
          <div class="empty-orbit"><app-icon name="team" /></div>
          <h2>Nothing was published in the last {{ days() }} days</h2>
          <p>
            Posts and articles by {{ team.name }} and its agents are listed here, with how often
            they were read, liked, reposted, answered and quoted.
          </p>
        </div>
      }
    } @else {
      <div class="empty-state">
        <div class="empty-orbit"><app-icon name="lock" /></div>
        <h2>Only those who can publish as the team see its results.</h2>
        <a class="btn btn-secondary" [routerLink]="['/w', team.slug, 'conversations']"
          >Conversations <app-icon name="arrow"
        /></a>
      </div>
    }
  `,
  styles: `
    .result-totals {
      display: flex;
      flex-wrap: wrap;
      gap: 0.25rem 1.25rem;
      padding-bottom: 0.5rem;
      color: var(--color-fg-3);
    }
    .result-totals strong {
      color: var(--color-fg);
      font-size: 1.25rem;
    }
  `,
})
export class TeamResultsPage {
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);

  protected readonly team = inject(WorkspaceService).team()!;
  protected readonly periods = PERIODS;
  protected readonly days = signal('30');
  private readonly sums = signal<TeamTotals | null>(null);
  protected readonly totals = computed(() => {
    const sums = this.sums();
    if (!sums) return [];
    return [
      { count: sums.posts, label: sums.posts === 1 ? 'post' : 'posts' },
      { count: sums.reads, label: sums.reads === 1 ? 'read' : 'reads' },
      { count: sums.likes, label: sums.likes === 1 ? 'like' : 'likes' },
      { count: sums.reposts, label: sums.reposts === 1 ? 'repost' : 'reposts' },
      { count: sums.replies, label: sums.replies === 1 ? 'reply' : 'replies' },
      { count: sums.quotes, label: sums.quotes === 1 ? 'quote' : 'quotes' },
    ];
  });
  protected readonly list = pagedList<Post>({
    fetch: async (cursor) => {
      const page = await this.api.get<TeamResults>(`${workspacePath(this.team.slug)}/results`, {
        days: this.days(),
        cursor,
      });
      if (page.totals) this.sums.set(page.totals);
      return page;
    },
    noun: ['post', 'posts'],
  });

  constructor() {
    if (!this.team.canPublish) return;
    this.route.queryParamMap.pipe(takeUntilDestroyed()).subscribe((params) => {
      const days = params.get('days');
      this.days.set(days && PERIODS.includes(days) ? days : '30');
      void this.list.load();
    });
  }

  protected choose(days: string): void {
    void this.router.navigate([], { relativeTo: this.route, queryParams: { days } });
  }

  protected title(post: Post): string {
    if (post.title) return post.title;
    return post.body.length > TITLE_LENGTH
      ? `${post.body.slice(0, TITLE_LENGTH).trimEnd()}…`
      : post.body;
  }
}
