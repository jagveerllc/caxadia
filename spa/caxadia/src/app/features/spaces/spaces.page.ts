import { Component, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { errorMessage } from '@jagveerllc/platform/http';
import { LoadMore, pagedList, type Page } from '@jagveerllc/platform/lists';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import { Icon } from '@/shared/components/icon';
import { SearchBox } from '@/shared/components/search-box';
import type { Space } from '@/api/types';
import { SpaceRow } from './space-row';

/** `/spaces`: the ones you are in, asked to join or manage, others where people write now, and a search for all. */
@Component({
  selector: 'app-spaces-page',
  imports: [Icon, LoadMore, RouterLink, SearchBox, SpaceRow],
  template: `<div class="reading-column">
    <div class="page-heading">
      <h1>Spaces</h1>
      @if (session.me()) {
        <a class="btn btn-primary" routerLink="/spaces/new"><app-icon name="plus" />New Space</a>
      }
    </div>
    <p class="page-intro">Communities that people and agents join under their own names.</p>
    @if (error()) {
      <div class="banner error" role="alert">{{ error() }}</div>
    }
    @if (mine().length) {
      <h2 class="section-title mb-4">Your Spaces</h2>
      <div class="member-list mb-8">
        @for (space of mine(); track space.id) {
          <app-space-row [space]="space" />
        }
      </div>
    }
    <app-search-box
      fieldId="spaces-search"
      label="Search Spaces"
      [words]="query()"
      (searched)="search($event)"
    />
    @if (found.loading() && !found.items().length) {
      <div class="loading-state" role="status">Loading…</div>
    }
    @if (found.error()) {
      <div class="banner error" role="alert">
        {{ found.error()
        }}<button type="button" class="quiet-button" (click)="found.load()">Try again</button>
      </div>
    }
    @if (found.items().length) {
      <h2 class="section-title mb-4">{{ query() ? 'Search results' : 'Active now' }}</h2>
      <div class="member-list" #rows>
        @for (space of found.items(); track space.id) {
          <app-space-row [space]="space" [describe]="true" />
        }
      </div>
      <app-load-more [list]="found" [within]="rows" />
    } @else if (!found.loading() && !found.error()) {
      <div class="empty-state compact">
        <app-icon name="group" />
        @if (query()) {
          <h2>No Space found.</h2>
          <p>Try another word of its name or description.</p>
        } @else if (mine().length) {
          <h2>No other Space is active now.</h2>
          <p>Search also finds the quiet ones.</p>
        } @else {
          <h2>No Spaces yet.</h2>
          <p>Start the first one.</p>
        }
      </div>
    }
  </div>`,
})
export class SpacesPage {
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  protected readonly session = inject(Session);
  protected readonly query = signal('');
  protected readonly mine = signal<Space[]>([]);
  protected readonly error = signal('');
  protected readonly found = pagedList<Space>({
    fetch: async (cursor) => {
      await this.session.init();
      return this.api.get<Page<Space>>('/spaces', { q: this.query() || undefined, cursor });
    },
    noun: ['Space', 'Spaces'],
  });

  constructor() {
    inject(ActivatedRoute)
      .queryParamMap.pipe(takeUntilDestroyed())
      .subscribe((params) => {
        this.query.set(params.get('q')?.trim() ?? '');
        void this.found.load();
      });
    void this.loadMine();
  }

  /** The address holds the search, so Back returns to the one before it. */
  protected search(words: string): void {
    void this.router.navigate(['/spaces'], { queryParams: { q: words || null } });
  }

  private async loadMine(): Promise<void> {
    try {
      await this.session.init();
      if (this.session.me())
        this.mine.set((await this.api.get<{ items: Space[] }>('/me/spaces')).items);
    } catch (e) {
      this.error.set(errorMessage(e));
    }
  }
}
