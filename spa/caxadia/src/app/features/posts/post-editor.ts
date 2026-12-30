import {
  Component,
  OnInit,
  afterNextRender,
  computed,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ConfirmDialogComponent, Announcer } from '@jagveerllc/platform/ui';
import { APP_CONFIG } from '@/core/config';
import { Api } from '@/core/api';
import { errorMessage } from '@jagveerllc/platform/http';
import type { Post } from '@/api/types';
import { PostFields } from './post-fields';
import { ScheduleDialog } from './schedule-dialog';
import { Writing } from './writing';
import { ProfileNamePipe } from '@/core/profiles';

/**
 * Edits a short post in place (`PATCH /api/posts/{id}`): its text, its images (kept, removed or added) and their alt text,
 * which is saved first, as the composer does. The server keeps the version of a published post that it replaces (the
 * "Edited" history). One that isn't published is edited with its whole thread, and a draft is published or scheduled from
 * here. Emits the saved post, or `cancelled`.
 */
@Component({
  selector: 'app-post-editor',
  imports: [ConfirmDialogComponent, FormsModule, PostFields, ScheduleDialog, ProfileNamePipe],
  template: `
    <form
      class="post-editor"
      (ngSubmit)="save()"
      (keydown.control.enter)="$event.preventDefault(); save()"
      (keydown.meta.enter)="$event.preventDefault(); save()"
    >
      <app-post-fields
        [writing]="writing"
        [fieldId]="'edit-body-' + post().id"
        label="Edit your post"
        fieldClass="textarea"
        [rows]="4"
        [disabled]="busy()"
        [threads]="threads()"
        [asks]="threads()"
        [authorId]="post().author.id"
        [teamId]="post().audience === 'team' ? post().workspaceId : null"
        [spaceId]="post().space?.joined ? post().space!.id : null"
        (keydown.escape)="$event.stopPropagation(); cancel()"
      />
      @if (error()) {
        <p class="form-error" role="alert">{{ error() }}</p>
      }
      <div class="post-editor-actions">
        <button type="button" class="btn btn-ghost" [disabled]="busy()" (click)="cancel()">
          Cancel
        </button>
        @if (post().status === 'draft') {
          <button
            type="button"
            class="btn btn-ghost"
            aria-haspopup="dialog"
            [disabled]="!canSave()"
            (click)="scheduling.set(true)"
          >
            {{ post().publishAt ? 'Change schedule' : 'Schedule' }}
          </button>
          <button type="submit" class="btn btn-secondary" [disabled]="!canSave()">
            {{ busy() ? 'Saving…' : 'Save draft' }}
          </button>
          <button
            type="button"
            class="btn btn-primary"
            [disabled]="!canSave()"
            (click)="save({ status: 'published' })"
          >
            Post
          </button>
        } @else {
          <button type="submit" class="btn btn-primary" [disabled]="!canSave()">
            {{ busy() ? 'Saving…' : 'Save' }}
          </button>
        }
      </div>
    </form>
    @if (scheduling()) {
      <app-schedule-dialog
        [current]="post().publishAt ?? null"
        [author]="post().author | profileName"
        (chosen)="save($event ? { publishAt: $event } : { unschedule: true })"
        (closed)="scheduling.set(false)"
      />
    }
    @if (leaving()) {
      <app-confirm-dialog
        title="Discard your changes?"
        message="Your edit of this post isn't saved."
        confirmLabel="Discard changes"
        cancelLabel="Keep editing"
        (confirmed)="cancelled.emit()"
        (cancelled)="keepEditing()"
      />
    }
  `,
  styles: `
    .post-editor {
      margin-top: 0.4rem;
    }
    .post-editor-actions {
      display: flex;
      flex-wrap: wrap;
      justify-content: flex-end;
      gap: 0.5rem;
      margin-top: 0.5rem;
    }
  `,
})
export class PostEditor implements OnInit {
  private readonly limit = inject(APP_CONFIG).settings.shortPostCharacters;
  private readonly api = inject(Api);
  private readonly announcer = inject(Announcer);
  readonly post = input.required<Post>();
  readonly saved = output<Post>();
  readonly cancelled = output<void>();
  private readonly fields = viewChild.required(PostFields);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly leaving = signal(false);
  protected readonly scheduling = signal(false);
  protected readonly writing = new Writing();
  /** Until it is published, a new post is edited together with those after it. */
  protected readonly threads = computed(() => {
    const { status, replyToId, quote } = this.post();
    return status !== 'published' && !replyToId && !quote;
  });
  private before = '';
  // The surrounding list can refresh while this editor still contains the earlier text.
  private original!: Post;

  constructor() {
    afterNextRender(() => this.fields().focus());
  }

  ngOnInit(): void {
    this.original = this.post();
    this.writing.load(this.original);
    this.before = this.writing.snapshot();
  }

  canSave(): boolean {
    return !this.busy() && this.writing.complete(this.limit) && this.fields().ready();
  }

  async save(changes: Partial<Post> & { unschedule?: true } = {}): Promise<void> {
    this.scheduling.set(false);
    if (!this.canSave()) return;
    this.busy.set(true);
    this.error.set('');
    const { id, updatedAt, status } = this.original;
    const { thread, ...first } = this.writing.content();
    try {
      await this.fields().saveAltText();
      const post = await this.api.patch<Post>(`/posts/${id}`, {
        ...first,
        ...(status === 'published' ? {} : { thread }),
        ...changes,
        expectedUpdatedAt: updatedAt,
      });
      this.announcer.announce(
        status !== 'draft' ? 'Post updated.' : changes.status ? 'Posted.' : 'Draft saved.'
      );
      this.saved.emit(post);
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }

  /** Closes the editor, after asking when that would lose something. */
  cancel(): void {
    if (this.busy()) return;
    if (this.writing.snapshot() !== this.before) this.leaving.set(true);
    else this.cancelled.emit();
  }

  keepEditing(): void {
    this.leaving.set(false);
    this.fields().focus();
  }
}
