import { Component, inject, input, linkedSignal, signal } from '@angular/core';
import { errorMessage } from '@jagveerllc/platform/http';
import { profileName } from '@jagveerllc/platform/profiles';
import { Announcer } from '@jagveerllc/platform/ui';
import type { Profile } from '@/api/types';
import { Api } from '@/core/api';

/**
 * Hear of each new article by somebody, or no longer: a notification, which Accounts emails while you aren't here. The author
 * doesn't learn of it. It is there for whoever is signed in, on somebody else's page or article.
 */
@Component({
  selector: 'app-article-notices',
  template: `
    <button
      type="button"
      [class]="buttonClass()"
      [attr.aria-disabled]="busy() || null"
      (click)="toggle()"
    >
      {{ on() ? 'Stop article notifications' : 'Notify me of new articles' }}
    </button>
    @if (error()) {
      <p class="banner error" role="alert">{{ error() }}</p>
    }
  `,
})
export class ArticleNotices {
  readonly author = input.required<Profile>();
  readonly buttonClass = input('quiet-button');

  private readonly api = inject(Api);
  private readonly announcer = inject(Announcer);
  protected readonly on = linkedSignal(() => this.author().subscribed ?? false);
  protected readonly busy = signal(false);
  protected readonly error = signal('');

  protected async toggle(): Promise<void> {
    if (this.busy()) return;
    const [author, on] = [this.author(), !this.on()];
    const path = `/profiles/${encodeURIComponent(author.handle!)}/subscription`;
    this.busy.set(true);
    this.error.set('');
    try {
      await (on ? this.api.put(path) : this.api.delete(path));
      this.on.set(on);
      const name = profileName(author);
      this.announcer.announce(
        on
          ? `You get a notification, or an email while you’re away, when ${name} publishes an article.`
          : `You no longer hear of new articles by ${name}.`
      );
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
}
