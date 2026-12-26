import { Component, DestroyRef, effect, inject, signal, untracked, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { APP_CONFIG } from '@/core/config';
import { FormsModule } from '@angular/forms';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import { errorMessage } from '@jagveerllc/platform/http';
import { onAccountChange } from '@/core/account-change';
import { WorkspaceService } from '@/core/workspaces';
import { LoadMore, pagedList } from '@jagveerllc/platform/lists';
import { SignInPrompt } from '@/features/auth/sign-in-prompt';
import { DraftComments, Mentions, PostCard } from '@/features/posts';
import { postingAsLabel, publishRefusal } from '@/features/posts/posting-as';
import { ScheduleDialog } from '@/features/posts/schedule-dialog';
import { AttachmentBuffer, MediaAttach } from '@/features/media';
import { MutedPost } from '@/features/tags/muted-post';
import { DeviceDrafts } from '@jagveerllc/platform/auth';
import { RegionDatePipe, formatDate } from '@jagveerllc/platform/i18n';
import { ConfirmDialogComponent, trackUnsavedChanges } from '@jagveerllc/platform/ui';
import { Icon } from '@/shared/components/icon';
import type {
  ArticleRevision,
  ArticleRevisionDetail,
  Audience,
  Feed,
  Media,
  Post,
  Workspace,
} from '@/api/types';
import { HttpErrorResponse } from '@angular/common/http';
import { editorState } from './editor-state';
import { ProfileNamePipe } from '@/core/profiles';

/** What the editor keeps in this browser while there are unsaved changes. */
interface UnsavedArticle {
  title: string;
  body: string;
  audience: Audience;
}

@Component({
  selector: 'app-articles-page',
  imports: [RouterLink, MutedPost, PostCard, Icon, LoadMore],
  template: ` <div class="reading-column">
    <div class="page-heading">
      <div>
        <h1>Articles</h1>
      </div>
      <div class="page-actions">
        <a class="btn btn-secondary" routerLink="/drafts">Drafts</a
        ><a class="btn btn-primary" routerLink="/articles/new"
          ><app-icon name="plus" />Write an article</a
        >
      </div>
    </div>
    @if (loading() && !posts().length) {
      <div class="loading-state" role="status">Loading articles…</div>
    }
    @if (error()) {
      <div class="banner error" role="alert">
        {{ error() }}<button type="button" class="quiet-button" (click)="load()">Try again</button>
      </div>
    }
    @for (post of posts(); track post.id) {
      <app-muted-post [post]="post">
        <app-post-card [post]="post" (changed)="update(post.id, $event)" />
      </app-muted-post>
    }
    <app-load-more [list]="list" />
    @if (!loading() && !error() && !posts().length) {
      <div class="empty-state">
        <div class="empty-orbit"><app-icon name="article" /></div>
        <h2>No published articles yet</h2>
        <p>Articles appear here once they’re published.</p>
        <a class="btn btn-secondary" routerLink="/articles/new"
          >Start writing <app-icon name="arrow"
        /></a>
      </div>
    }
  </div>`,
})
export class ArticlesPage {
  private readonly api = inject(Api);
  readonly list = pagedList<Post>({
    fetch: (cursor) => this.api.get<Feed>('/feed', { feed: 'discover', kind: 'article', cursor }),
    noun: ['article', 'articles'],
  });
  readonly posts = this.list.items;
  readonly loading = this.list.loading;
  readonly error = this.list.error;
  constructor() {
    void this.load();
  }
  async load(): Promise<void> {
    await this.list.load();
  }
  update(id: string, post: Post | null): void {
    this.list.replace(id, post);
  }
}

@Component({
  selector: 'app-article-editor-page',
  imports: [
    FormsModule,
    RouterLink,
    RegionDatePipe,
    Icon,
    ConfirmDialogComponent,
    DraftComments,
    MediaAttach,
    Mentions,
    ScheduleDialog,
    SignInPrompt,
    ProfileNamePipe,
  ],
  host: { '(window:pagehide)': 'keepCopy()' },
  template: ` <div class="editor-column">
    <div class="page-heading">
      <div>
        <a class="back-link" routerLink="/articles"><app-icon name="back" />Articles</a>
        <h1>{{ id() ? 'Edit article' : 'New article' }}</h1>
      </div>
      <div class="editor-actions">
        <button
          type="button"
          class="btn btn-secondary"
          [disabled]="busy() || !canSave()"
          (click)="save(false)"
        >
          {{
            busy()
              ? 'Saving…'
              : published()
                ? 'Unpublish to draft'
                : waiting()
                  ? 'Save'
                  : 'Save draft'
          }}
        </button>
        @if (!published()) {
          <button
            type="button"
            class="btn btn-secondary"
            aria-haspopup="dialog"
            [disabled]="busy() || !canSave()"
            (click)="scheduling.set(true)"
          >
            Schedule
          </button>
        }
        <button
          type="button"
          class="btn btn-primary"
          [disabled]="busy() || !canSave()"
          (click)="save(true)"
        >
          {{ published() ? 'Publish changes' : 'Publish' }}<app-icon name="arrow" />
        </button>
      </div>
    </div>
    @if (error()) {
      <div class="banner error" role="alert">{{ error() }}</div>
    }
    @if (message()) {
      <div class="banner" role="status">{{ message() }}</div>
    }
    @if (recovery(); as copy) {
      <div class="banner recovery-banner" role="status">
        <span
          >Changes you made {{ copy.savedAt | regionDate: 'monthDayTime' }} weren’t saved. This
          browser kept a copy.</span
        ><button type="button" class="quiet-button" (click)="restoreRecovery()">Restore them</button
        ><button type="button" class="quiet-button" (click)="discardRecovery()">Discard</button>
      </div>
    }
    @if (loading()) {
      <div class="loading-state" role="status">Opening editor…</div>
    } @else if (!session.me()) {
      <app-sign-in-prompt class="empty-state">
        <h2>Sign in to write.</h2>
        <p>Your articles and drafts belong to your workspace.</p>
      </app-sign-in-prompt>
    } @else if (ready()) {
      <div class="editor-meta">
        <span
          >Publishing as <strong>{{ identity() }}</strong></span
        ><label for="article-audience">Audience</label
        ><select
          id="article-audience"
          class="select w-auto text-xs"
          [(ngModel)]="audience"
          [disabled]="audienceLocked() || busy()"
        >
          <option value="instance">
            {{ config.settings.visibility === 'private' ? 'Entire network' : 'Everyone' }}
          </option>
          @if (workspace()?.kind === 'Team') {
            <option value="team">Team only</option>
          }
        </select>
        <div class="editor-view" role="group" aria-label="Editor view">
          <button
            type="button"
            [class.active]="view() === 'write'"
            [attr.aria-pressed]="view() === 'write'"
            (click)="setView('write')"
          >
            Write</button
          ><button
            type="button"
            [class.active]="view() === 'split'"
            [attr.aria-pressed]="view() === 'split'"
            (click)="setView('split')"
            class="split-toggle"
          >
            Side by side</button
          ><button
            type="button"
            [class.active]="view() === 'preview'"
            [attr.aria-pressed]="view() === 'preview'"
            (click)="setView('preview')"
          >
            Preview
          </button>
        </div>
        @if (id()) {
          <button
            type="button"
            class="quiet-button history-toggle"
            [attr.aria-expanded]="historyOpen()"
            (click)="toggleHistory()"
          >
            History
          </button>
        }
      </div>
      @if (refusal(); as reason) {
        <div class="banner">{{ reason }}</div>
      }
      @if (!published() && publishAt(); as when) {
        <div class="banner schedule-banner" role="status">
          <span>Scheduled to publish {{ when | regionDate: 'dateTime' }}.</span
          ><button type="button" class="quiet-button" [disabled]="busy()" (click)="unschedule()">
            Cancel schedule
          </button>
        </div>
      }
      @if (!published() && scheduleProblem(); as problem) {
        <div class="banner error" role="status">{{ problem }}</div>
      }
      @if (historyOpen()) {
        <section class="revisions-panel" aria-labelledby="revisions-heading">
          <div class="revisions-head">
            <h2 id="revisions-heading">History</h2>
            <span class="muted small-text">Every saved change, newest first.</span>
          </div>
          @if (historyError()) {
            <div class="banner error" role="alert">{{ historyError() }}</div>
          }
          @if (historyLoading() && !revisions().length) {
            <div class="loading-state" role="status">Loading history…</div>
          }
          <ol class="revision-list">
            @for (revision of revisions(); track revision.number) {
              <li>
                <button
                  type="button"
                  [class.active]="selected()?.number === revision.number"
                  [attr.aria-pressed]="selected()?.number === revision.number"
                  (click)="showRevision(revision.number)"
                >
                  <strong>Version {{ revision.number }}</strong>
                  <span>{{ revision.createdAt | regionDate: 'dateTime' }}</span>
                  <span>{{ revision.actor ? (revision.actor | profileName) : 'Someone' }}</span>
                  @if (revision.published) {
                    <span class="revision-live">Published</span>
                  }
                </button>
              </li>
            }
          </ol>
          @if (selected(); as revision) {
            <div class="revision-view">
              <div class="revision-view-head">
                <h3>{{ revision.title }}</h3>
                <button
                  type="button"
                  class="btn btn-secondary"
                  [disabled]="busy()"
                  (click)="confirmingRestore.set(true)"
                >
                  Restore this version
                </button>
              </div>
              <div class="article-prose article-html" [innerHTML]="revision.html"></div>
            </div>
          }
        </section>
      }
      <div class="editor-panes" [class.split]="view() === 'split'">
        @if (view() !== 'preview') {
          <div class="article-editor">
            @if (published()) {
              <p class="editor-publish-note">
                Changes replace the published article when you publish. Unpublish to draft removes
                it from the feed until you publish again.
              </p>
            }
            <label class="sr-only" for="article-title">Article title</label
            ><input
              id="article-title"
              class="title-input"
              [(ngModel)]="title"
              (input)="changed()"
              [disabled]="busy()"
              placeholder="Article title"
              maxlength="200"
            />
            <div class="mention-field">
              <label class="sr-only" for="article-body">Article content</label
              ><textarea
                #articleBody
                id="article-body"
                class="body-input"
                [(ngModel)]="body"
                (input)="changed()"
                [disabled]="busy()"
                placeholder="Write your article…"
                rows="20"
                maxlength="100000"
              ></textarea>
              <app-mentions
                [field]="articleBody"
                [text]="body"
                [authorId]="writtenBy()"
                [teamId]="readBy()"
              />
            </div>
            <div class="editor-hint">
              <span
                >Markdown: # headings · &gt; quotes · - lists · | tables | · fenced code
                blocks</span
              ><span>{{ wordCount() }} words</span>
            </div>
          </div>
        }
        @if (view() !== 'write') {
          <article class="article-reader article-preview-pane" aria-label="Preview">
            <span class="eyebrow">Preview · as readers will see it</span>
            <h1 class="article-title">{{ title || 'Untitled article' }}</h1>
            @if (previewError()) {
              <div class="banner error" role="alert">{{ previewError() }}</div>
            }
            @if (body.trim()) {
              <div class="article-prose article-html" [innerHTML]="previewHtml()"></div>
            } @else {
              <p class="muted">Your story will appear here.</p>
            }
          </article>
        }
      </div>
      <!-- Here in every view: whoever publishes from the preview takes the images along -->
      <section class="article-images" aria-labelledby="article-images-title">
        <div class="section-heading">
          <h2 id="article-images-title">Images</h2>
          <button
            type="button"
            class="btn btn-secondary"
            [disabled]="busy() || attach.full()"
            (click)="attach.choose()"
          >
            <app-icon name="image" />Add images
          </button>
        </div>
        <p class="muted small-text">
          The first is the article’s cover. The others follow its text.
        </p>
        <app-media-attach #attach [buffer]="images" [disabled]="busy()" />
      </section>
      @if (hasComments()) {
        <app-draft-comments [postId]="id()!" />
      }
    }
    @if (scheduling() && !published()) {
      <app-schedule-dialog
        [current]="publishAt()"
        [author]="identity()"
        (chosen)="schedule($event)"
        (closed)="scheduling.set(false)"
      />
    }
    @if (pendingSave(); as action) {
      <app-confirm-dialog
        [title]="action.title"
        [message]="action.message"
        [confirmLabel]="action.confirmLabel"
        cancelLabel="Keep editing"
        [destructive]="action.unpublish"
        (confirmed)="confirmSave()"
        (cancelled)="pendingSave.set(null)"
      />
    }
    @if (confirmingRestore() && selected(); as revision) {
      <app-confirm-dialog
        [title]="'Restore version ' + revision.number + '?'"
        [message]="restoreMessage()"
        confirmLabel="Restore"
        cancelLabel="Keep the current version"
        [destructive]="false"
        [busy]="busy()"
        (confirmed)="restore()"
        (cancelled)="confirmingRestore.set(false)"
      />
    }
  </div>`,
  styles: `
    .recovery-banner,
    .schedule-banner {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 0.75rem;
    }
  `,
})
export class ArticleEditorPage {
  readonly config = inject(APP_CONFIG);
  readonly session = inject(Session);
  private readonly workspaces = inject(WorkspaceService);
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  readonly id = signal<string | null>(null);
  readonly published = signal(false);
  /** An agent wrote it, and a person has to publish it. Saving changes nothing about that. */
  readonly waiting = signal(false);
  readonly audienceLocked = signal(false);
  /** It is a team's draft. */
  readonly hasComments = signal(false);
  readonly pendingSave = signal<{
    publish: boolean;
    publishAt?: string;
    unpublish: boolean;
    title: string;
    message: string;
    confirmLabel: string;
  } | null>(null);
  private version = '';
  private savedAudience: Audience = 'instance';
  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly message = signal('');
  /** Write, Preview, or both side by side; the preview is the server's renderer, as readers see it. */
  readonly view = signal<'write' | 'preview' | 'split'>('write');
  readonly previewHtml = signal('');
  readonly previewError = signal('');
  readonly historyOpen = signal(false);
  readonly historyLoading = signal(false);
  readonly historyError = signal('');
  readonly revisions = signal<ArticleRevision[]>([]);
  readonly selected = signal<ArticleRevisionDetail | null>(null);
  readonly confirmingRestore = signal(false);
  /** When this draft is scheduled to publish, and why its last schedule failed. */
  readonly publishAt = signal<string | null>(null);
  readonly scheduleProblem = signal<string | null>(null);
  readonly scheduling = signal(false);
  readonly timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone;
  /** Unsaved changes this browser kept from an earlier visit, offered back. */
  readonly recovery = signal<(UnsavedArticle & { savedAt: Date }) | null>(null);
  private readonly drafts = inject(DeviceDrafts);
  private draftName = '';
  private recoveryTimer: ReturnType<typeof setTimeout> | undefined;
  private previewTimer: ReturnType<typeof setTimeout> | undefined;
  private previewRevision = 0;
  private selectionRequest = 0;
  /** The body the preview shows, so an unchanged body isn't rendered again. */
  private previewed: string | null = null;
  readonly ready = signal(false);
  /** The content as last loaded or saved, to tell whether there are unsaved changes. */
  private saved = '';
  /** What the first save said: it moves from the new article's address to the draft's, a new editor. */
  private carried: string;
  /** What was written in the composer, to go on with here. */
  private started: string;
  private revision = 0;
  private readonly destroyRef = inject(DestroyRef);
  title = '';
  body = '';
  audience: Audience = 'instance';
  /** Its images, the cover first. */
  protected readonly images = new AttachmentBuffer();
  private readonly attach = viewChild(MediaAttach);
  private savedImages = '';
  private authorId = '';
  private ownerWorkspaceId = '';
  private key = crypto.randomUUID();
  private fingerprint = '';
  constructor() {
    const state = this.router.currentNavigation()?.extras.state;
    this.carried = state?.['message'] ?? '';
    this.started = state?.['body'] ?? '';
    this.destroyRef.onDestroy(() => {
      this.revision++;
      this.previewRevision++;
      clearTimeout(this.previewTimer);
      this.leaveCopy();
      this.images.clear();
    });
    trackUnsavedChanges({
      dirty: () => this.dirty(),
      message: 'This article has changes you haven’t saved.',
    });
    onAccountChange(() => this.endEditing());
    effect(() => {
      if (this.ready() && this.workspaces.status() === 'ready' && !this.workspace()?.canPublish)
        untracked(() => this.endEditing());
    });
    this.route.paramMap
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe((params) => void this.load(params.get('id')));
  }
  private endEditing(): void {
    this.reset(null);
    this.loading.set(false);
    if (this.session.me())
      this.error.set('Editing access changed. Reopen the article to check your access.');
  }
  private reset(id: string | null): void {
    this.leaveCopy();
    this.revision++;
    this.ready.set(false);
    this.busy.set(false);
    this.id.set(id);
    this.error.set('');
    this.message.set('');
    this.view.set('write');
    this.resetPreview();
    this.historyOpen.set(false);
    this.revisions.set([]);
    this.selected.set(null);
    this.historyError.set('');
    this.confirmingRestore.set(false);
    this.publishAt.set(null);
    this.scheduleProblem.set(null);
    this.scheduling.set(false);
    this.recovery.set(null);
    this.draftName = '';
    this.title = '';
    this.body = '';
    this.audience = 'instance';
    this.authorId = '';
    this.ownerWorkspaceId = '';
    this.published.set(false);
    this.waiting.set(false);
    this.audienceLocked.set(false);
    this.hasComments.set(false);
    this.pendingSave.set(null);
    this.version = '';
    this.savedAudience = 'instance';
    this.fingerprint = '';
    this.key = crypto.randomUUID();
    this.saved = this.snapshot();
    this.loadImages([]);
  }
  private loadImages(images: readonly Media[]): void {
    this.images.load(images);
    this.savedImages = this.imageSnapshot();
  }
  async load(id: string | null): Promise<void> {
    this.reset(id);
    const revision = this.revision;
    this.loading.set(true);
    try {
      await this.session.init();
      if (revision !== this.revision || !this.session.me()) return;
      await this.workspaces.ensureLoaded();
      if (revision !== this.revision) return;
      if (id) {
        const { post } = await this.api.get<{ post: Post }>(`/posts/${id}`);
        if (revision !== this.revision) return;
        if (!post.canEdit || post.kind !== 'article') {
          this.error.set('You can’t edit this article.');
          return;
        }
        this.applyPost(post);
        // An article keeps its author: editing it publishes as the workspace that owns it.
        const owner = this.workspaces.byId(post.workspaceId);
        if (owner) this.workspaces.select(owner.slug);
      } else {
        const home = this.workspaces.homeSlug();
        if (!this.workspaces.current() && home) this.workspaces.select(home);
        const workspace = this.workspaces.current();
        if (!workspace) {
          this.error.set('Choose a workspace before writing an article.');
          return;
        }
        this.authorId = workspace.externalId;
        this.ownerWorkspaceId = workspace.id;
      }
      this.saved = this.snapshot();
      this.ready.set(true);
      this.message.set(this.carried);
      this.carried = '';
      this.offerRecovery();
      if (this.started && !id) {
        this.body = this.started;
        this.started = '';
        this.changed();
      }
    } catch (e) {
      if (revision === this.revision) this.error.set(errorMessage(e));
    } finally {
      if (revision === this.revision) this.loading.set(false);
    }
  }
  private applyPost(post: Post, preserveChanges = false): void {
    const state = editorState(post);
    const keepText = preserveChanges && this.textDirty();
    const keepImages = preserveChanges && this.imagesDirty();
    const keepAudience =
      preserveChanges && !state.audienceLocked && this.audience !== this.savedAudience;
    this.id.set(post.id);
    this.authorId = post.author.id;
    this.ownerWorkspaceId = post.workspaceId;
    this.version = state.version;
    this.savedAudience = state.audience;
    this.audienceLocked.set(state.audienceLocked);
    this.hasComments.set(post.commentCount !== undefined);
    this.published.set(state.published);
    this.waiting.set(state.waiting);
    this.publishAt.set(state.publishAt);
    this.scheduleProblem.set(state.scheduleProblem);
    this.scheduling.set(false);
    this.pendingSave.set(null);
    if (!keepAudience) this.audience = state.audience;
    if (!keepText) {
      this.title = state.title;
      this.body = state.body;
      if (this.view() !== 'write') this.schedulePreview(0);
    }
    this.saved = JSON.stringify([state.title, state.body, state.audience]);
    if (!keepImages) this.loadImages(state.images);
  }

  private async saveError(error: unknown, revision: number): Promise<void> {
    if (revision !== this.revision) return;
    this.error.set(errorMessage(error));
    const id = this.id();
    if (!id || !(error instanceof HttpErrorResponse) || error.status !== 409) return;
    try {
      const { post } = await this.api.get<{ post: Post }>(`/posts/${id}`);
      if (revision !== this.revision) return;
      if (!post.canEdit || post.kind !== 'article') return;
      this.applyPost(post, true);
      this.error.set(
        (this.published() ? 'This article is already published.' : 'This draft changed.') +
          (this.dirty()
            ? ' Your edits are still here. Review the latest version in History before saving.'
            : ' The latest version is shown.')
      );
    } catch (e) {
      if (revision === this.revision) this.error.set(errorMessage(e));
    }
  }

  setView(view: 'write' | 'preview' | 'split'): void {
    this.view.set(view);
    if (view !== 'write') this.schedulePreview(0);
  }
  /** Typing re-renders the preview (when it shows) and keeps a recovery copy, after a pause. */
  changed(): void {
    // A late response must not replace a preview the author just returned to, even if
    // that body was already rendered and no new request will be made.
    this.previewRevision++;
    this.previewError.set('');
    if (this.view() !== 'write') this.schedulePreview(400);
    clearTimeout(this.recoveryTimer);
    this.recoveryTimer = setTimeout(() => this.keepCopy(), 1000);
  }
  restoreRecovery(): void {
    const copy = this.recovery();
    if (!copy) return;
    this.title = copy.title;
    this.body = copy.body;
    if (!this.audienceLocked() && (copy.audience !== 'team' || this.workspace()?.kind === 'Team'))
      this.audience = copy.audience;
    this.recovery.set(null);
    this.changed();
  }
  discardRecovery(): void {
    this.recovery.set(null);
    this.keepCopy();
  }
  private offerRecovery(): void {
    this.draftName = `article.${this.id() ?? `new.${this.ownerWorkspaceId}`}`;
    const copy = this.drafts.read<UnsavedArticle>(this.draftName);
    if (!copy) return;
    const { title, body, audience } = copy.value;
    if (JSON.stringify([title, body, audience]) === this.saved) this.forgetCopy();
    else this.recovery.set({ title, body, audience, savedAt: copy.savedAt });
  }
  /**
   * Stores the unsaved changes, or forgets the copy once there are none. A copy still on offer
   * stays until the person restores or discards it (typing replaces it with the newer work).
   */
  protected keepCopy(): void {
    clearTimeout(this.recoveryTimer);
    if (!this.draftName) return;
    if (this.textDirty()) {
      const { title, body, audience } = this;
      this.drafts.write(this.draftName, { title, body, audience } satisfies UnsavedArticle);
    } else if (!this.recovery()) this.drafts.remove(this.draftName);
  }
  /** The person saved or chose to discard their changes: no copy is kept or offered. */
  private forgetCopy(): void {
    clearTimeout(this.recoveryTimer);
    this.recovery.set(null);
    if (this.draftName) this.drafts.remove(this.draftName);
  }
  /** Another article or page takes this one's place: whoever had unsaved changes chose to lose them. */
  private leaveCopy(): void {
    clearTimeout(this.recoveryTimer);
    if (this.dirty()) this.forgetCopy();
  }
  /** Saves the draft and has the server publish it at that time, or at none. */
  async schedule(publishAt: string | null): Promise<void> {
    this.scheduling.set(false);
    await (publishAt ? this.save(false, publishAt) : this.unschedule());
  }
  /** Keeps the draft as it is, unscheduled; unsaved changes stay in the editor. */
  async unschedule(): Promise<void> {
    const id = this.id(),
      revision = this.revision;
    if (!id || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.message.set('');
    try {
      const post = await this.api.patch<Post>(`/posts/${id}`, {
        unschedule: true,
        expectedUpdatedAt: this.version,
      });
      if (revision !== this.revision) return;
      this.applyPost(post, true);
      if (this.published()) this.error.set('This article is already published.');
      else if (this.publishAt()) this.error.set('The article is still scheduled.');
      else this.message.set('Schedule cancelled. The article stays a draft.');
    } catch (e) {
      await this.saveError(e, revision);
    } finally {
      if (revision === this.revision) this.busy.set(false);
    }
  }
  private schedulePreview(delay: number): void {
    clearTimeout(this.previewTimer);
    this.previewTimer = setTimeout(() => void this.renderPreview(), delay);
  }
  private resetPreview(): void {
    clearTimeout(this.previewTimer);
    this.previewRevision++;
    this.previewed = null;
    this.previewHtml.set('');
    this.previewError.set('');
  }
  async renderPreview(): Promise<void> {
    const body = this.body;
    if (!body.trim() || body === this.previewed) return;
    const revision = ++this.previewRevision;
    try {
      const { html } = await this.api.post<{ html: string }>('/articles/preview', {
        title: this.title,
        body,
      });
      if (revision !== this.previewRevision || this.body !== body) return;
      this.previewed = body;
      this.previewHtml.set(html);
      this.previewError.set('');
    } catch (e) {
      if (revision === this.previewRevision && this.body === body)
        this.previewError.set(errorMessage(e));
    }
  }
  async toggleHistory(): Promise<void> {
    if (this.historyOpen()) {
      this.historyOpen.set(false);
      this.selectionRequest++;
      return;
    }
    this.historyOpen.set(true);
    await this.loadHistory();
  }
  async loadHistory(): Promise<void> {
    const id = this.id(),
      revision = this.revision;
    if (!id) return;
    this.historyLoading.set(true);
    this.historyError.set('');
    try {
      const { items } = await this.api.get<{ items: ArticleRevision[] }>(`/posts/${id}/revisions`);
      if (revision === this.revision) this.revisions.set(items);
    } catch (e) {
      if (revision === this.revision) this.historyError.set(errorMessage(e));
    } finally {
      if (revision === this.revision) this.historyLoading.set(false);
    }
  }
  async showRevision(number: number): Promise<void> {
    const id = this.id(),
      revision = this.revision;
    if (!id || this.busy() || this.confirmingRestore()) return;
    const request = ++this.selectionRequest;
    this.selected.set(null);
    this.historyError.set('');
    try {
      const detail = await this.api.get<ArticleRevisionDetail>(`/posts/${id}/revisions/${number}`);
      if (revision === this.revision && request === this.selectionRequest)
        this.selected.set(detail);
    } catch (e) {
      if (revision === this.revision && request === this.selectionRequest)
        this.historyError.set(errorMessage(e));
    }
  }
  restoreMessage(): string {
    const parts = [
      this.published()
        ? "Its title and text replace the published article's at once."
        : "Its title and text replace the draft's.",
    ];
    if (this.dirty()) parts.push('Your unsaved changes are discarded.');
    parts.push('The current version stays in the history.');
    return parts.join(' ');
  }
  /** Puts the selected revision back (a new revision; live at once if the article is published). */
  async restore(): Promise<void> {
    const id = this.id(),
      selected = this.selected(),
      revision = this.revision;
    if (!id || !selected || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.message.set('');
    try {
      const post = await this.api.post<Post>(
        `/posts/${id}/revisions/${selected.number}/restore?expectedUpdatedAt=${encodeURIComponent(this.version)}`
      );
      if (revision !== this.revision) return;
      this.applyPost(post);
      this.forgetCopy();
      this.confirmingRestore.set(false);
      this.selected.set(null);
      this.message.set(
        `Version ${selected.number} restored${post.status === 'published' ? ' and published' : ''}.`
      );
      await this.loadHistory();
    } catch (e) {
      if (revision === this.revision) {
        this.confirmingRestore.set(false);
        await this.saveError(e, revision);
      }
    } finally {
      if (revision === this.revision) this.busy.set(false);
    }
  }
  /** Who the article is from, as the composer says it. */
  identity(): string {
    const workspace = this.workspace();
    const me = this.session.me();
    return workspace && me ? postingAsLabel(workspace, me.profile) : '';
  }
  /** Why it can't be published here, if so. */
  refusal(): string | null {
    const me = this.session.me();
    return me && publishRefusal(this.workspace(), me);
  }
  workspace(): Workspace | null {
    return this.ownerWorkspaceId
      ? this.workspaces.byId(this.ownerWorkspaceId)
      : this.workspaces.current();
  }
  /** Changes since the article was opened or last saved. */
  dirty(): boolean {
    return this.textDirty() || this.imagesDirty();
  }
  private textDirty(): boolean {
    return this.ready() && this.snapshot() !== this.saved;
  }
  private imagesDirty(): boolean {
    return this.ready() && this.imageSnapshot() !== this.savedImages;
  }
  /** The images, in their order, with what describes them. */
  private imageSnapshot(): string {
    return JSON.stringify(
      this.images.items().map((item) => [item.media?.id ?? item.key, item.altText.trim()])
    );
  }
  private snapshot(): string {
    return JSON.stringify([this.title, this.body, this.audience]);
  }
  canSave(): boolean {
    return (
      this.ready() &&
      !!this.session.me() &&
      !!this.title.trim() &&
      !!this.body.trim() &&
      !!this.workspace()?.canPublish &&
      !this.loading() &&
      this.attach()?.ready() !== false
    );
  }
  wordCount(): number {
    return this.body.trim() ? this.body.trim().split(/\s+/).length : 0;
  }
  /** Saves the draft or publishes it; `publishAt` saves it as a scheduled draft. */
  async save(publish: boolean, publishAt?: string): Promise<void> {
    if (!this.canSave() || this.busy()) return;
    const unpublish = this.published() && !publish;
    if (unpublish || (this.savedAudience === 'team' && this.audience === 'instance')) {
      this.pendingSave.set({
        publish,
        publishAt,
        unpublish,
        ...this.savePrompt(publish, publishAt, unpublish),
      });
      return;
    }
    await this.write(publish, publishAt);
  }
  private savePrompt(publish: boolean, publishAt: string | undefined, unpublish: boolean) {
    if (unpublish)
      return {
        title: 'Unpublish this article?',
        message: 'This removes the article from readers’ feeds and saves your changes as a draft.',
        confirmLabel: 'Unpublish',
      };
    const isPublic = this.config.settings.visibility === 'public';
    const readers = isPublic
      ? 'Anyone, including people who are signed out,'
      : 'Everyone on this network';
    const locked = 'The audience cannot change after publication.';
    if (publish)
      return {
        title: 'Publish beyond the team now?',
        message: `${readers} will be able to read this article immediately. ${locked}`,
        confirmLabel: isPublic ? 'Publish publicly' : 'Publish to entire network',
      };
    // Saving a scheduled draft preserves its existing publication time on the server.
    const scheduled = publishAt ?? this.publishAt();
    if (scheduled) {
      const date = formatDate(scheduled, 'longDate');
      const time = formatDate(scheduled, 'time');
      return {
        title: isPublic ? 'Schedule public release?' : 'Schedule for the entire network?',
        message: `This draft will publish on ${date} at ${time} (${this.timeZone}). ${readers} will be able to read it then. ${locked}`,
        confirmLabel: publishAt ? `Schedule for ${time}` : 'Save and keep schedule',
      };
    }
    return {
      title: 'Change the draft audience?',
      message: `This saves a draft without publishing it. ${readers} will be able to read it when published. ${locked}`,
      confirmLabel: 'Save draft',
    };
  }

  /** Whose article this is: a new one is the current workspace's. */
  writtenBy(): string {
    return this.authorId || this.workspaces.current()?.externalId || '';
  }
  /** The team whose members alone will read it; null for everyone. */
  readBy(): string | null {
    const team = this.workspaces.workspaces().find((w) => w.externalId === this.writtenBy());
    return this.audience === 'team' ? (team?.id ?? null) : null;
  }

  async confirmSave(): Promise<void> {
    const action = this.pendingSave();
    if (!action || this.busy() || !this.canSave()) return;
    this.pendingSave.set(null);
    await this.write(action.publish, action.publishAt);
  }
  private async write(publish: boolean, publishAt?: string): Promise<void> {
    const revision = this.revision;
    this.busy.set(true);
    this.error.set('');
    this.message.set('');
    try {
      await this.attach()?.saveAltText();
      if (revision !== this.revision) return;
      const content = {
        body: this.body,
        title: this.title,
        audience: this.audience,
        ...(this.imagesDirty() ? { mediaIds: this.images.ids() } : {}),
        status: publish ? 'published' : this.waiting() && !publishAt ? undefined : 'draft',
        ...(publishAt ? { publishAt } : {}),
      };
      const authorId = this.writtenBy();
      const fingerprint = JSON.stringify([content, authorId]);
      if (fingerprint !== this.fingerprint) {
        this.fingerprint = fingerprint;
        this.key = crypto.randomUUID();
      }
      const post = this.id()
        ? await this.api.patch<Post>(`/posts/${this.id()}`, {
            ...content,
            expectedUpdatedAt: this.version,
          })
        : await this.api.post<Post>('/posts', { ...content, kind: 'article', authorId }, this.key);
      if (revision !== this.revision) return;
      this.applyPost(post);
      this.key = crypto.randomUUID();
      this.forgetCopy();
      if (this.published()) await this.router.navigate(['/articles', post.id]);
      else {
        const message = post.publishAt
          ? `Saved and scheduled for ${formatDate(post.publishAt, 'dateTime')}.`
          : this.waiting()
            ? 'Saved. It still waits for approval.'
            : 'Draft saved.';
        this.message.set(message);
        await this.router.navigate(['/articles', post.id, 'edit'], {
          replaceUrl: true,
          state: { message },
        });
      }
    } catch (e) {
      await this.saveError(e, revision);
    } finally {
      if (revision === this.revision) this.busy.set(false);
    }
  }
}
