import { Injectable, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, NavigationStart, Router, UrlTree } from '@angular/router';
import { onAccountChange } from '@/core/account-change';

export interface FeedPosition {
  pages: number;
  scroll: number;
  /** What Home showed them of the time since their last visit. */
  since: string | null;
  anchor?: { href: string; top: number };
}

/** Keep the originating list through nested replies. Never cache posts or trust a return query. */
@Injectable({ providedIn: 'root' })
export class FeedHistory {
  private readonly router = inject(Router);
  private readonly origin = signal<{ url: UrlTree; position: FeedPosition } | null>(null);
  readonly destination = computed(() => this.origin()?.url ?? null);

  constructor() {
    onAccountChange(() => this.origin.set(null));
    // A conditional router outlet in the workspace shell can mount the returning feed
    // after NavigationEnd. Hold that position for this visit only. Never leave an origin
    // attached to a different destination or to a blocked workspace's next navigation.
    this.router.events.pipe(takeUntilDestroyed()).subscribe((event) => {
      const origin = this.origin()?.url.toString();
      if (!origin) return;
      if (event instanceof NavigationStart && this.router.url === origin) this.origin.set(null);
      if (
        event instanceof NavigationEnd &&
        event.urlAfterRedirects !== origin &&
        !this.isThread(event.urlAfterRedirects)
      )
        this.origin.set(null);
    });
  }

  private isThread(url: string): boolean {
    return /^\/(posts|articles)\/(?!new(?:[?#]|$))[^/?#]+(?:[?#]|$)/.test(url);
  }

  remember(target: string, position: FeedPosition): void {
    if (this.isThread(target))
      this.origin.set({ url: this.router.parseUrl(this.router.url), position });
  }

  takePosition(): FeedPosition | undefined {
    const origin = this.origin();
    this.origin.set(null);
    const destination = this.router.currentNavigation()?.finalUrl?.toString() ?? this.router.url;
    if (origin && destination === origin.url.toString()) return origin.position;
    return undefined;
  }
}
