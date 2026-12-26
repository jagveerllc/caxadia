import { Component, OnInit, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { errorMessage } from '@jagveerllc/platform/http';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';
import { LoadMore, pagedList, type Page } from '@jagveerllc/platform/lists';
import { Announcer } from '@jagveerllc/platform/ui';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import { ProfileLinkPipe, ProfileNamePipe } from '@/core/profiles';
import { PictureLink } from '@/shared/components/picture-link';
import type { DraftComment } from '@/api/types';
import { Mentions } from './mentions';
import { PostDatePipe } from './post-date';
import { PostText } from './post-text';

/** What the people of a team say about a draft of it, and a box to say something. Goes with the draft once it is published. */
@Component({
  selector: 'app-draft-comments',
  imports: [
    LoadMore,
    Mentions,
    PictureLink,
    PostDatePipe,
    PostText,
    ProfileLinkPipe,
    ProfileNamePipe,
    RegionDatePipe,
    RouterLink,
  ],
  template: `
    <div class="section-heading"><h2>Comments</h2></div>
    <p class="muted small-text">
      Only people who can edit this draft see them. Publishing it deletes them.
    </p>
    @if (list.loading()) {
      <div class="loading-state" role="status">Loading comments…</div>
    }
    @if (list.error()) {
      <div class="banner error" role="alert">
        {{ list.error()
        }}<button type="button" class="quiet-button" (click)="list.load()">Try again</button>
      </div>
    }
    <ol #comments aria-label="Comments">
      @for (comment of list.items(); track comment.id) {
        <li>
          <app-picture-link [profile]="comment.author" />
          <div class="comment">
            <div class="post-byline">
              <a [routerLink]="comment.author | profileLink"
                ><strong>{{ comment.author | profileName }}</strong></a
              ><span class="post-date" [title]="comment.createdAt | regionDate: 'dateTime'"
                >· {{ comment.createdAt | postDate }}</span
              >
              @if (comment.canDelete) {
                <button
                  type="button"
                  class="quiet-button"
                  [disabled]="busy()"
                  (click)="remove(comment)"
                >
                  Delete<span class="sr-only"> your comment</span>
                </button>
              }
            </div>
            <p class="post-body"><app-post-text [text]="comment.body" /></p>
          </div>
        </li>
      }
    </ol>
    <app-load-more [list]="list" [within]="comments" label="Show more comments" [quiet]="true" />
    <form
      (submit)="$event.preventDefault(); add()"
      (keydown.control.enter)="$event.preventDefault(); add()"
      (keydown.meta.enter)="$event.preventDefault(); add()"
    >
      <div class="mention-field">
        <label class="sr-only" [for]="'comment-' + postId()">Your comment</label
        ><textarea
          #box
          class="textarea"
          rows="2"
          maxlength="1000"
          placeholder="Say what you think. Write @ to ask somebody."
          [id]="'comment-' + postId()"
          [value]="text()"
          [disabled]="busy()"
          (input)="text.set(box.value)"
        ></textarea>
        <app-mentions
          [field]="box"
          [text]="text()"
          [authorId]="session.profile()?.id"
          [teamId]="null"
          [draftId]="postId()"
        />
      </div>
      <button type="submit" class="btn btn-secondary" [disabled]="busy() || !text().trim()">
        Comment
      </button>
      @if (error()) {
        <p class="form-error" role="alert">{{ error() }}</p>
      }
    </form>
  `,
  styles: `
    :host {
      display: block;
      margin-bottom: 2rem;
    }
    ol {
      list-style: none;
      margin: 1rem 0;
      padding: 0;
    }
    li {
      display: flex;
      gap: 0.75rem;
      margin-bottom: 1rem;
    }
    .comment {
      flex: 1;
      min-width: 0;
    }
    .post-byline .quiet-button {
      margin-inline-start: auto;
    }
    textarea {
      width: 100%;
      margin-bottom: 0.5rem;
    }
  `,
})
export class DraftComments implements OnInit {
  readonly postId = input.required<string>();
  protected readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly announcer = inject(Announcer);
  protected readonly text = signal('');
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly list = pagedList<DraftComment>({
    fetch: (cursor) => this.api.get<Page<DraftComment>>(this.path(), { cursor }),
    noun: ['comment', 'comments'],
  });

  ngOnInit(): void {
    void this.list.load();
  }

  protected add(): Promise<void> {
    const body = this.text().trim();
    if (!body) return Promise.resolve();
    return this.act('Comment added.', async () => {
      const comment = await this.api.post<DraftComment>(this.path(), { body });
      this.text.set('');
      this.list.items.update((items) => [...items, comment]);
    });
  }

  protected remove(comment: DraftComment): Promise<void> {
    return this.act('Comment deleted.', async () => {
      await this.api.delete(`${this.path()}/${comment.id}`);
      this.list.replace(comment.id, null);
    });
  }

  private path(): string {
    return `/posts/${this.postId()}/comments`;
  }

  private async act(done: string, send: () => Promise<void>): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      await send();
      this.announcer.announce(done);
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
}
