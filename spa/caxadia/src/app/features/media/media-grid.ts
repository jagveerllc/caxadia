import { Component, computed, inject, input, signal, untracked } from '@angular/core';
import { Dialog } from '@jagveerllc/platform/ui';
import { AuthService } from '@jagveerllc/platform/auth';
import { Api } from '@/core/api';
import type { Media, PostDetail } from '@/api/types';

/**
 * A post's images (1 to 4) as a grid, with their alt text; each opens full size in a dialog. The
 * URLs are signed for the viewer and expire, so nothing here caches them beyond the page.
 */
@Component({
  selector: 'app-media-grid',
  imports: [Dialog],
  template: `
    @if (currentViewer() && items().length) {
      <div class="media-grid" [attr.data-count]="items().length">
        @for (item of items(); track item.id; let i = $index) {
          <!-- Named by the image's alt text, then what the button does (not an aria-label, which
               would hide the description from screen readers). -->
          <button type="button" class="media-tile" (click)="open(item)">
            @if (failed(item)) {
              <span class="media-unavailable"
                >Image unavailable<span class="sr-only">, {{ describe(item) }}</span></span
              >
            } @else {
              <img
                (error)="onError(item)"
                [src]="item.url"
                [alt]="describe(item)"
                [attr.width]="item.width"
                [attr.height]="item.height"
                loading="lazy"
                decoding="async"
              />
            }
            <span class="sr-only">, image {{ i + 1 }} of {{ items().length }}, open full size</span>
            @if (item.altText) {
              <span class="alt-badge" aria-hidden="true" [title]="item.altText">ALT</span>
            }
          </button>
        }
      </div>
    }
    @if (opened(); as item) {
      <app-dialog [heading]="heading(item)" panelClass="h-[90dvh] max-w-[70rem]" (closed)="close()">
        <div
          class="media-stage"
          [class.magnified]="zoomed()"
          [attr.tabindex]="zoomed() ? 0 : null"
          role="region"
          aria-label="Image preview"
        >
          @if (failed(item)) {
            <p role="status">
              {{ grid().refreshing() ? 'Loading image…' : 'Image unavailable.' }}
            </p>
          } @else {
            <img
              [src]="item.url"
              [alt]="describe(item)"
              [style.--ratio]="item.width / item.height"
              (error)="onError(item)"
            />
          }
        </div>
        @if (item.altText) {
          <p class="media-description">{{ item.altText }}</p>
        }
        <div class="dialog-footer">
          @if (failed(item) && !postId()) {
            <span class="small-text">Reload this page to try again.</span>
          } @else {
            <button
              type="button"
              class="btn btn-secondary"
              [attr.aria-disabled]="grid().refreshing()"
              (click)="failed(item) ? refresh() : toggleZoom()"
            >
              {{ failed(item) ? 'Retry' : zoomed() ? 'Fit' : 'Zoom' }}
            </button>
          }
          @if (!failed(item)) {
            <a class="btn btn-ghost" [href]="item.url" target="_blank" rel="noopener"
              >Open<span class="sr-only"> in new tab</span></a
            >
          }
        </div>
      </app-dialog>
    }
  `,
  styles: `
    .media-grid {
      display: grid;
      gap: 0.35rem;
      margin-top: 0.75rem;
      border-radius: 0.75rem;
      overflow: hidden;
      grid-template-columns: 1fr 1fr;
    }
    .media-grid[data-count='1'] {
      grid-template-columns: 1fr;
    }
    .media-tile {
      position: relative;
      display: block;
      padding: 0;
      border: 0;
      background: var(--color-surface-2);
      cursor: zoom-in;
      aspect-ratio: 16 / 10;
      overflow: hidden;
    }
    .media-grid[data-count='1'] .media-tile {
      aspect-ratio: auto;
      max-height: 32rem;
    }
    .media-grid[data-count='3'] .media-tile:first-child {
      grid-row: span 2;
      aspect-ratio: auto;
    }
    .media-tile img {
      width: 100%;
      height: 100%;
      max-height: 32rem;
      object-fit: cover;
      display: block;
    }
    .media-tile:focus-visible {
      outline: 2px solid var(--accent);
      outline-offset: -2px;
    }
    .alt-badge {
      position: absolute;
      left: 0.4rem;
      bottom: 0.4rem;
      font-size: 0.75rem;
      font-weight: 700;
      letter-spacing: 0.04em;
      padding: 0.1rem 0.3rem;
      border-radius: 0.25rem;
      background: rgb(0 0 0 / 70%);
      color: #fff;
    }
    .media-unavailable {
      display: block;
      padding: 1.5rem 0.4rem;
      color: var(--color-fg-2);
    }
    .media-stage {
      display: flex;
      flex: 1;
      min-height: 0;
      margin: 0.75rem 0.75rem 0;
      overflow: auto;
      overscroll-behavior: contain;
      container-type: size;
    }
    .media-stage > * {
      margin: auto;
      flex: none;
    }
    .media-stage img {
      max-width: 100%;
      max-height: 100%;
      object-fit: contain;
    }
    .media-stage.magnified img {
      /* Double the fitted size for both portrait and landscape, without cropping edges. */
      max-width: none;
      max-height: none;
      width: min(200cqw, calc(200cqh * var(--ratio)));
      height: auto;
    }
    .media-description {
      max-height: 18dvh;
      overflow: auto;
      overflow-wrap: anywhere;
      margin: 0.75rem 1.25rem;
      font-size: 0.875rem;
      color: var(--color-fg-2);
      white-space: pre-wrap;
    }
  `,
})
export class MediaGrid {
  readonly media = input<readonly Media[]>([]);
  // Moderation uses separately signed URLs and can't refresh via a normal post read.
  readonly postId = input<string>();
  private readonly api = inject(Api);
  private readonly auth = inject(AuthService);
  // Keep each attempt tied to the original input. A previous post's late refresh
  // can only update its own signals, even if Angular reuses this grid.
  readonly grid = computed(() => ({
    id: this.postId(),
    viewer: untracked(this.auth.userId),
    images: signal(this.media()),
    errors: signal(new Set<string>()),
    refreshing: signal(false),
    attempted: false,
    openId: signal<string | null>(null),
  }));
  readonly currentViewer = computed(() => this.grid().viewer === this.auth.userId());
  readonly items = computed(() => this.grid().images());
  readonly opened = computed(
    () => this.currentViewer() && this.items().find((item) => item.id === this.grid().openId())
  );
  readonly zoomed = signal(false);

  describe(item: Media): string {
    return item.altText || 'Image without a description';
  }

  protected heading(item: Media): string {
    const items = this.items();
    return items.length > 1 ? `Image ${items.indexOf(item) + 1} of ${items.length}` : 'Image';
  }

  open(item: Media): void {
    this.zoomed.set(false);
    this.grid().openId.set(item.id);
    if (this.failed(item) && !this.grid().attempted) void this.refresh();
  }

  toggleZoom(): void {
    this.zoomed.update((zoomed) => !zoomed);
  }

  close(): void {
    this.grid().openId.set(null);
  }

  failed(item: Media): boolean {
    return this.grid().errors().has(item.id);
  }

  onError(item: Media): void {
    const grid = this.grid();
    if (!this.items().includes(item)) return;
    grid.errors.update((errors) => new Set(errors).add(item.id));
    // Do not refetch every expired thumbnail in a long feed. Only opening an image
    // triggers one automatic attempt for the whole set. Further retries are explicit.
    if (this.opened() === item && !grid.attempted) void this.refresh();
  }

  async refresh(): Promise<void> {
    const grid = this.grid();
    if (!grid.id || !this.currentViewer() || grid.refreshing()) return;
    grid.attempted = true;
    grid.refreshing.set(true);
    this.zoomed.set(false);
    try {
      const { post } = await this.api.get<PostDetail>(`/posts/${encodeURIComponent(grid.id)}`);
      if (post.id !== grid.id || !this.currentViewer() || this.grid() !== grid) return;
      const fresh = new Map(post.media?.map((item) => [item.id, item]));
      grid.images.update((images) => images.map((item) => fresh.get(item.id) ?? item));
      grid.errors.set(
        new Set(
          grid
            .images()
            .filter((item) => !fresh.has(item.id))
            .map((item) => item.id)
        )
      );
    } catch {
      // In particular, never expose the old Open link when the read is refused.
      grid.errors.set(new Set(grid.images().map((item) => item.id)));
    } finally {
      grid.refreshing.set(false);
    }
  }
}
