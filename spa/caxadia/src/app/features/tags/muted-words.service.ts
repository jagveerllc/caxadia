import { Injectable, computed, inject, signal } from '@angular/core';
import { Api } from '@/core/api';
import { onAccountChange } from '@/core/account-change';
import type { MutedWord } from '@/api/types';

/** How long a new mute lasts: until removed, or for a day, a week or a month. */
export type MuteDuration = 'forever' | 'day' | 'week' | 'month';

const DURATION_MS: Record<Exclude<MuteDuration, 'forever'>, number> = {
  day: 24 * 60 * 60 * 1000,
  week: 7 * 24 * 60 * 60 * 1000,
  month: 30 * 24 * 60 * 60 * 1000,
};

/**
 * The signed-in person's muted words, phrases and tags (`/api/me/muted-words`): the
 * settings panel lists and edits them, and a tag's page mutes or unmutes its tag. Feeds don't need
 * the list: the server marks each post that contains one (`Post.mutedWords`).
 */
@Injectable({ providedIn: 'root' })
export class MutedWordsService {
  private readonly api = inject(Api);
  readonly words = signal<MutedWord[]>([]);
  readonly loaded = signal(false);
  /** The muted tags, without their `#`. */
  readonly tags = computed(
    () =>
      new Set(
        this.words()
          .filter((w) => w.value.startsWith('#'))
          .map((w) => w.value.slice(1))
      )
  );

  private generation = 0;

  constructor() {
    onAccountChange(() => {
      this.generation++;
      this.words.set([]);
      this.loaded.set(false);
    });
  }

  async load(): Promise<void> {
    const generation = this.generation;
    const result = await this.api.get<{ items: MutedWord[] }>('/me/muted-words');
    if (generation !== this.generation) return;
    this.words.set(result.items);
    this.loaded.set(true);
  }

  /** Mutes a value (or changes when an existing mute ends) and returns it as stored. */
  async add(value: string, duration: MuteDuration = 'forever'): Promise<MutedWord> {
    const expiresAt =
      duration === 'forever' ? null : new Date(Date.now() + DURATION_MS[duration]).toISOString();
    const generation = this.generation;
    const word = await this.api.post<MutedWord>('/me/muted-words', { value, expiresAt });
    if (generation !== this.generation) return word;
    this.words.update((words) =>
      words.some((w) => w.id === word.id)
        ? words.map((w) => (w.id === word.id ? word : w))
        : [...words, word]
    );
    return word;
  }

  async remove(word: MutedWord): Promise<void> {
    const generation = this.generation;
    await this.api.delete(`/me/muted-words/${encodeURIComponent(word.id)}`);
    if (generation !== this.generation) return;
    this.words.update((words) => words.filter((w) => w.id !== word.id));
  }
}
