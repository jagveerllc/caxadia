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
import { ProfilePicture } from '@jagveerllc/platform/profiles';
import { Announcer } from '@jagveerllc/platform/ui';
import { Api } from '@/core/api';
import { ProfileHandlePipe, ProfileNamePipe } from '@/core/profiles';
import type { Profile } from '@/api/types';
import { handlesIn } from './post-text';

/** The start of a handle right before the caret. */
const STARTED = /(?<![A-Za-z0-9_@-])@([A-Za-z0-9][A-Za-z0-9-]{0,39})$/;
/** How long to wait after a key before asking who fits, and who the finished handles are. */
const SUGGEST_AFTER = 150;
const CHECK_AFTER = 1000;

let fields = 0;

/**
 * Goes after a text box in a `.mention-field`. Offers people while an `@handle` is typed there, and says which handles in
 * it mention nobody. Both are about who can read the post, so they depend on who writes it and who may see it.
 */
@Component({
  selector: 'app-mentions',
  imports: [ProfileHandlePipe, ProfileNamePipe, ProfilePicture],
  template: `
    @if (matches().length) {
      <ul
        class="mention-list"
        role="listbox"
        aria-label="People to mention"
        [id]="listId"
        [style.--x.px]="caret().left"
        [style.--y.px]="caret().top"
      >
        @for (profile of matches(); track profile.id) {
          <li
            role="option"
            [id]="listId + '-' + $index"
            [attr.aria-selected]="$index === active()"
            (mousedown)="$event.preventDefault()"
            (mousemove)="active.set($index)"
            (click)="pick(profile)"
          >
            <app-profile-picture [profile]="profile" />
            <span class="mention-name"
              ><strong>{{ profile | profileName }}</strong
              ><span class="muted small-text">{{ profile | profileHandle }}</span></span
            >
          </li>
        }
      </ul>
    }
    @if (nobody(); as note) {
      <p class="muted small-text mention-note">{{ note }}</p>
    }
  `,
})
export class Mentions {
  readonly field = input.required<HTMLTextAreaElement>();
  readonly text = input.required<string>();
  readonly authorId = input.required<string | undefined>();
  /** The team whose members alone will read it; null for everyone. */
  readonly teamId = input.required<string | null>();
  /** Or the Space it is written in. */
  readonly spaceId = input<string | null>(null);
  /** Or the draft it is a comment on, which only those who can edit it read. */
  readonly draftId = input<string>();
  protected readonly listId = `mentions-${++fields}`;
  protected readonly matches = signal<Profile[]>([]);
  protected readonly active = signal(0);
  protected readonly caret = signal({ left: 0, top: 0 });
  private readonly api = inject(Api);
  private readonly announcer = inject(Announcer);
  /** Who writes it for whom, as the server is asked. */
  private readonly context = computed(() => {
    const authorId = this.authorId();
    const teamId = this.teamId();
    const spaceId = this.spaceId();
    const draftId = this.draftId();
    return authorId
      ? {
          authorId,
          ...(teamId ? { teamId } : {}),
          ...(spaceId ? { spaceId } : {}),
          ...(draftId ? { draftId } : {}),
        }
      : null;
  });
  /** Whether each finished handle is someone who can read this post. */
  private readonly known = signal<ReadonlyMap<string, boolean>>(new Map());
  protected readonly nobody = computed(() => {
    const unknown = handlesIn(this.text())
      .filter((handle) => this.known().get(handle) === false)
      .map((handle) => `@${handle}`);
    const last = unknown.pop();
    if (!last) return '';
    const subject = unknown.length ? `${unknown.join(', ')} and ${last} aren’t` : `${last} isn’t`;
    return `${subject} anyone who can read this, so nobody is notified.`;
  });
  private timer?: ReturnType<typeof setTimeout>;
  private asked = 0;

  constructor() {
    inject(DestroyRef).onDestroy(() => this.close());
    effect((onCleanup) => {
      const field = this.field();
      const stop = new AbortController();
      const on = <K extends keyof HTMLElementEventMap>(
        name: K,
        act: (event: HTMLElementEventMap[K]) => void
      ) => field.addEventListener(name, act, { signal: stop.signal, capture: true });
      field.setAttribute('aria-autocomplete', 'list');
      on('input', () => this.look());
      on('click', () => this.close());
      on('blur', () => this.close());
      on('keydown', (event) => this.key(event));
      onCleanup(() => stop.abort());
    });
    effect(() => {
      const field = this.field();
      if (this.matches().length) {
        field.setAttribute('aria-controls', this.listId);
        field.setAttribute('aria-activedescendant', `${this.listId}-${this.active()}`);
      } else {
        field.removeAttribute('aria-controls');
        field.removeAttribute('aria-activedescendant');
      }
    });
    effect(() => {
      this.context();
      untracked(() => {
        this.close();
        this.known.set(new Map());
      });
    });
    effect((onCleanup) => {
      const context = this.context();
      const open = handlesIn(this.text()).filter((handle) => !this.known().has(handle));
      if (!context || !open.length) return;
      const timer = setTimeout(() => void this.check(open), CHECK_AFTER);
      onCleanup(() => clearTimeout(timer));
    });
  }

  /** Puts someone's handle where it was started. */
  pick(profile: Profile): void {
    const field = this.field();
    const end = field.selectionStart;
    const started = STARTED.exec(field.value.slice(0, end));
    this.close();
    if (!started) return;
    const rest = /^[A-Za-z0-9-]*/.exec(field.value.slice(end))![0].length;
    const space = /^\s/.test(field.value.slice(end + rest)) ? '' : ' ';
    this.known.update((known) => new Map(known).set(profile.handle!, true));
    field.setRangeText(`@${profile.handle}${space}`, started.index, end + rest, 'end');
    field.dispatchEvent(new Event('input', { bubbles: true }));
    field.focus();
  }

  private look(): void {
    this.close();
    const field = this.field();
    if (!this.context() || field.selectionStart !== field.selectionEnd) return;
    const started = STARTED.exec(field.value.slice(0, field.selectionStart));
    if (!started) return;
    const asked = this.asked;
    this.timer = setTimeout(async () => {
      const found = await this.ask({ query: started[1] });
      if (!found?.length || asked !== this.asked) return;
      this.caret.set(caretPosition(field, started.index));
      this.active.set(0);
      this.matches.set(found);
      this.announcer.announce(
        `${found.length === 1 ? 'One person' : `${found.length} people`} to mention. Arrow keys choose, Enter inserts.`
      );
    }, SUGGEST_AFTER);
  }

  private close(): void {
    clearTimeout(this.timer);
    this.asked++;
    this.matches.set([]);
  }

  private key(event: KeyboardEvent): void {
    const { length } = this.matches();
    // Ctrl+Enter and ⌘+Enter send the post.
    if (!length || event.isComposing || event.ctrlKey || event.metaKey) return;
    if (event.key === 'ArrowDown') this.active.update((index) => (index + 1) % length);
    else if (event.key === 'ArrowUp') this.active.update((index) => (index + length - 1) % length);
    else if (event.key === 'Enter' || event.key === 'Tab') this.pick(this.matches()[this.active()]);
    else if (event.key === 'Escape') this.close();
    else {
      if (event.key.startsWith('Arrow') || event.key === 'Home' || event.key === 'End')
        this.close();
      return;
    }
    event.preventDefault();
    event.stopImmediatePropagation();
  }

  private async check(handles: string[]): Promise<void> {
    const context = this.context();
    const found = await this.ask({ handles: handles.join(',') });
    if (!found || context !== this.context()) return;
    const exist = new Set(found.map((profile) => profile.handle));
    this.known.update(
      (known) =>
        new Map([...known, ...handles.map((handle) => [handle, exist.has(handle)] as const)])
    );
  }

  /** Undefined when the server didn't answer: writing goes on without this help. */
  private async ask(params: Record<string, string>): Promise<Profile[] | undefined> {
    try {
      return (
        await this.api.get<{ items: Profile[] }>('/mentions', { ...this.context(), ...params })
      ).items;
    } catch {
      return undefined;
    }
  }
}

/** Below the line that has the character at `index`: measured on a copy of the box, because a text box doesn't say. */
function caretPosition(field: HTMLTextAreaElement, index: number): { left: number; top: number } {
  const copy = document.createElement('div');
  const style = getComputedStyle(field);
  for (const property of [
    'box-sizing',
    'width',
    'padding',
    'border-width',
    'font',
    'letter-spacing',
    'line-height',
    'tab-size',
  ])
    copy.style.setProperty(property, style.getPropertyValue(property));
  copy.style.cssText +=
    ';position:absolute;visibility:hidden;white-space:pre-wrap;overflow-wrap:break-word;border-style:solid';
  copy.textContent = field.value.slice(0, index);
  const at = document.createElement('span');
  at.textContent = '@';
  copy.append(at);
  field.parentElement!.append(copy);
  const place = {
    left: field.offsetLeft + at.offsetLeft,
    top: field.offsetTop + at.offsetTop + at.offsetHeight - field.scrollTop,
  };
  copy.remove();
  return place;
}
