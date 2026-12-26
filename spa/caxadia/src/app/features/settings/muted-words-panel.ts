import { RegionDatePipe } from '@jagveerllc/platform/i18n';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Announcer } from '@jagveerllc/platform/ui';
import { errorMessage } from '@jagveerllc/platform/http';
import type { MutedWord } from '@/api/types';
import { MuteDuration, MutedWordsService } from '@/features/tags/muted-words.service';

/**
 * Muted words and tags on `/settings/feed`. Feeds, tag pages and search collapse the posts
 * that contain one, and show them on request; the person's own posts never are.
 */
@Component({
  selector: 'app-muted-words-panel',
  host: { class: 'block' },
  imports: [RegionDatePipe, FormsModule],
  styles: `
    .muted-word-form {
      display: grid;
      grid-template-columns: minmax(0, 1fr) auto auto;
      align-items: end;
      gap: 0.6rem;
    }
    .muted-word-list {
      margin-top: 1rem;
      font-size: 0.875rem;
    }
    .muted-word-list li {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 1rem;
      padding: 0.55rem 0;
      border-top: 1px solid var(--color-line);
    }
    .muted-word-list .value {
      font-weight: 600;
      overflow-wrap: anywhere;
    }
    @media (max-width: 640px) {
      .muted-word-form {
        grid-template-columns: minmax(0, 1fr);
      }
    }
  `,
  template: `
    <section class="card" aria-labelledby="muted-words-title">
      <h2 id="muted-words-title" class="card-title mb-1">Muted words and tags</h2>
      <p class="mb-4 text-sm text-fg-2">
        Posts that contain a muted word, phrase or #tag are folded away in your feeds, tag pages and
        search, and you can still open each one. Words match whole and ignore case; a #tag matches
        posts with that tag. Your own posts are never folded.
      </p>
      <form class="muted-word-form" (ngSubmit)="add()">
        <div>
          <label class="label" for="muted-word-value">Word, phrase or #tag</label>
          <input
            id="muted-word-value"
            name="value"
            class="input"
            maxlength="100"
            autocomplete="off"
            [(ngModel)]="value"
          />
        </div>
        <div>
          <label class="label" for="muted-word-duration">For</label>
          <select id="muted-word-duration" name="duration" class="select" [(ngModel)]="duration">
            <option value="forever">Until I unmute it</option>
            <option value="day">24 hours</option>
            <option value="week">7 days</option>
            <option value="month">30 days</option>
          </select>
        </div>
        <button type="submit" class="btn btn-secondary" [disabled]="busy() || !value.trim()">
          Mute
        </button>
      </form>
      @if (error()) {
        <div class="banner error mt-4" role="alert">{{ error() }}</div>
      }
      @if (loading()) {
        <p class="mt-4 text-sm text-fg-3" role="status">Loading your muted words…</p>
      } @else if (words().length) {
        <ul class="muted-word-list" data-testid="muted-words">
          @for (word of words(); track word.id) {
            <li>
              <span>
                <span class="value">{{ word.value }}</span>
                <span class="text-fg-3">
                  ·
                  {{
                    word.expiresAt
                      ? 'until ' + (word.expiresAt | regionDate: 'monthDayTime')
                      : 'until you unmute it'
                  }}</span
                >
              </span>
              <button type="button" class="quiet-button" [disabled]="busy()" (click)="remove(word)">
                Unmute<span class="sr-only"> {{ word.value }}</span>
              </button>
            </li>
          }
        </ul>
      } @else {
        <p class="mt-4 text-sm text-fg-3">You haven't muted any words or tags.</p>
      }
    </section>
  `,
})
export class MutedWordsPanel {
  private readonly muted = inject(MutedWordsService);
  private readonly announcer = inject(Announcer);
  readonly words = this.muted.words;
  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly error = signal('');
  value = '';
  duration: MuteDuration = 'forever';

  constructor() {
    void this.reload();
  }

  private async reload(): Promise<void> {
    try {
      await this.muted.load();
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.loading.set(false);
    }
  }

  async add(): Promise<void> {
    const value = this.value.trim();
    if (!value || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      const word = await this.muted.add(value, this.duration);
      this.value = '';
      this.announcer.announce(`Muted ${word.value}.`);
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }

  async remove(word: MutedWord): Promise<void> {
    this.busy.set(true);
    this.error.set('');
    try {
      await this.muted.remove(word);
      this.announcer.announce(`Unmuted ${word.value}.`);
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
}
