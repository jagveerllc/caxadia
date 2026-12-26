import {
  Component,
  ElementRef,
  Injector,
  afterNextRender,
  computed,
  inject,
  input,
  output,
  signal,
  viewChild,
  viewChildren,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Announcer } from '@jagveerllc/platform/ui';
import { APP_CONFIG } from '@/core/config';
import { MediaAttach } from '@/features/media';
import { Icon } from '@/shared/components/icon';
import { Mentions } from './mentions';
import { QuestionFields } from './question-fields';
import { MAX_THREAD, Writing, WrittenPost, countCharacters, splitText } from './writing';

/**
 * The boxes of what is being written: text, images and what is left of the limit, for one post or, with `threads`, for each
 * of a thread. A text that is too long can be split into one. With `asks` the first can have a poll or an event. The form
 * around it sends it, after `saveAltText()`.
 */
@Component({
  selector: 'app-post-fields',
  imports: [FormsModule, Icon, MediaAttach, Mentions, QuestionFields],
  template: `
    @for (post of writing().posts(); track post; let i = $index) {
      @let id = i ? fieldId() + '-' + (i + 1) : fieldId();
      <div [class.thread-next]="i">
        <div class="mention-field">
          <label class="sr-only" [for]="id">{{
            i ? 'Post ' + (i + 1) + ' of the thread' : label()
          }}</label><textarea
            #field
            [class]="fieldClass()"
            [id]="id"
            [attr.aria-describedby]="id + '-count'"
            [(ngModel)]="post.body"
            [placeholder]="i ? 'And then…' : placeholder()"
            [rows]="rows()"
            [disabled]="disabled()"
          ></textarea>
          <app-mentions
            [field]="field"
            [text]="post.body"
            [authorId]="authorId()"
            [teamId]="teamId()"
            [spaceId]="spaceId()"
          />
        </div>
        <app-media-attach #attach [buffer]="post.images" [disabled]="disabled()" />
        @if (!i) {
          <app-question-fields
            [writing]="writing()"
            [disabled]="disabled()"
            [published]="!asks()"
            (changed)="changed.emit()"
            (removed)="focus()"
          />
        }
        <div class="post-field-foot composer-options">
          <button
            type="button"
            class="icon-button"
            [attr.aria-label]="i ? 'Add images to post ' + (i + 1) : 'Add images'"
            title="Add images"
            [disabled]="disabled() || attach.full()"
            (click)="attach.choose()"
          >
            <app-icon name="image" />
          </button>
          @if (!i && asks() && !writing().poll() && !writing().event()) {
            <button
              type="button"
              class="icon-button"
              aria-label="Add a poll"
              title="Add a poll"
              [disabled]="disabled()"
              (click)="ask('poll')"
            >
              <app-icon name="poll" />
            </button>
            <button
              type="button"
              class="icon-button"
              aria-label="Add an event"
              title="Add an event"
              [disabled]="disabled()"
              (click)="ask('event')"
            >
              <app-icon name="calendar" />
            </button>
          }
          @if (threads() && $last && $count < most) {
            <button
              type="button"
              class="icon-button"
              aria-label="Add another post"
              title="Add another post"
              [disabled]="disabled() || post.blank()"
              (click)="insert(i + 1, [''])"
            >
              <app-icon name="plus" />
            </button>
          }
          @if (i) {
            <button
              type="button"
              class="icon-button"
              [attr.aria-label]="'Remove post ' + (i + 1)"
              title="Remove this post"
              [disabled]="disabled()"
              (click)="remove(post)"
            >
              <app-icon name="close" />
            </button>
          }
          @let count = characters(post.body);
          <span [id]="id + '-count'" [class.limit-error]="count > limit"
            >{{ count }} / {{ limit }} <span class="sr-only">characters</span></span
          >
        </div>
        @if (threads() && count > limit) {
          <p class="too-long small-text">
            Too long for one post.
            <button
              type="button"
              class="quiet-button"
              [disabled]="disabled()"
              (click)="split(post)"
            >
              Split into a thread
            </button>
            @if (articles() && $count === 1 && onlyText()) {
              <button
                type="button"
                class="quiet-button"
                [disabled]="disabled()"
                (click)="toArticle.emit()"
              >
                Turn into an article
              </button>
            }
          </p>
        }
      </div>
    }
    @if (problem()) {
      <p class="form-error" role="alert">{{ problem() }}</p>
    }
  `,
  styles: `
    .thread-next {
      margin-top: 0.75rem;
      border-top: 1px solid var(--color-line);
      padding-top: 0.5rem;
    }
    .too-long {
      margin: 0.35rem 0;
      color: var(--color-fg-2);
    }
  `,
})
export class PostFields {
  readonly writing = input.required<Writing>();
  /** The first box's id; the others have their number after it. */
  readonly fieldId = input.required<string>();
  readonly label = input.required<string>();
  readonly placeholder = input('');
  readonly fieldClass = input('');
  readonly rows = input(2);
  readonly disabled = input(false);
  /** Whether more posts can follow, and whether it can go on as an article (`toArticle`). */
  readonly threads = input(false);
  readonly articles = input(false);
  /** Whether it can have a poll or an event. */
  readonly asks = input(false);
  /** Who writes it for whom, for the people it can mention. */
  readonly authorId = input.required<string | undefined>();
  readonly teamId = input.required<string | null>();
  readonly spaceId = input<string | null>(null);
  /** Posts were added, removed or split. What is typed is an `input` event. */
  readonly changed = output<void>();
  readonly toArticle = output<void>();
  private readonly announcer = inject(Announcer);
  private readonly injector = inject(Injector);
  private readonly fields = viewChildren<ElementRef<HTMLTextAreaElement>>('field');
  private readonly attached = viewChildren(MediaAttach);
  private readonly question = viewChild(QuestionFields);
  protected readonly limit = inject(APP_CONFIG).settings.shortPostCharacters;
  protected readonly most = MAX_THREAD;
  protected readonly characters = countCharacters;
  protected readonly problem = signal('');
  /** Every image is uploaded, and described where that is asked for. */
  readonly ready = computed(() => this.attached().every((images) => images.ready()));

  focus(index = 0): void {
    // ngModel enables a box in a microtask after the render that says so, and a disabled one takes no focus.
    afterNextRender(() => queueMicrotask(() => this.fields()[index]?.nativeElement.focus()), {
      injector: this.injector,
    });
  }

  async saveAltText(): Promise<void> {
    for (const images of this.attached()) await images.saveAltText();
  }

  protected ask(what: 'poll' | 'event'): void {
    if (what === 'poll') this.writing().poll.set({ options: ['', ''], days: 1 });
    else this.writing().event.set({ start: '', end: '', place: '' });
    this.question()?.focus();
    this.changed.emit();
  }

  /** Whether it is only text, which is all that goes on as an article. */
  protected onlyText(): boolean {
    const { images, poll, event } = this.writing();
    return !images.items().length && !poll() && !event();
  }

  /** Puts posts into the thread, the first of them at `index`, and goes on writing there. */
  protected insert(index: number, texts: string[]): void {
    this.writing().thread.update((thread) => [
      ...thread.slice(0, index - 1),
      ...texts.map((text) => new WrittenPost(text)),
      ...thread.slice(index - 1),
    ]);
    this.focus(index);
    this.changed.emit();
  }

  protected remove(post: WrittenPost): void {
    const index = this.writing().posts().indexOf(post);
    post.images.clear();
    this.writing().thread.update((thread) => thread.filter((other) => other !== post));
    this.problem.set('');
    this.focus(index - 1);
    this.announcer.announce(`Post ${index + 1} removed.`);
    this.changed.emit();
  }

  protected split(post: WrittenPost): void {
    const [first, ...rest] = splitText(post.body, this.limit);
    const posts = this.writing().posts();
    if (posts.length + rest.length > MAX_THREAD) {
      this.problem.set(`This is longer than the ${MAX_THREAD} posts a thread can have.`);
      return;
    }
    this.problem.set('');
    post.body = first;
    this.insert(posts.indexOf(post) + 1, rest);
    this.announcer.announce(`Split into ${rest.length + 1} posts.`);
  }
}
