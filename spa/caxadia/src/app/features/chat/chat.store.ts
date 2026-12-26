import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { DestroyRef, Injectable, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Router } from '@angular/router';
import type { AssistantTurn } from '@jagveerllc/platform/assistant';
import {
  EventStreams,
  errorMessage,
  inlineErrors,
  isNotFound,
  problemLinks,
} from '@jagveerllc/platform/http';
import { pagedList } from '@jagveerllc/platform/lists';
import { AiModelChoice } from '@jagveerllc/platform/shell';
import type { Subscription } from 'rxjs';
import type {
  ChatAction,
  ChatConversation,
  ChatConversationPage,
  ChatConversationSummary,
  ChatResponse,
  ChatToolTrace,
} from '@/api/types';
import { Api } from '@/core/api';
import { WorkspaceService } from '@/core/workspaces';

/** A question, its answer and the changes that the answer proposes. */
export interface ChatTurn extends AssistantTurn {
  actions?: readonly ChatAction[];
}

/** What Chat says while it works, and then its answer. */
type ChatEvent = { event: 'step'; data: ChatToolTrace } | { event: 'answer'; data: ChatResponse };

/**
 * The conversation that a Chat page shows. The server keeps it: a question goes there alone, with the conversation it
 * continues. A new one is saved with its first answer, and from then on the page's address has its id (`?c=`).
 */
@Injectable()
export class ChatStore {
  private readonly api = inject(Api);
  private readonly http = inject(HttpClient);
  private readonly streams = inject(EventStreams);
  private readonly router = inject(Router);
  private readonly model = inject(AiModelChoice);
  private readonly workspaces = inject(WorkspaceService);
  private readonly destroyRef = inject(DestroyRef);

  readonly turns = signal<readonly ChatTurn[]>([]);
  /** The saved conversation that is open, or null for a new one. */
  readonly conversation = signal<string | null>(null);
  readonly loading = signal(false);
  readonly error = signal('');
  /** The person's saved conversations in this workspace, the one used last first. */
  readonly saved = pagedList<ChatConversationSummary>({
    fetch: (cursor) =>
      this.api.get<ChatConversationPage>('/chat/conversations', {
        workspaceId: this.workspaces.current()!.id,
        cursor,
      }),
    noun: ['conversation', 'conversations'],
  });
  private request?: Subscription;

  /** Shows a saved conversation, or an empty new one. */
  open(id: string | null): void {
    if (id === this.conversation()) return;
    this.clear();
    if (!id) return;
    this.conversation.set(id);
    this.loading.set(true);
    this.request = this.http
      .get<ChatConversation>(`/api/chat/conversations/${encodeURIComponent(id)}`, {
        params: { workspaceId: this.workspaces.current()!.id },
        ...inlineErrors(),
      })
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: ({ messages }) => {
          this.loading.set(false);
          this.turns.set(
            messages.flatMap((message, i) =>
              message.role === 'user'
                ? [
                    {
                      id: message.id,
                      question: message.content,
                      ...answer(messages[i + 1]?.content ?? '', messages[i + 1]),
                    },
                  ]
                : []
            )
          );
        },
        error: (error: unknown) => {
          this.clear();
          this.error.set(
            isNotFound(error)
              ? 'That conversation isn’t available in this workspace. It may have been deleted.'
              : errorMessage(error)
          );
          this.address();
        },
      });
  }

  /** Opens a saved conversation from the list. */
  choose(id: string): void {
    this.open(id);
    this.address(false);
  }

  readonly remove = (id: string): Promise<void> => this.api.delete(`/chat/conversations/${id}`);

  /** Starts a new conversation. */
  restart(): void {
    this.clear();
    this.address(false);
  }

  ask(question: string): void {
    this.send({ id: crypto.randomUUID(), question, state: 'running' });
  }

  retry({ id, question }: AssistantTurn): void {
    this.send({ id, question, state: 'running' });
  }

  /** The server stops too, before its next call to the model. */
  stop(): void {
    this.request?.unsubscribe();
    this.turns.update((turns) =>
      turns.map((turn) => (turn.state === 'running' ? { ...turn, state: 'stopped' } : turn))
    );
  }

  private send(turn: ChatTurn): void {
    this.error.set('');
    this.put(turn);
    const done: ChatToolTrace[] = [];
    this.request = this.streams
      .send<ChatEvent>('/api/chat', {
        workspaceId: this.workspaces.current()!.id,
        conversationId: this.conversation(),
        message: turn.question,
        model: this.model.requested(),
      })
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: ({ event, data }) => {
          if (event === 'step') {
            done.push(data);
            this.put({ ...turn, steps: steps(done) });
            return;
          }
          this.put({ ...turn, ...answer(data.message, data) });
          this.conversation.set(data.conversationId);
          this.address();
          void this.saved.load({ keep: true });
        },
        error: (error: unknown) =>
          this.put({
            ...turn,
            state: 'failed',
            error: errorMessage(error),
            links: this.links(error),
          }),
      });
  }

  private put(turn: ChatTurn): void {
    this.turns.update((turns) =>
      turns.some(({ id }) => id === turn.id)
        ? turns.map((other) => (other.id === turn.id ? turn : other))
        : [...turns, turn]
    );
  }

  private clear(): void {
    this.request?.unsubscribe();
    this.turns.set([]);
    this.conversation.set(null);
    this.loading.set(false);
    this.error.set('');
  }

  /** Reloading the page, or a link to it, opens the same conversation. */
  private address(replaceUrl = true): void {
    void this.router.navigate([], {
      queryParams: { c: this.conversation() },
      queryParamsHandling: 'merge',
      replaceUrl,
    });
  }

  private links(error: unknown) {
    return error instanceof HttpErrorResponse && error.error?.type
      ? problemLinks(error.error, undefined, (url) => this.workspaces.accountLink(url))
      : [];
  }
}

function answer(
  text: string,
  from?: { tools: ChatToolTrace[]; actions: ChatAction[] }
): Pick<ChatTurn, 'state' | 'answer' | 'steps' | 'actions'> {
  return {
    state: 'done',
    answer: text,
    steps: steps(from?.tools ?? []),
    actions: from?.actions,
  };
}

function steps(tools: readonly ChatToolTrace[]): ChatTurn['steps'] {
  return tools.map(({ summary, failed }) => ({
    label: summary,
    state: failed ? 'failed' : 'done',
  }));
}
