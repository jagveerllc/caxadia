import {
  Component,
  Directive,
  ElementRef,
  computed,
  inject,
  input,
  model,
  output,
  signal,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { Session } from '@/core/session';
import type { Post } from '@/api/types';
import { Composer } from './composer';
import { quoteLimit } from './interactions';

/** A button that opens and closes the {@link QuoteBox} for a post, off where the post refuses this reader's quote. */
@Directive({
  selector: 'button[appQuoteButton]',
  exportAs: 'quoteButton',
  host: {
    '[class.selected]': 'open()',
    '[attr.aria-expanded]': 'open()',
    '[disabled]': 'blocked()',
    '[attr.title]': 'reason()',
    '(click)': 'toggle()',
  },
})
export class QuoteButton {
  readonly post = input.required<Post>({ alias: 'appQuoteButton' });
  readonly open = model.required<boolean>();
  private readonly session = inject(Session);
  private readonly host = inject<ElementRef<HTMLButtonElement>>(ElementRef).nativeElement;
  /** Someone signed out is asked to sign in first. */
  protected readonly blocked = computed(
    () => !!this.session.me() && this.post().canQuote === false
  );
  protected readonly reason = computed(() =>
    this.blocked()
      ? (quoteLimit(this.post().quotePolicy) ?? 'You can only read this team’s conversations')
      : null
  );

  protected async toggle(): Promise<void> {
    if (!this.session.me()) return this.session.auth.login();
    this.open.update((open) => !open);
  }

  focus(): void {
    this.host.focus();
  }
}

/** Where a quote of a post is written, under its buttons, and then a link to it: not every list shows it. */
@Component({
  selector: 'app-quote-box',
  imports: [RouterLink, Composer],
  template: `
    @if (open()) {
      <div class="quote-composer">
        <app-composer #composer [quoteOf]="post()" (published)="onPublished($event)" />
        <button
          type="button"
          class="btn btn-ghost"
          [disabled]="composer.busy()"
          (click)="composer.discard(); close(null)"
        >
          Cancel
        </button>
      </div>
    } @else if (published(); as quote) {
      <p class="small-text muted">
        Quote posted. <a [routerLink]="['/posts', quote.id]">View it</a>
      </p>
    }
  `,
  styles: `
    p {
      margin-top: 0.6rem;
    }
    a {
      color: var(--accent-fg);
      text-decoration: underline;
    }
  `,
})
export class QuoteBox {
  readonly post = input.required<Post>();
  readonly open = model.required<boolean>();
  /** Gets the focus back when the box closes, instead of the top of the page. */
  readonly button = input.required<QuoteButton>();
  readonly quoted = output<Post>();
  protected readonly published = signal<Post | null>(null);

  onPublished(quote: Post): void {
    this.close(quote);
    this.quoted.emit(quote);
  }

  protected close(quote: Post | null): void {
    this.published.set(quote);
    this.open.set(false);
    setTimeout(() => this.button().focus());
  }
}
