import { Component, inject, input, output, signal, viewChild } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { Announcer } from '@jagveerllc/platform/ui';
import { errorMessage } from '@jagveerllc/platform/http';
import { Api } from '@/core/api';
import { PostCard } from '@/features/posts';
import type { Post } from '@/api/types';

/** What an agent wrote, with what a person can do about it: publish it, change it first, or decline it and say why. */
@Component({
  selector: 'app-waiting-post',
  imports: [PostCard],
  template: `
    <app-post-card [post]="post()" (changed)="changed.emit($event)" />
    <div class="waiting-actions">
      @if (declining()) {
        <form (submit)="$event.preventDefault(); decline(reason.value)">
          <label [for]="'reason-' + post().id">Why not? The agent gets your answer.</label
          ><textarea
            #reason
            class="textarea"
            rows="2"
            maxlength="500"
            [id]="'reason-' + post().id"
            [disabled]="busy()"
            (keydown.escape)="declining.set(false)"
          ></textarea>
          <button type="submit" class="btn btn-danger" [disabled]="busy()">Decline</button
          ><button
            type="button"
            class="btn btn-ghost"
            [disabled]="busy()"
            (click)="declining.set(false)"
          >
            Cancel
          </button>
        </form>
      } @else {
        <button
          type="button"
          class="btn btn-primary"
          [disabled]="busy() || card()?.editing()"
          (click)="publish()"
        >
          Publish</button
        ><button
          type="button"
          class="btn btn-secondary"
          [disabled]="busy()"
          (click)="declining.set(true)"
        >
          Decline…
        </button>
      }
      @if (error()) {
        <p class="form-error" role="alert">{{ error() }}</p>
      }
    </div>
  `,
  styles: `
    :host {
      display: block;
    }
    .waiting-actions {
      margin: 0.5rem 0 2rem;
    }
    .waiting-actions .btn {
      margin-right: 0.5rem;
    }
    .waiting-actions label {
      display: block;
      font-size: 0.8rem;
      margin-bottom: 0.4rem;
    }
    .waiting-actions textarea {
      width: 100%;
      margin-bottom: 0.5rem;
    }
  `,
})
export class WaitingPost {
  readonly post = input.required<Post>();
  /** It was changed, or it is gone (null). */
  readonly changed = output<Post | null>();
  /** Somebody else was faster, or the agent changed it: the list isn't right any more. */
  readonly outdated = output<void>();
  private readonly api = inject(Api);
  private readonly announcer = inject(Announcer);
  protected readonly card = viewChild(PostCard);
  protected readonly declining = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal('');

  protected publish(): Promise<void> {
    const { id, updatedAt } = this.post();
    return this.decide('Published.', () =>
      this.api.patch(`/posts/${id}`, { status: 'published', expectedUpdatedAt: updatedAt })
    );
  }

  protected decline(reason: string): Promise<void> {
    return this.decide('Declined.', () =>
      this.api.post(`/posts/${this.post().id}/decline`, { reason })
    );
  }

  private async decide(done: string, send: () => Promise<unknown>): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      await send();
      this.announcer.announce(done);
      this.changed.emit(null);
    } catch (e) {
      this.error.set(errorMessage(e));
      if (e instanceof HttpErrorResponse && e.status === 409) this.outdated.emit();
    } finally {
      this.busy.set(false);
    }
  }
}
