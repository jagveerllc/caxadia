import { Component, OnInit, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Announcer, Dialog } from '@jagveerllc/platform/ui';
import { Api } from '@/core/api';
import { errorMessage } from '@jagveerllc/platform/http';
import type { Post, QuotePolicy, ReplyPolicy } from '@/api/types';
import { QUOTE_CHOICES, REPLY_CHOICES } from './interactions';

/**
 * Changes who may reply to or quote a post after it was published (`PATCH
 * /api/posts/{id}` with the policies and the version being edited). Only a
 * conversation's first post sets who can reply. Emits `closed` with the saved post, or null when
 * cancelled.
 */
@Component({
  selector: 'app-interaction-settings',
  imports: [FormsModule, Dialog],
  template: `
    <app-dialog
      heading="Who can reply or quote"
      panelClass="max-w-md"
      [busy]="busy()"
      (closed)="closed.emit(null)"
    >
      <form class="contents" (ngSubmit)="save()">
        <div class="dialog-body interaction-settings">
          @if (post().replyToId) {
            <p class="muted small-text">Who can reply is set by the conversation’s first post.</p>
          } @else {
            <label for="settings-replies">Who can reply</label
            ><select id="settings-replies" name="replies" class="select" [(ngModel)]="replies">
              @for (choice of replyChoices; track choice.value) {
                <option [value]="choice.value">{{ choice.label }}</option>
              }
            </select>
          }
          <label for="settings-quotes">Who can quote</label
          ><select id="settings-quotes" name="quotes" class="select" [(ngModel)]="quotes">
            @for (choice of quoteChoices; track choice.value) {
              <option [value]="choice.value">{{ choice.label }}</option>
            }
          </select>
          <p class="muted small-text">Changes apply only to new replies and quotes.</p>
          @if (error()) {
            <p class="form-error" role="alert">{{ error() }}</p>
          }
        </div>
        <div class="dialog-footer">
          <button
            type="button"
            class="btn btn-ghost"
            [disabled]="busy()"
            (click)="closed.emit(null)"
          >
            Cancel
          </button>
          <button type="submit" class="btn btn-primary" [disabled]="busy()">
            {{ busy() ? 'Saving…' : 'Save' }}
          </button>
        </div>
      </form>
    </app-dialog>
  `,
  styles: `
    .interaction-settings {
      display: grid;
      gap: 0.4rem;
    }
    .interaction-settings label {
      margin-top: 0.4rem;
      font-size: 0.75rem;
      color: var(--color-fg-2);
    }
  `,
})
export class InteractionSettings implements OnInit {
  private readonly api = inject(Api);
  private readonly announcer = inject(Announcer);
  readonly post = input.required<Post>();
  readonly closed = output<Post | null>();
  readonly replyChoices = REPLY_CHOICES;
  readonly quoteChoices = QUOTE_CHOICES;
  readonly busy = signal(false);
  readonly error = signal('');
  replies: ReplyPolicy = 'anyone';
  quotes: QuotePolicy = 'anyone';
  private original!: Post;

  ngOnInit(): void {
    this.original = this.post();
    this.replies = this.original.replyPolicy ?? 'anyone';
    this.quotes = this.original.quotePolicy ?? 'anyone';
  }

  async save(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      const post = await this.api.patch<Post>(`/posts/${this.original.id}`, {
        expectedUpdatedAt: this.original.updatedAt,
        quotes: this.quotes,
        ...(this.original.replyToId ? {} : { replies: this.replies }),
      });
      this.announcer.announce('Saved who can reply or quote.');
      this.closed.emit(post);
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
}
