import { Component, OnInit, inject, input, output, signal } from '@angular/core';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';
import { Api } from '@/core/api';
import { errorMessage } from '@jagveerllc/platform/http';
import { Dialog } from '@jagveerllc/platform/ui';
import type { Post, PostVersion } from '@/api/types';
import { PostText } from './post-text';
import { ProfileNamePipe } from '@/core/profiles';

/**
 * What "Edited" opens on a short post, its earlier versions (`GET
 * /api/posts/{id}/revisions`), newest first, for anyone who can read the post. Who saved each one
 * is shown only to its editors (the server leaves `actor` out for everyone else). Edits made
 * before history was kept have no versions.
 */
@Component({
  selector: 'app-edit-history',
  imports: [RegionDatePipe, Dialog, PostText, ProfileNamePipe],
  template: `
    <app-dialog heading="Edit history" (closed)="closed.emit()">
      <div class="dialog-body">
        @if (loading()) {
          <p class="muted small-text" role="status">Loading…</p>
        } @else if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        } @else if (!versions().length) {
          <p class="muted small-text">Earlier versions of this post weren’t kept.</p>
        } @else {
          <ol class="versions">
            @for (version of versions(); track version.number; let first = $first) {
              <li class="version">
                <p class="version-head">
                  <strong>{{ first ? 'Current version' : 'Version ' + version.number }}</strong>
                  <span>{{ version.createdAt | regionDate: 'dateTime' }}</span>
                  @if (version.actor; as actor) {
                    <span>by {{ actor | profileName }}</span>
                  }
                </p>
                @if (version.body) {
                  <p class="version-body">
                    <app-post-text [text]="version.body" [mentions]="post().mentions ?? []" />
                  </p>
                } @else {
                  <p class="muted small-text">No text.</p>
                }
                @if (version.imageCount) {
                  <p class="muted small-text">
                    {{ version.imageCount === 1 ? '1 image' : version.imageCount + ' images' }}
                  </p>
                }
              </li>
            }
          </ol>
        }
      </div>
    </app-dialog>
  `,
  styles: `
    .versions {
      list-style: none;
      margin: 0;
      padding: 0;
      display: grid;
      gap: 0.6rem;
    }
    .version {
      border: 1px solid var(--color-line);
      border-radius: 0.6rem;
      padding: 0.6rem 0.75rem;
    }
    .version-head {
      display: flex;
      flex-wrap: wrap;
      gap: 0.5rem;
      font-size: 0.75rem;
      color: var(--color-fg-2);
    }
    .version-body {
      margin-top: 0.35rem;
      white-space: pre-wrap;
      overflow-wrap: anywhere;
    }
  `,
})
export class EditHistory implements OnInit {
  private readonly api = inject(Api);
  readonly post = input.required<Post>();
  readonly closed = output<void>();
  readonly versions = signal<PostVersion[]>([]);
  readonly loading = signal(true);
  readonly error = signal('');

  async ngOnInit(): Promise<void> {
    try {
      const { items } = await this.api.get<{ items: PostVersion[] }>(
        `/posts/${this.post().id}/revisions`
      );
      this.versions.set(items);
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.loading.set(false);
    }
  }
}
