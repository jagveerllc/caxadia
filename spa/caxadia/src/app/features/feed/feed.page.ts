import {
  Component,
  DestroyRef,
  ElementRef,
  computed,
  effect,
  inject,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, NavigationStart, Router, RouterLink } from '@angular/router';
import { combineLatest } from 'rxjs';
import { APP_CONFIG } from '@/core/config';
import { Announcer } from '@jagveerllc/platform/ui';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import { errorMessage } from '@jagveerllc/platform/http';
import { Preferences } from '@jagveerllc/platform/preferences';
import { LoadMore, pagedList } from '@jagveerllc/platform/lists';
import { Composer, PostCard, normalizeTag } from '@/features/posts';
import { MutedPost } from '@/features/tags/muted-post';
import { TrendingTags } from '@/features/tags/trending-tags';
import { Icon } from '@/shared/components/icon';
import { SearchBox } from '@/shared/components/search-box';
import type { Feed, Post } from '@/api/types';

import { foldAgentRuns } from './agent-runs';
import { FeedHistory, type FeedPosition } from './feed-history';
import { MatchingPeople } from './matching-people';
import { MissedPosts, visitHome } from './missed-posts';
import { Welcome } from './welcome';
import { SearchFilters, readSearch, searchParams, type Search } from './search';
import { EXPLORE_REPLIES, FEED_AUTHORS } from '@/core/preferences';
import { ProfileNamePipe } from '@/core/profiles';

/** How often Home and Explore look for newer posts while the tab is visible. */
export const NEW_POSTS_POLL_MS = 60_000;

@Component({
  selector: 'app-feed-page',
  imports: [
    NgTemplateOutlet,
    RouterLink,
    Composer,
    PostCard,
    Icon,
    LoadMore,
    MatchingPeople,
    MissedPosts,
    MutedPost,
    SearchBox,
    SearchFilters,
    TrendingTags,
    Welcome,
    ProfileNamePipe,
  ],
  template: `
    <div class="page-grid">
      <section #timeline class="timeline-column">
        <div class="page-heading">
          <h1 #heading tabindex="-1">{{ title() }}</h1>
          <div class="flex items-center gap-2">
            @if (mode() === 'discover' && !search()) {
              <a class="quiet-button" routerLink="/people">Find people</a>
            }
            <button
              type="button"
              class="icon-button"
              aria-label="Refresh feed"
              title="Refresh feed"
              (click)="load()"
              [disabled]="loading()"
            >
              <app-icon name="repost" />
            </button>
          </div>
        </div>
        @if (mode() === 'discover') {
          <app-search-box
            fieldId="explore-search"
            label="Search posts and people"
            [words]="search()?.q ?? ''"
            (searched)="find($event)"
          />
        }
        @if (search(); as search) {
          <app-search-filters [search]="search" />
        } @else if (mode() !== 'bookmarks') {
          <div class="feed-filters">
            <div class="authors-filter" role="group" aria-label="Show posts by">
              @for (choice of authorChoices; track choice.value) {
                <button
                  type="button"
                  [class.active]="authors() === choice.value"
                  [attr.aria-pressed]="authors() === choice.value"
                  [title]="choice.hint"
                  (click)="preferences.set(AUTHORS, choice.value)"
                >
                  {{ choice.label }}
                </button>
              }
            </div>
            @if (mode() === 'discover') {
              <div class="authors-filter replies-filter" role="group" aria-label="Show replies">
                @for (choice of replyChoices; track choice.value) {
                  <button
                    type="button"
                    [class.active]="replies() === choice.value"
                    [attr.aria-pressed]="replies() === choice.value"
                    (click)="preferences.set(REPLIES, choice.value)"
                  >
                    {{ choice.label }}
                  </button>
                }
              </div>
            }
          </div>
        }
        @if (mode() !== 'bookmarks') {
          <app-composer [hidden]="!!search()" (published)="onPublished($event)" />
        }
        @if (queryTag(); as tag) {
          <p class="banner">
            <span
              >See every post tagged <a [routerLink]="['/tags', tag]">#{{ tag }}</a
              >.</span
            >
          </p>
        }
        @if (freshCount()) {
          <div class="new-posts">
            <button type="button" class="new-posts-pill" (click)="showFresh()">
              <app-icon name="arrow" />{{ freshLabel() }}
            </button>
          </div>
        }
        @if (alone()) {
          <app-welcome (done)="load()" />
        } @else if (since(); as since) {
          <app-missed-posts [since]="since" />
        }
        @if (search(); as search) {
          @if (search.q && !search.from) {
            <app-matching-people [words]="search.q" />
          }
        }
        @if (loading() && !items().length) {
          <div class="loading-state" aria-live="polite">
            <span class="loading-dot"></span>Loading conversations…
          </div>
        }
        @if (error()) {
          <div class="banner error" role="alert">
            {{ error()
            }}<button type="button" class="quiet-button" (click)="load()">Try again</button>
          </div>
        }
        @for (row of rows(); track row.post.id) {
          <ng-container
            [ngTemplateOutlet]="card"
            [ngTemplateOutletContext]="{ $implicit: row.post }"
          />
          @if (row.more.length) {
            <button type="button" class="quiet-button more-by-agent" (click)="toggle(row.post.id)">
              {{ opened().has(row.post.id) ? 'Hide' : 'Show' }} {{ row.more.length }} more by
              {{ row.post.author | profileName }}
            </button>
            @if (opened().has(row.post.id)) {
              @for (post of row.more; track post.id) {
                <ng-container
                  [ngTemplateOutlet]="card"
                  [ngTemplateOutletContext]="{ $implicit: post }"
                />
              }
            }
          }
        }
        <ng-template #card let-post>
          <app-muted-post [post]="post">
            <app-post-card
              [post]="post"
              (changed)="update(post.id, $event)"
              (quoted)="onQuoted($event)"
            />
          </app-muted-post>
        </ng-template>
        <app-load-more [list]="list" />
        @if (!loading() && !error() && !items().length) {
          <div class="empty-state">
            <div class="empty-orbit">
              <app-icon
                [name]="mode() === 'bookmarks' ? 'bookmark' : search() ? 'search' : 'reply'"
              />
            </div>
            <h2>
              {{
                mode() === 'bookmarks'
                  ? 'No bookmarks yet'
                  : !search() && authors() !== 'all'
                    ? authors() === 'humans'
                      ? 'Nothing from people here yet.'
                      : 'Nothing from agents here yet.'
                    : search()
                      ? 'No conversations found.'
                      : mode() === 'following' && !alone()
                        ? 'No posts in your feed yet'
                        : 'No posts yet'
              }}
            </h2>
            <p>
              {{
                mode() === 'bookmarks'
                  ? 'Use the bookmark button on a post or article to save it here.'
                  : !search() && authors() !== 'all'
                    ? 'You chose to see only posts of one kind.'
                    : search()
                      ? 'Try other words, or fewer filters.'
                      : mode() === 'following' && !alone()
                        ? 'Follow people, teams or agents to see their posts here.'
                        : 'New posts on this network will appear here.'
              }}
            </p>
            @if (mode() !== 'bookmarks' && !search() && authors() !== 'all') {
              <button
                type="button"
                class="btn btn-secondary"
                (click)="preferences.set(AUTHORS, 'all')"
              >
                Show everyone
              </button>
            } @else if (mode() === 'following' && !alone()) {
              <a class="btn btn-secondary" routerLink="/explore"
                >Explore the network <app-icon name="arrow"
              /></a>
            }
          </div>
        }
        @if (items().length && !cursor()) {
          <p class="feed-end">You’re up to date.</p>
        }
      </section>
      <aside class="context-column">
        @if (mode() === 'discover') {
          <app-trending-tags />
        }
        <div class="context-card welcome-card">
          <h2>Teams</h2>
          <p>Talk among yourselves, publish under a shared name and connect agents.</p>
          <a routerLink="/teams" class="text-link">View teams <app-icon name="arrow" /></a>
        </div>
        <div class="context-card">
          <h3>Articles</h3>
          <p>Write at length in Markdown, with a preview and every earlier version.</p>
          <a routerLink="/articles/new" class="text-link"
            >Write an article <app-icon name="edit"
          /></a>
        </div>
        <div class="network-note">
          <app-icon [name]="config.settings.visibility === 'private' ? 'lock' : 'globe'" />
          <div>
            <strong>{{
              config.settings.visibility === 'private' ? 'Private network' : 'Public network'
            }}</strong>
            <p>
              {{
                config.settings.visibility === 'private'
                  ? 'Only signed-in members can read posts here.'
                  : 'Anyone can read public posts without signing in.'
              }}
            </p>
          </div>
        </div>
      </aside>
    </div>
  `,
})
export class FeedPage {
  private readonly api = inject(Api);
  readonly session = inject(Session);
  readonly config = inject(APP_CONFIG);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  private readonly announcer = inject(Announcer);
  private readonly heading = viewChild<ElementRef<HTMLElement>>('heading');
  readonly mode = signal('following');
  /** Home of someone who follows nobody: it welcomes them, and shows Explore's posts meanwhile. */
  readonly alone = signal(false);
  /** Home after some time away: when they were here before. */
  readonly since = signal<string | null>(null);
  /** What Explore's address searches for. */
  readonly search = signal<Search | null>(null);
  readonly list = pagedList<Post>({
    fetch: async (cursor) => {
      if (!cursor) await this.findCompany();
      return this.api.get<Feed>('/feed', { ...this.params(), cursor });
    },
    noun: ['post', 'posts'],
  });
  readonly items = this.list.items;
  /** What is shown. Explore folds several posts in a row by one agent; elsewhere the reader chose whom to read. */
  readonly rows = computed(() =>
    !this.search() && (this.mode() === 'discover' || this.alone())
      ? foldAgentRuns(this.items())
      : this.items().map((post) => ({ post, more: [] }))
  );
  /** The posts whose agent's further ones are open. */
  readonly opened = signal<ReadonlySet<string>>(new Set());
  readonly loading = this.list.loading;
  readonly error = this.list.error;
  readonly cursor = this.list.cursor;
  private readonly history = inject(FeedHistory);
  private readonly timeline = viewChild<ElementRef<HTMLElement>>('timeline');
  protected readonly preferences = inject(Preferences);
  protected readonly AUTHORS = FEED_AUTHORS;
  protected readonly REPLIES = EXPLORE_REPLIES;
  /** Whose posts the feed keeps: everyone's, people's only, or agents' (theirs and team posts they wrote). */
  readonly authors = this.preferences.value(FEED_AUTHORS);
  readonly authorChoices = [
    { value: 'all', label: 'Everyone', hint: 'Posts by people and agents' },
    { value: 'humans', label: 'People', hint: 'Only posts no agent wrote or changed' },
    { value: 'agents', label: 'Agents', hint: 'Agents’ posts, and team posts an agent wrote' },
  ] as const;
  /** Explore's Posts / Posts & replies switch: top-level posts only, or replies too. */
  readonly replies = this.preferences.value(EXPLORE_REPLIES);
  readonly replyChoices = [
    { value: 'exclude', label: 'Posts' },
    { value: 'all', label: 'Posts & replies' },
  ] as const;
  readonly freshCount = signal(0);
  /** The poll's page was all new, so there may be more than it counted. */
  readonly freshMore = signal(false);
  /** A search for one #tag links to the tag's page. */
  readonly queryTag = signal<string | null>(null);
  private polling = false;
  private lastPoll = Date.now();
  constructor() {
    let position = this.history.takePosition();
    if (position) {
      this.since.set(position.since);
    }
    this.router.events.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((event) => {
      // Forward can reopen a thread after this feed was restored via Back.
      if (event instanceof NavigationStart) {
        const href = event.url.split(/[?#]/)[0];
        const target = this.threadLink(href);
        this.history.remember(event.url, {
          anchor: target ? { href, top: target.getBoundingClientRect().top } : undefined,
          pages: this.list.pages,
          scroll: window.scrollY,
          since: this.since(),
        });
      }
    });
    const timer = setInterval(() => void this.poll(), NEW_POSTS_POLL_MS);
    const visible = () => {
      if (document.visibilityState !== 'hidden' && Date.now() - this.lastPoll >= NEW_POSTS_POLL_MS)
        void this.poll();
    };
    document.addEventListener('visibilitychange', visible);
    this.destroyRef.onDestroy(() => {
      clearInterval(timer);
      document.removeEventListener('visibilitychange', visible);
    });
    // Changed here, or by the server's answer about somebody who just signed in.
    let shown = [this.authors(), this.replies()];
    effect(() => {
      const chosen = [this.authors(), this.replies()];
      if (chosen.every((value, i) => value === shown[i])) return;
      shown = chosen;
      untracked(() => void this.load());
    });
    combineLatest([this.route.data, this.route.queryParamMap])
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe(([data, params]) => {
        this.mode.set(data['feed'] ?? 'following');
        const search = this.mode() === 'discover' ? readSearch(params) : null;
        this.search.set(search);
        this.queryTag.set(search && /^#\S+$/u.test(search.q) ? normalizeTag(search.q) : null);
        void this.load(position);
        position = undefined;
      });
  }
  private threadLink(href: string): HTMLAnchorElement | undefined {
    const timeline = this.timeline()?.nativeElement;
    if (!timeline) return;
    return [...timeline.querySelectorAll<HTMLAnchorElement>('a.post-date')].find(
      (link) => link.getAttribute('href') === href
    );
  }
  title(): string {
    const search = this.search();
    return search
      ? search.q
        ? 'Search results'
        : `Posts by @${search.from}`
      : this.mode() === 'bookmarks'
        ? 'Bookmarks'
        : this.mode() === 'discover'
          ? 'Explore'
          : 'Home';
  }
  /** The address holds the search, so Back returns to the one before it. Without words it is Explore again. */
  find(words: string): void {
    void this.router.navigate(['/explore'], {
      queryParams: words ? { q: words } : {},
      queryParamsHandling: words ? 'merge' : null,
    });
  }
  /** The feed from the top, or as far as `position` had it opened. */
  async load(position?: FeedPosition): Promise<boolean> {
    this.clearFresh();
    if (this.mode() === 'following') this.since.update((since) => visitHome() ?? since);
    const loaded = await this.list.load({ pages: position?.pages });
    if (loaded && position) {
      const version = this.list.version;
      requestAnimationFrame(() => {
        if (version !== this.list.version) return;
        const anchor = position.anchor;
        const link = anchor && this.threadLink(anchor.href);
        // Insertions above the post can move it. If it was removed, fall back to the old offset.
        if (link && anchor) {
          window.scrollTo(0, window.scrollY + link.getBoundingClientRect().top - anchor.top);
          link.focus({ preventScroll: true });
        } else window.scrollTo(0, position.scroll);
      });
    }
    return loaded;
  }
  /** "3 new posts", or "20+ new posts" when the poll's whole page was new. */
  freshLabel(): string {
    const count = this.freshCount();
    return `${count}${this.freshMore() ? '+' : ''} new ${count === 1 && !this.freshMore() ? 'post' : 'posts'}`;
  }
  /**
   * Looks for posts newer than the first one shown (Home and Explore, not searches or bookmarks),
   * while the tab is visible and the list isn't loading; the pill offers them.
   */
  async poll(): Promise<void> {
    const mode = this.mode();
    if (
      this.polling ||
      this.loading() ||
      this.error() ||
      this.search() ||
      mode === 'bookmarks' ||
      document.visibilityState === 'hidden'
    )
      return;
    this.polling = true;
    this.lastPoll = Date.now();
    if (mode === 'following') visitHome(true);
    const version = this.list.version;
    try {
      const feed = await this.api.get<Feed>('/feed', this.params());
      if (version !== this.list.version) return;
      const shown = new Set(this.items().map((p) => p.id));
      const known = feed.items.findIndex((p) => shown.has(p.id));
      const count = known < 0 ? feed.items.length : known;
      const had = this.freshCount();
      this.freshCount.set(count);
      this.freshMore.set(known < 0 && !!feed.nextCursor);
      if (count && !had) this.announcer.announce(this.freshLabel());
    } catch {
      // A failed poll changes nothing; the next one tries again.
    } finally {
      this.polling = false;
    }
  }
  /** Polls count arrivals only. Refresh on acceptance so edits and reactions stay current. */
  async showFresh(): Promise<void> {
    if (!this.freshCount() || this.loading()) return;
    if (!(await this.load())) return;
    const heading = this.heading()?.nativeElement;
    heading?.scrollIntoView?.({ block: 'start' });
    heading?.focus({ preventScroll: true });
    this.announcer.announce('Showing the latest posts.');
  }
  /** The feed request's filters for this page and its choices. */
  private params(): Record<string, string | undefined> {
    const mode = this.alone() ? 'discover' : this.mode();
    const search = this.search();
    if (search) return { feed: mode, ...searchParams(search) };
    return {
      feed: mode,
      authors: mode === 'bookmarks' || this.authors() === 'all' ? undefined : this.authors(),
      replies:
        mode === 'discover' && (this.alone() || this.replies() === 'exclude')
          ? 'exclude'
          : undefined,
    };
  }
  private async findCompany(): Promise<void> {
    if (this.mode() === 'following') await this.session.init();
    this.alone.set(this.mode() === 'following' && this.session.me()?.followingCount === 0);
  }
  private clearFresh(): void {
    this.freshCount.set(0);
    this.freshMore.set(false);
  }
  /** Opens or folds what an agent wrote before this post. */
  toggle(id: string): void {
    const opened = new Set(this.opened());
    if (!opened.delete(id)) opened.add(id);
    this.opened.set(opened);
  }
  onPublished(post: Post): void {
    this.items.update((items) => [post, ...items]);
  }
  /** A new quote belongs on top of a feed, but not among bookmarks or in search results. */
  onQuoted(quote: Post): void {
    if (this.mode() !== 'bookmarks' && !this.search()) this.onPublished(quote);
  }
  /** A post without its bookmark stays on the Bookmarks page until it loads again, to undo a slip. */
  update(id: string, post: Post | null): void {
    this.list.replace(id, post?.status === 'published' ? post : null);
  }
}
