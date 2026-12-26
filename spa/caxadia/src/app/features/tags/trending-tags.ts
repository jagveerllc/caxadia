import { Component, OnInit, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import { errorMessage } from '@jagveerllc/platform/http';
import type { TrendingTag } from '@/api/types';

function count(value: number, one: string, many: string): string {
  return `${value} ${value === 1 ? one : many}`;
}

/**
 * Explore's "Trending tags" card: the tags most people used in the last day, counted
 * from posts anyone on the instance can read, so a team's own tags never show here. The server
 * leaves out the reader's muted tags.
 */
@Component({
  selector: 'app-trending-tags',
  imports: [RouterLink],
  template: `
    <section class="context-card trending-card" aria-labelledby="trending-title">
      <span class="eyebrow">In the last day</span>
      <h2 id="trending-title">Trending tags</h2>
      @if (loading()) {
        <p role="status">Loading tags…</p>
      } @else if (error()) {
        <p role="alert">{{ error() }}</p>
      } @else if (tags().length) {
        <ol class="card-list">
          @for (tag of tags(); track tag.tag) {
            <li>
              <a [routerLink]="['/tags', tag.tag]">#{{ tag.tag }}</a
              ><span class="sr-only">, </span><span>{{ describe(tag) }}</span>
            </li>
          }
        </ol>
      } @else {
        <p>Nothing is trending yet. A tag shows here once a few people use it on the same day.</p>
      }
    </section>
  `,
})
export class TrendingTags implements OnInit {
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  readonly tags = signal<TrendingTag[]>([]);
  readonly loading = signal(true);
  readonly error = signal('');

  ngOnInit(): void {
    void this.load();
  }

  describe(tag: TrendingTag): string {
    return `${count(tag.posts, 'post', 'posts')} by ${count(tag.authors, 'author', 'authors')}`;
  }

  private async load(): Promise<void> {
    try {
      await this.session.init();
      const result = await this.api.get<{ items: TrendingTag[] }>('/tags/trending');
      this.tags.set(result.items);
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.loading.set(false);
    }
  }
}
