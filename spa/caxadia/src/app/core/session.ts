import { Injectable, computed, inject, signal } from '@angular/core';
import { AuthService } from '@jagveerllc/platform/auth';
import { errorMessage, problemCode } from '@jagveerllc/platform/http';
import type { Me } from '@/api/types';
import { onAccountChange } from './account-change';
import { Api } from './api';

/**
 * The signed-in person's profile and how many they follow (`GET /api/me`). The workspaces (and the
 * current publishing identity) are {@link WorkspaceService}'s.
 * Anonymous readers of a public instance have no profile.
 */
@Injectable({ providedIn: 'root' })
export class Session {
  readonly auth = inject(AuthService);
  private readonly api = inject(Api);

  readonly me = signal<Me | null>(null);
  readonly loading = signal(true);
  readonly error = signal('');
  readonly profile = computed(() => this.me()?.profile ?? null);

  private initialized: Promise<void> | null = null;
  private revision = 0;

  constructor() {
    onAccountChange(() => {
      this.revision++;
      this.initialized = null;
      this.error.set('');
      this.me.set(null);
      this.loading.set(false);
    });
  }

  /** Loads the profile once; later calls share the first load. */
  init(): Promise<void> {
    return (this.initialized ??= this.refresh());
  }

  /** Counts a follow made or undone here, so that Home knows whether there is someone to show. */
  countFollow(following: boolean): void {
    this.me.update(
      (me) => me && { ...me, followingCount: Math.max(0, me.followingCount + (following ? 1 : -1)) }
    );
  }

  async refresh(): Promise<void> {
    const revision = ++this.revision;
    this.loading.set(true);
    this.error.set('');
    try {
      await this.auth.init();
      if (revision !== this.revision) return;
      if (!this.auth.isAuthenticated()) {
        this.initialized = null;
        this.me.set(null);
        return;
      }
      const me = await this.api.get<Me>('/me');
      if (revision !== this.revision) return;
      // Signed out while the request ran: never restore the old session.
      this.me.set(this.auth.isAuthenticated() ? me : null);
    } catch (e) {
      if (revision !== this.revision) return;
      this.me.set(null);
      this.initialized = null;
      // The workspace home page says that a new account is being set up, and the layout asks again after it.
      if (problemCode(e) === 'account-not-ready') return;
      this.error.set(errorMessage(e));
    } finally {
      if (revision === this.revision) this.loading.set(false);
    }
  }
}
