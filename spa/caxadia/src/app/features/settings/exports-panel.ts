import { RegionDatePipe } from '@jagveerllc/platform/i18n';
import {
  Component,
  DestroyRef,
  computed,
  effect,
  inject,
  input,
  signal,
  untracked,
} from '@angular/core';
import { errorMessage } from '@jagveerllc/platform/http';
import type { DataExport, Workspace } from '@/api/types';
import { LifecycleService } from './lifecycle.service';

/** How often the list refreshes while an export is being prepared. */
export const EXPORT_POLL_MS = 5_000;

/**
 * Asking for an export and downloading it: what a person wrote, or a team's work for its Owners. A person has one
 * export being prepared at a time, of any kind; ready ones can be downloaded until they expire.
 */
@Component({
  selector: 'app-exports-panel',
  host: { class: 'block' },
  imports: [RegionDatePipe],
  styles: `
    .export-list {
      margin-top: 1rem;
      font-size: 0.875rem;
    }
    .export-list li {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 1rem;
      padding: 0.6rem 0;
      border-top: 1px solid var(--color-line);
    }
  `,
  template: `
    <section class="card">
      <p class="mb-4 text-sm text-fg-2">
        @if (team()) {
          A ZIP of the team and its agents, every post and article in the team (team-only and drafts
          included) with their images and revisions, the members and the audit log. Never
          credentials.
        } @else {
          A ZIP of everything you wrote (drafts included) with its images and revisions, and your
          reactions, mutes, muted words, notifications, chats and teams. Posts you published as a
          team are in that team's export. Your profile, follows and blocks are in the one you make
          in your account.
        }
        It is prepared in the background; we'll notify you when it's ready.
      </p>
      @if (error() || loadError()) {
        <div class="banner error mb-4" role="alert">{{ error() || loadError() }}</div>
      }
      <button
        type="button"
        class="btn btn-secondary"
        [disabled]="busy() || pending() || disabled()"
        (click)="request()"
        data-testid="request-export"
      >
        {{ pending() ? 'Preparing an export…' : 'Ask for an export' }}
      </button>
      @if (items().length) {
        <ul class="export-list" aria-label="Exports">
          @for (item of items(); track item.id) {
            <li>
              <span>
                {{ item.createdAt | regionDate: 'dateTime' }}
                <span class="muted"> · {{ describe(item) }}</span>
                @if (item.state === 'ready' && item.expiresAt) {
                  <span class="muted"> · until {{ item.expiresAt | regionDate: 'monthDay' }}</span>
                }
              </span>
              @if (item.downloadUrl) {
                <button type="button" class="quiet-button" (click)="download(item)">
                  Download
                </button>
              }
            </li>
          }
        </ul>
      }
    </section>
  `,
})
export class ExportsPanel {
  /** A team's exports (its Owners), or the account's when null. */
  readonly team = input<Workspace | null>(null);
  readonly disabled = input(false);

  private readonly lifecycle = inject(LifecycleService);
  readonly all = signal<DataExport[]>([]);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly loadError = signal('');
  private readonly teamId = computed(() => this.team()?.id);
  private revision = 0;
  private loadId = 0;
  readonly items = computed(() => {
    const team = this.team();
    return this.all().filter((e) =>
      team ? e.kind === 'team' && e.workspaceId === team.id : e.kind === 'account'
    );
  });
  /** One export at a time, of any kind (the API refuses a second). */
  readonly pending = computed(() => this.all().some((e) => e.state === 'pending'));

  constructor() {
    // Settings reuses this panel when only the workspace slug changes.
    effect(() => {
      this.teamId();
      this.revision++;
      this.busy.set(false);
      this.error.set('');
      this.loadError.set('');
      untracked(() => void this.load());
    });
    // A slow poll must finish before the next one can supersede its result.
    let polling = false;
    const timer = setInterval(() => {
      if (!this.pending() || polling) return;
      polling = true;
      void this.load().finally(() => {
        polling = false;
      });
    }, EXPORT_POLL_MS);
    inject(DestroyRef).onDestroy(() => clearInterval(timer));
  }

  async load(): Promise<void> {
    const id = ++this.loadId;
    try {
      const list = await this.lifecycle.exports();
      if (id !== this.loadId) return;
      this.all.set(list);
      this.loadError.set('');
    } catch (e) {
      if (id === this.loadId) this.loadError.set(errorMessage(e));
    }
  }

  async request(): Promise<void> {
    if (this.busy() || this.pending() || this.disabled()) return;
    const revision = this.revision;
    const team = this.team();
    this.busy.set(true);
    this.error.set('');
    try {
      const created = team
        ? await this.lifecycle.exportTeam(team.slug)
        : await this.lifecycle.exportAccount();
      // Pending exports block a second request across the account. Keep successes
      // even after a switch, without letting an older list overwrite the new item.
      this.loadId++;
      this.all.update((list) =>
        list.some((e) => e.id === created.id) ? list : [created, ...list]
      );
    } catch (e) {
      if (revision === this.revision) this.error.set(errorMessage(e));
    } finally {
      if (revision === this.revision) this.busy.set(false);
    }
  }

  async download(item: DataExport): Promise<void> {
    const revision = this.revision;
    this.error.set('');
    try {
      await this.lifecycle.download(item);
    } catch (e) {
      if (revision !== this.revision) return;
      this.error.set(errorMessage(e));
      void this.load();
    }
  }

  describe(item: DataExport): string {
    switch (item.state) {
      case 'pending':
        return 'Preparing…';
      case 'ready':
        return item.byteLength === null ? 'Ready' : `Ready, ${size(item.byteLength)}`;
      case 'failed':
        return 'Couldn’t be prepared. Ask again.';
      default:
        return 'Expired';
    }
  }
}

function size(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${Math.round(bytes / 1024)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}
