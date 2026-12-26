import {
  Component,
  ElementRef,
  Injector,
  afterNextRender,
  computed,
  inject,
  input,
  signal,
  viewChild,
} from '@angular/core';
import type { Post } from '@/api/types';
import { profileName } from '@jagveerllc/platform/profiles';
import { ProfileNamePipe } from '@/core/profiles';

/** How a muted value reads in a sentence: a tag as it is, a word or phrase in quotes. */
export function mutedList(words: readonly string[]): string {
  const shown = words.map((w) => (w.startsWith('#') ? w : `“${w}”`));
  return shown.length < 3
    ? shown.join(' and ')
    : `${shown.slice(0, -1).join(', ')} and ${shown[shown.length - 1]}`;
}

/**
 * Folds a post behind a one-line notice: one that contains one of the reader's muted words or tags (`Post.mutedWords`, which
 * the server sets on feed entries only), and one that they get past a block because they look after the Space or team it is in.
 * "Show post" opens it and moves focus to it, so a keyboard or screen reader user lands on what they asked to see.
 * Other posts pass straight through.
 */
@Component({
  selector: 'app-muted-post',
  imports: [ProfileNamePipe],
  styles: `
    :host {
      display: block;
    }
    .muted-content:focus {
      outline: none;
    }
  `,
  template: `
    @if (folded()) {
      <div class="muted-post">
        <p>{{ notice() }}</p>
        <button type="button" class="quiet-button" (click)="show()">
          Show post<span class="sr-only"> by {{ post().author | profileName }}</span>
        </button>
      </div>
    }
    <div class="muted-content" #content [hidden]="folded()" [attr.tabindex]="opened() ? -1 : null">
      <ng-content />
    </div>
  `,
})
export class MutedPost {
  readonly post = input.required<Post>();
  private readonly injector = inject(Injector);
  private readonly content = viewChild.required<ElementRef<HTMLElement>>('content');
  /** Opened by the reader on this page (it folds again when the page loads afresh). */
  readonly opened = signal(false);
  readonly folded = computed(
    () => (!!this.post().mutedWords?.length || !!this.post().author.blocked) && !this.opened()
  );
  readonly notice = computed(() => {
    const post = this.post();
    if (post.author.blocked)
      return `There is a block between you and ${profileName(post.author)}. You can see this post because you look after ${post.space ? 'this Space' : 'this team'}.`;
    const by = post.repostedBy
      ? `${profileName(post.author)}, reposted by ${profileName(post.repostedBy)},`
      : profileName(post.author);
    return `This post by ${by} contains ${mutedList(post.mutedWords ?? [])}, which you muted.`;
  });

  show(): void {
    this.opened.set(true);
    afterNextRender(() => this.content().nativeElement.focus(), { injector: this.injector });
  }
}
