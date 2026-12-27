import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, input, linkedSignal, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { errorMessage, problemLinks } from '@jagveerllc/platform/http';
import type { ChatAction } from '@/api/types';
import { Api } from '@/core/api';
import { WorkspaceService } from '@/core/workspaces';

/** The arguments that the summary and the link already say, or that only the server needs. */
const SAID = [
  'id',
  'postId',
  'handle',
  'replyToId',
  'quoteOfId',
  'enabled',
  'authorId',
  'workspaceId',
  'spaceId',
  'idempotencyKey',
];

/** A change that Chat prepared, with everything it will do. Nothing happens until the person confirms it. */
@Component({
  selector: 'app-chat-proposal',
  imports: [RouterLink],
  host: { class: 'block' },
  template: `
    <section
      class="space-y-3 rounded-xl border border-line-strong bg-surface-2 p-4"
      [attr.aria-label]="label(action().name) + ' proposal'"
      data-testid="chat-proposal"
    >
      <div>
        <h3 class="text-sm font-medium">{{ label(action().name) }}</h3>
        <p class="mt-1 text-fg-2">{{ action().summary }}</p>
      </div>
      @if (post(); as id) {
        <a class="link text-xs" [routerLink]="['/posts', id]" target="_blank" rel="noopener"
          >Open the post it’s about</a
        >
      }
      <dl class="grid gap-x-4 gap-y-1 text-[13px] sm:grid-cols-[auto_minmax(0,1fr)]">
        @for (field of fields(); track field.name) {
          <dt class="text-fg-3">{{ label(field.name) }}</dt>
          <dd class="mb-1 wrap-anywhere whitespace-pre-wrap">{{ field.value }}</dd>
        }
      </dl>
      @if (error(); as text) {
        <p class="text-danger-fg" role="alert">
          {{ text }}
          @for (link of links(); track link.href) {
            <a class="link" [href]="link.href">{{ link.label }}</a>
          }
        </p>
      }
      @switch (state()) {
        @case ('pending') {
          @if (canConfirm()) {
            <div class="flex flex-wrap items-center gap-2">
              <button
                type="button"
                class="btn btn-primary btn-sm"
                [disabled]="busy()"
                (click)="decide('confirm')"
                data-testid="chat-confirm"
              >
                {{ busy() === 'confirm' ? 'Applying…' : 'Confirm' }}
              </button>
              <button
                type="button"
                class="btn btn-ghost btn-sm"
                [disabled]="busy()"
                (click)="decide('dismiss')"
              >
                Dismiss
              </button>
              <span class="text-xs text-fg-3">Confirm within five minutes.</span>
            </div>
          } @else {
            <p class="text-xs text-fg-3">Chat is off here, so this can’t be confirmed.</p>
          }
        }
        @case ('done') {
          <p class="text-success-fg" role="status">Done</p>
        }
        @case ('dismissed') {
          <p class="text-fg-3" role="status">Dismissed. Nothing was changed.</p>
        }
        @case ('expired') {
          <p class="text-fg-3">Expired. Nothing was changed. Ask Chat to prepare it again.</p>
        }
      }
    </section>
  `,
})
export class ChatProposal {
  private readonly api = inject(Api);
  private readonly workspaces = inject(WorkspaceService);
  readonly action = input.required<ChatAction>();
  readonly canConfirm = input(true);

  protected readonly state = linkedSignal(() => this.action().state);
  protected readonly busy = signal<'confirm' | 'dismiss' | null>(null);
  protected readonly error = signal('');
  protected readonly links = signal<ReturnType<typeof problemLinks>>([]);

  /** The post it changes, answers, quotes or reacts to. */
  protected readonly post = computed(() => {
    const { name, arguments: args } = this.action();
    const own = name === 'update_post' || name === 'delete_post' ? args['id'] : null;
    return own ?? args['postId'] ?? args['replyToId'] ?? args['quoteOfId'] ?? null;
  });

  protected readonly fields = computed(() =>
    Object.entries(this.action().arguments)
      .filter(([name, value]) => value !== null && !SAID.includes(name))
      .map(([name, value]) => ({ name, value: this.value(name, value) }))
  );

  /** `publishAt` is "Publish at". */
  protected label(name: string): string {
    const words = name
      .replace(/([a-z])([A-Z])/g, '$1 $2')
      .replaceAll('_', ' ')
      .toLowerCase();
    return words.charAt(0).toUpperCase() + words.slice(1);
  }

  /** Confirming the same proposal twice does it once, so a failure can be tried again. */
  protected async decide(decision: 'confirm' | 'dismiss'): Promise<void> {
    this.busy.set(decision);
    this.error.set('');
    this.links.set([]);
    try {
      await this.api.post(decision === 'confirm' ? '/chat/actions' : '/chat/actions/dismiss', {
        workspaceId: this.workspaces.current()!.id,
        token: this.action().token,
      });
      this.state.set(decision === 'confirm' ? 'done' : 'dismissed');
    } catch (error) {
      this.error.set(errorMessage(error));
      if (error instanceof HttpErrorResponse)
        this.links.set(
          problemLinks(error.error, undefined, (url) => this.workspaces.accountLink(url))
        );
    } finally {
      this.busy.set(null);
    }
  }

  private value(name: string, value: unknown): string {
    if (name === 'audience')
      return value === 'team'
        ? 'Only the team'
        : value === 'space'
          ? 'Only the members of its Space'
          : 'Everyone here';
    if (name === 'status') return value === 'draft' ? 'Draft, not published' : 'Published';
    if (Array.isArray(value)) return value.join('\n\n');
    return typeof value === 'string' ? value : JSON.stringify(value, null, 2);
  }
}
