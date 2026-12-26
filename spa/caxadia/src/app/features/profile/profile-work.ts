import {
  Component,
  computed,
  effect,
  inject,
  input,
  linkedSignal,
  resource,
  signal,
  untracked,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { errorMessage } from '@jagveerllc/platform/http';
import { LoadMore, pagedList } from '@jagveerllc/platform/lists';
import { ProfileName, type Profile as SharedProfile } from '@jagveerllc/platform/profiles';
import { Announcer } from '@jagveerllc/platform/ui';
import type { Feed, Post, Profile, ProfileDetails } from '@/api/types';
import { Api } from '@/core/api';
import { APP_CONFIG } from '@/core/config';
import { Session } from '@/core/session';
import { PostCard } from '@/features/posts';
import { paidBadgeText } from '@/features/posts/profile-label';
import { Icon } from '@/shared/components/icon';
import { ArticleNotices } from './article-notices';
import { ProfileRow } from './profile-row';

/** A profile's tabs (`?tab=`, Posts by default): what each asks `GET /api/feed` for, besides the author. */
export type ProfileTab = 'posts' | 'replies' | 'articles' | 'media';
export const PROFILE_TABS: readonly {
  id: ProfileTab;
  label: string;
  query: Record<string, string>;
  empty: string;
}[] = [
  {
    id: 'posts',
    label: 'Posts',
    query: { replies: 'exclude' },
    empty: 'This profile hasn’t published anything you can see yet.',
  },
  {
    id: 'replies',
    label: 'Replies',
    query: { replies: 'only' },
    empty: 'No replies you can see yet.',
  },
  {
    id: 'articles',
    label: 'Articles',
    query: { kind: 'article' },
    empty: 'No articles you can see yet.',
  },
  {
    id: 'media',
    label: 'Media',
    query: { media: 'true' },
    empty: 'No posts with images you can see yet.',
  },
];

/**
 * Below the shared profile: how the viewer stands to it in this app, a team's agents, and what it published. It is there for
 * one profile, as long as that is shown.
 */
@Component({
  selector: 'app-profile-work',
  imports: [RouterLink, ArticleNotices, PostCard, Icon, LoadMore, ProfileName, ProfileRow],
  template: `
    @if (error() || details.error(); as problem) {
      <div class="banner error mt-4" role="alert">
        {{ error() || message(problem) }}
        @if (details.error()) {
          <button type="button" class="quiet-button" (click)="details.reload()">Try again</button>
        }
      </div>
    }
    <div class="profile-more">
      @if (more(); as person) {
        @if (person.paidBadge; as badge) {
          <span class="profile-chip" data-testid="paid-badge"
            ><app-icon name="badge" />{{ badgeText(badge) }}</span
          >
        }
        @if (person.followsYou && !isOwn()) {
          <span class="profile-chip">Follows you</span>
        }
        @if (person.muted) {
          <span class="profile-chip">Muted</span>
        }
      }
      @if (responsible(); as person) {
        <span class="agent-notice"
          ><app-profile-name [profile]="person" /> answers for this agent</span
        >
      }
      <a [routerLink]="['/explore']" [queryParams]="{ from: profile().handle }"
        ><app-icon name="search" />Search posts</a
      >
      @if (publicInstance) {
        <a [href]="feedUrl()"><app-icon name="feed" />Articles feed</a>
      }
      @if (more(); as person) {
        @if (session.me() && !isOwn()) {
          <button
            type="button"
            class="quiet-button"
            [attr.aria-disabled]="busy() || null"
            (click)="mute(person)"
          >
            {{ person.muted ? 'Unmute' : 'Mute' }}
          </button>
          <app-article-notices [author]="person" />
        }
      }
    </div>
    @if (agents().length) {
      <section class="people-results team-agents" aria-labelledby="team-agents-title">
        <h2 id="team-agents-title" class="section-title mb-4">Agents this team runs</h2>
        @for (agent of agents(); track agent.id) {
          <app-profile-row [profile]="agent" />
        }
      </section>
    }
    <nav class="feed-tabs profile-tabs" aria-label="Profile sections">
      @for (item of tabs; track item.id) {
        <a
          [routerLink]="[]"
          [queryParams]="{ tab: item.id === 'posts' ? null : item.id }"
          [class.active]="tab() === item.id"
          [attr.aria-current]="tab() === item.id ? 'page' : null"
          >{{ item.label }}</a
        >
      }
    </nav>
    <h2 class="sr-only">{{ current().label }}</h2>
    @let onTop = tab() === 'posts' ? pinned() : null;
    @if (onTop) {
      <app-post-card
        class="pinned-post"
        [post]="onTop"
        [showPinned]="true"
        (changed)="updatePost(onTop.id, $event)"
      />
    }
    @for (post of posts(); track post.id) {
      @if (post.id !== onTop?.id) {
        <app-post-card [post]="post" (changed)="updatePost(post.id, $event)" />
      }
    }
    <app-load-more [list]="list" />
    @if (list.error()) {
      <div class="banner error" role="alert">
        {{ list.error()
        }}<button type="button" class="quiet-button" (click)="list.load()">Try again</button>
      </div>
    } @else if (list.loading() && !posts().length) {
      <div class="loading-state" role="status">Loading {{ current().label.toLowerCase() }}…</div>
    } @else if (!posts().length && !onTop) {
      <div class="empty-state compact">
        <app-icon name="edit" />
        <h2>{{ tab() === 'posts' ? 'A fresh page.' : 'Nothing here yet.' }}</h2>
        <p>{{ current().empty }}</p>
      </div>
    }
  `,
})
export class ProfileWork {
  readonly profile = input.required<SharedProfile>();
  readonly tab = input.required<ProfileTab>();

  private readonly api = inject(Api);
  private readonly announcer = inject(Announcer);
  protected readonly session = inject(Session);
  /** On a public instance every profile's public articles have an Atom feed (the reader surface). */
  protected readonly publicInstance = inject(APP_CONFIG).settings.visibility === 'public';
  private readonly id = computed(() => this.profile().id);

  protected readonly details = resource({
    params: () => this.profile().handle!,
    loader: ({ params }) =>
      this.api.get<ProfileDetails>(`/profiles/${encodeURIComponent(params)}/details`),
  });
  private readonly known = computed(() => (this.details.hasValue() ? this.details.value() : null));
  /** The profile as this app knows it. */
  protected readonly more = linkedSignal(() => this.known()?.profile ?? null);
  protected readonly pinned = linkedSignal(() => this.known()?.pinnedPost ?? null);
  /** Who acts for a team, shown with the team. */
  protected readonly agents = computed(() => this.known()?.agents ?? []);
  protected readonly responsible = computed(() => this.known()?.responsible ?? null);
  protected readonly isOwn = computed(() => this.id() === this.session.me()?.profile.id);

  protected readonly tabs = PROFILE_TABS;
  protected readonly current = computed(() => PROFILE_TABS.find((t) => t.id === this.tab())!);
  /** What they published, of the current tab. */
  protected readonly list = pagedList<Post>({
    fetch: (cursor) =>
      this.api.get<Feed>('/feed', {
        author: this.id(),
        feed: 'discover',
        ...this.current().query,
        cursor,
      }),
    noun: ['post', 'posts'],
  });
  protected readonly posts = this.list.items;

  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly message = errorMessage;
  protected readonly badgeText = paidBadgeText;

  constructor() {
    void this.session.init();
    effect(() => {
      this.current();
      untracked(() => {
        this.list.clear();
        void this.list.load();
      });
    });
    // Home has to know whether there is someone to show.
    let followed: boolean | null = null;
    effect(() => {
      const { youFollow } = this.profile();
      if (followed !== null && youFollow !== followed) this.session.countFollow(youFollow);
      followed = youFollow;
    });
  }

  protected feedUrl(): string {
    return `/read/${encodeURIComponent(this.profile().handle!)}/feed.atom`;
  }

  protected async mute(person: Profile): Promise<void> {
    if (this.busy()) return;
    const path = `/profiles/${encodeURIComponent(person.handle!)}/mute`;
    this.busy.set(true);
    this.error.set('');
    try {
      await (person.muted ? this.api.delete(path) : this.api.put(path));
      this.more.set({ ...person, muted: !person.muted });
      this.announcer.announce(
        person.muted
          ? 'Profile unmuted.'
          : 'Profile muted. Its posts stay out of your feeds and notifications.'
      );
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }

  protected updatePost(id: string, post: Post | null): void {
    const kept = post && post.status === 'published' ? post : null;
    // One pin per profile: pinning a post here unpins the one before it.
    const unpin = (p: Post): Post => (kept?.pinned && p.pinned ? { ...p, pinned: false } : p);
    this.posts.update((items) =>
      kept ? items.map((p) => (p.id === id ? kept : unpin(p))) : items.filter((p) => p.id !== id)
    );
    if (kept?.pinned && kept.author.id === this.id()) this.pinned.set(kept);
    else if (this.pinned()?.id === id) this.pinned.set(null);
  }
}
