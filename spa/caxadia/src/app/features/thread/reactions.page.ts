import { Component, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api } from '@/core/api';
import { pagedList, LoadMore } from '@jagveerllc/platform/lists';
import { PostCard } from '@/features/posts';
import { PeopleList } from '@/features/profile/people-list';
import { MutedPost } from '@/features/tags/muted-post';
import { Icon } from '@/shared/components/icon';
import type { Feed, Post, Profile, ProfileList } from '@/api/types';

export type ReactionList = 'likes' | 'reposts' | 'quotes' | 'coming';

interface List {
  id: ReactionList;
  label: string;
  empty: string;
}

const LISTS: readonly List[] = [
  { id: 'likes', label: 'Likes', empty: 'No likes from anyone you can see.' },
  { id: 'reposts', label: 'Reposts', empty: 'No reposts by anyone you can see.' },
  { id: 'quotes', label: 'Quotes', empty: 'No quotes you can see.' },
];
/** Not a tab of the others: only a post with an event has it, and its event leads there. */
const COMING: List = {
  id: 'coming',
  label: 'Who is coming',
  empty: 'Nobody you can see is coming yet.',
};

/**
 * `/posts/:id/likes`, `/reposts`, `/quotes` and `/coming`: who liked or reposted a post, the posts that
 * quote it and who comes to its event, newest first, as far as you can see them (the counts on the post
 * can be higher).
 */
@Component({
  selector: 'app-reactions-page',
  imports: [RouterLink, Icon, LoadMore, PeopleList, PostCard, MutedPost],
  template: `<div class="reading-column">
    <div class="page-heading">
      <div>
        <a class="back-link" [routerLink]="['/posts', id]"
          ><app-icon name="back" />Back to the post</a
        >
        <h1>{{ current.label }}</h1>
      </div>
    </div>
    @if (current.id !== 'coming') {
      <nav class="feed-tabs" aria-label="Reactions to the post">
        @for (item of lists; track item.id) {
          <a
            [routerLink]="['/posts', id, item.id]"
            [replaceUrl]="true"
            [class.active]="item === current"
            [attr.aria-current]="item === current ? 'page' : null"
            >{{ item.label }}</a
          >
        }
      </nav>
    }
    @if (current.id !== 'quotes') {
      <app-people-list [list]="people">
        <div class="empty-state compact">
          <app-icon [name]="icon" />
          <p>{{ current.empty }}</p>
        </div>
      </app-people-list>
    } @else {
      @if (quotes.loading()) {
        <div class="loading-state" role="status">Loading…</div>
      }
      @if (quotes.error()) {
        <div class="banner error" role="alert">
          {{ quotes.error()
          }}<button type="button" class="quiet-button" (click)="quotes.load()">Try again</button>
        </div>
      }
      @for (post of quotes.items(); track post.id) {
        <app-muted-post [post]="post">
          <app-post-card [post]="post" (changed)="quotes.replace(post.id, $event)" />
        </app-muted-post>
      }
      <app-load-more [list]="quotes" />
      @if (!quotes.loading() && !quotes.error() && !quotes.items().length) {
        <div class="empty-state compact">
          <app-icon [name]="icon" />
          <p>{{ current.empty }}</p>
        </div>
      }
    }
  </div>`,
})
export class ReactionsPage {
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  readonly lists = LISTS;
  /** Each list has its own route, so it stays the same while this page is open. */
  readonly current = LISTS.find((item) => item.id === this.route.snapshot.data['list']) ?? COMING;
  protected readonly icon = {
    likes: 'heart',
    reposts: 'repost',
    quotes: 'quote',
    coming: 'calendar',
  }[this.current.id];
  id = '';
  readonly people = pagedList<Profile>({
    fetch: (cursor) =>
      this.api.get<ProfileList>(`/posts/${this.id}/${this.current.id}`, { cursor }),
    noun: ['profile', 'profiles'],
  });
  readonly quotes = pagedList<Post>({
    fetch: (cursor) => this.api.get<Feed>('/feed', { quoteOf: this.id, cursor }),
    noun: ['quote', 'quotes'],
  });

  constructor() {
    this.route.paramMap.pipe(takeUntilDestroyed()).subscribe((params) => {
      this.id = params.get('id')!;
      void (this.current.id === 'quotes' ? this.quotes : this.people).load();
    });
  }
}
