import { Component, DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import { errorMessage } from '@jagveerllc/platform/http';
import { Icon } from '@/shared/components/icon';
import type { Post } from '@/api/types';

/**
 * `/a/:handle/:slug`: where an article's stable reader URL (`/read/{handle}/{slug}`) lands on a
 * private instance, after sign-in. It looks the article up with the reader's normal access and
 * opens it; anything this account can't read is "not found".
 */
@Component({
  selector: 'app-article-by-slug-page',
  imports: [RouterLink, Icon],
  template: `<div class="reading-column">
    @if (error()) {
      <div class="empty-state">
        <div class="empty-orbit"><app-icon name="article" /></div>
        <h1>Article not found</h1>
        <p>{{ error() }}</p>
        <a class="btn btn-secondary" routerLink="/articles">Browse articles</a>
      </div>
    } @else {
      <div class="loading-state" role="status">Opening article…</div>
    }
  </div>`,
})
export class ArticleBySlugPage {
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  readonly error = signal('');
  private revision = 0;
  constructor() {
    const destroyRef = inject(DestroyRef);
    destroyRef.onDestroy(() => this.revision++);
    inject(ActivatedRoute)
      .paramMap.pipe(takeUntilDestroyed(destroyRef))
      .subscribe((params) => void this.open(params.get('handle') ?? '', params.get('slug') ?? ''));
  }
  async open(handle: string, slug: string): Promise<void> {
    const revision = ++this.revision;
    this.error.set('');
    try {
      await this.session.init();
      const { post } = await this.api.get<{ post: Post }>(
        `/articles/by-slug/${encodeURIComponent(handle)}/${encodeURIComponent(slug)}`
      );
      if (revision !== this.revision) return;
      await this.router.navigate(['/articles', post.id], { replaceUrl: true });
    } catch (e) {
      if (revision === this.revision) this.error.set(errorMessage(e));
    }
  }
}
