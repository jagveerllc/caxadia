import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { HttpClient } from '@angular/common/http';
import { Assistant, Conversations, TurnDetails } from '@jagveerllc/platform/assistant';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { LoadErrorComponent } from '@jagveerllc/platform/ui';
import type { ChatConfig } from '@/api/types';
import { WorkspaceService } from '@/core/workspaces';
import { ChatProposal } from './chat-proposal';
import { ChatStore } from './chat.store';

interface Refusal {
  title: string;
  text?: string;
  link?: string;
  href?: string | null;
}

/** Chat in the current workspace (docs/chat.md): the conversation, and the saved ones beside it. */
@Component({
  selector: 'app-chat-page',
  imports: [Assistant, ChatProposal, Conversations, LoadErrorComponent, TurnDetails],
  providers: [ChatStore],
  host: { class: 'flex min-h-0 flex-1 flex-col lg:flex-row' },
  template: `
    <div class="flex shrink-0 items-center border-b border-line px-4 py-2 lg:sr-only">
      <h1 class="mr-auto text-base">Chat</h1>
      <button
        type="button"
        class="btn btn-ghost btn-sm lg:hidden"
        aria-controls="conversations"
        [attr.aria-expanded]="listOpen()"
        (click)="listOpen.set(!listOpen())"
      >
        {{ listOpen() ? 'Close the list' : 'Your conversations' }}
      </button>
    </div>
    <aside
      class="flex-1 overflow-y-auto border-line p-4 lg:block lg:w-72 lg:flex-none lg:border-r"
      [class.hidden]="!listOpen()"
      id="conversations"
      aria-label="Your conversations"
    >
      <app-conversations
        [list]="chat.saved"
        [active]="chat.conversation()"
        [remove]="chat.remove"
        (started)="chat.restart(); listOpen.set(false)"
        (opened)="chat.choose($event); listOpen.set(false)"
        (removed)="$event === chat.conversation() && chat.restart()"
      />
    </aside>
    <div class="flex min-h-0 min-w-0 flex-1 flex-col lg:flex" [class.hidden]="listOpen()">
      @if (chat.error(); as error) {
        <p class="notice notice-danger mx-4 mt-4" role="alert">{{ error }}</p>
      }
      @if (config.error(); as error) {
        <app-load-error
          class="p-4"
          message="We couldn’t check whether you can use Chat here."
          [detail]="reason(error)"
          (retry)="config.reload()"
        />
      } @else if (refusal(); as refusal) {
        <div class="notice m-4 mb-0 flex-wrap items-center" data-testid="chat-refusal">
          <p class="min-w-0 flex-1">
            <strong class="font-medium text-fg">{{ refusal.title }}</strong> {{ refusal.text }}
          </p>
          @if (refusal.href; as href) {
            <a class="link" [href]="href">{{ refusal.link }}</a>
          }
          <button type="button" class="btn btn-secondary btn-sm" (click)="config.reload()">
            Check again
          </button>
        </div>
      }
      @if (config.isLoading() || chat.loading()) {
        <p class="p-4 text-sm text-fg-3" role="status">Opening Chat…</p>
      } @else {
        <app-assistant
          class="mx-auto w-full max-w-3xl flex-1"
          [turns]="chat.turns()"
          [maxLength]="8000"
          [suggestions]="suggestions"
          placeholder="Ask about your network, or start with an idea"
          [canAsk]="enabled()"
          [(draft)]="draft"
          (ask)="chat.ask($event)"
          (stop)="chat.stop()"
          (retry)="chat.retry($event)"
          (restart)="chat.restart()"
        >
          @if (enabled()) {
            <div assistantIntro class="space-y-2 pb-4 text-fg-2">
              <p>
                Chat finds and sums up what you can read here, your teams’ conversations included,
                and prepares posts as <strong class="font-medium">{{ workspace().name }}</strong>.
                It asks before it changes anything.
              </p>
              <p class="text-fg-3">
                What you write and what it reads for you go to the AI provider that this network
                uses. It can be wrong, so check what matters. Your conversations are saved for you
                alone until you delete them.
              </p>
            </div>
          }
          <ng-template [appTurnDetails]="chat.turns()" let-turn>
            @for (action of turn.actions; track action.id) {
              <app-chat-proposal [action]="action" [canConfirm]="enabled()" />
            }
          </ng-template>
          <p assistantContext class="text-xs text-fg-3">
            Counts toward the usage of {{ workspace().name }}.
            @if (workspaces.accountUrl('usage'); as usage) {
              <a class="link" [href]="usage">View usage</a>
            }
          </p>
        </app-assistant>
      }
    </div>
  `,
})
export class ChatPage {
  protected readonly chat = inject(ChatStore);
  protected readonly workspaces = inject(WorkspaceService);
  private readonly http = inject(HttpClient);
  /** The saved conversation in the address (`?c=`). */
  readonly c = input<string>();

  // The page belongs to one workspace: another one builds it anew.
  protected readonly workspace = computed(() => this.workspaces.current()!);
  /** On a small screen the list of conversations takes the place of the conversation. */
  protected readonly listOpen = signal(false);
  protected readonly draft = signal('');
  protected readonly reason = errorMessage;
  protected readonly suggestions = [
    'Help me catch up on recent conversations.',
    'Help me find conversations about a topic. Ask me what I’m interested in.',
    'Help me write a post. Ask me what I want to share first.',
  ];

  protected readonly config = rxResource({
    stream: () =>
      this.http.get<ChatConfig>('/api/chat/config', {
        params: { workspaceId: this.workspace().id },
        ...inlineErrors(),
      }),
  });
  protected readonly enabled = computed(
    () => this.config.hasValue() && this.config.value().enabled
  );

  /** Why this workspace can't use Chat. Its saved conversations can still be read and deleted. */
  protected readonly refusal = computed((): Refusal | null => {
    const config = this.config.hasValue() ? this.config.value() : null;
    if (!config || config.enabled) return null;
    const { name } = this.workspace();
    switch (config.unavailableReason) {
      case 'purchase-required':
        return {
          title: 'Chat needs a separate purchase.',
          link: 'View Chat access',
          href: config.marketplace,
        };
      case 'accounts-unavailable':
        return { title: 'We couldn’t check whether you can use Chat.', text: 'Try again shortly.' };
      case 'role-not-allowed':
        return {
          title: `You’re a Viewer in ${name}.`,
          text: 'Chat needs the Member role. Choose another workspace, or ask an admin of this one.',
          link: 'View members',
          href: this.workspaces.accountUrl('manageWorkspace'),
        };
      case 'feature-not-included':
      case 'product-not-included':
        return {
          title: `The plan of ${name} doesn’t include Chat.`,
          text: 'Choose another workspace, or change the plan.',
          link: 'View plans',
          href: this.workspaces.accountUrl('upgrade'),
        };
      default:
        return {
          title: 'Chat is off on this network.',
          text: 'Whoever runs it can connect an AI provider.',
        };
    }
  });

  constructor() {
    effect(() => {
      const id = this.c() ?? null;
      untracked(() => this.chat.open(id));
    });
  }
}
