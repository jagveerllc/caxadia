import {
  Component,
  DestroyRef,
  ElementRef,
  computed,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { ActionDisclosureDirective } from '@/shared/directives/action-disclosure.directive';
import { Icon } from '@/shared/components/icon';
import { HiddenNotice, ReportDialogComponent } from '@jagveerllc/platform/accounts';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';
import { Announcer, ToastService } from '@jagveerllc/platform/ui';
import { Api } from '@/core/api';
import { PageFields } from '@/core/page-fields';
import { Session } from '@/core/session';
import { WorkspaceService } from '@/core/workspaces';
import { errorMessage } from '@jagveerllc/platform/http';
import { MediaGrid } from '@/features/media';
import type { Post } from '@/api/types';
import { CountRead } from './count-read';
import { EditHistory } from './edit-history';
import { EventCard } from './event-card';
import { InteractionSettings } from './interaction-settings';
import { LinkCard } from './link-card';
import { PollCard } from './poll-card';
import { PostDatePipe } from './post-date';
import { PostDrafts } from './post-drafts';
import { PostEditor } from './post-editor';
import { PostLinks } from './post-link';
import { focusPost } from './post-steps';
import { PostText } from './post-text';
import { ProfileLabel } from './profile-label';
import { QuoteEmbed } from './quote-embed';
import { QuoteBox, QuoteButton } from './quoting';
import { Reactions, type Reaction } from './reactions';
import { ProfileHandlePipe, ProfileLinkPipe, ProfileNamePipe } from '@/core/profiles';
import { PictureLink } from '@/shared/components/picture-link';

@Component({
  selector: 'app-post-card',
  imports: [
    ActionDisclosureDirective,
    CountRead,
    RouterLink,
    Icon,
    ProfileLabel,
    RegionDatePipe,
    PostDatePipe,
    PostText,
    QuoteEmbed,
    QuoteBox,
    QuoteButton,
    PictureLink,
    ProfileHandlePipe,
    ProfileLinkPipe,
    ProfileNamePipe,
    MediaGrid,
    HiddenNotice,
    LinkCard,
    PollCard,
    EventCard,
    ReportDialogComponent,
    PostEditor,
    InteractionSettings,
    EditHistory,
  ],
  template: `
    @if (post().repostedBy; as reposter) {
      <p class="repost-header">
        <app-icon name="repost" /><a [routerLink]="reposter | profileLink">{{
          reposter | profileName
        }}</a>
        reposted
      </p>
    }
    <!-- An article is read on its own page. -->
    <article
      class="post-card"
      [class.article-card]="post().kind === 'article'"
      [appCountRead]="post().kind === 'article' ? null : post()"
    >
      <app-picture-link [profile]="post().author" size="size-10 max-md:size-8" />
      <div class="post-content">
        <div class="post-byline">
          <a [routerLink]="post().author | profileLink"
            ><app-profile-label [profile]="post().author"
          /></a>
          @if (post().author | profileHandle; as handle) {
            <span class="post-handle">{{ handle }}</span>
          }
          <a
            class="post-date"
            [routerLink]="[post().kind === 'article' ? '/articles' : '/posts', post().id]"
            [title]="post().createdAt | regionDate: 'dateTime'"
            >· {{ post().createdAt | postDate }}</a
          >
          @if (post().editedAt; as editedAt) {
            @if (post().kind === 'article') {
              <span
                class="post-date post-edited"
                [title]="'Edited ' + (editedAt | regionDate: 'dateTime')"
                >· Edited</span
              >
            } @else {
              <!-- A short post's earlier versions, for everyone who can read it -->
              <button
                type="button"
                class="post-date post-edited history-button"
                [title]="'Edited ' + (editedAt | regionDate: 'dateTime') + '. Show edit history.'"
                aria-haspopup="dialog"
                (click)="historyOpen.set(true)"
              >
                <span aria-hidden="true">· </span>Edited
              </button>
            }
          }
          @if (post().canDelete || shareable()) {
            <details appActionDisclosure class="post-menu" #actions>
              <summary aria-label="Post actions"><app-icon name="more" /></summary>
              <div class="menu-panel">
                @if (shareable()) {
                  <button type="button" (click)="copyLink()">Copy link</button>
                }
                @if (post().canEdit) {
                  @if (post().kind === 'article') {
                    <a [routerLink]="['/articles', post().id, 'edit']">Edit article</a>
                  } @else if (!editing()) {
                    <button type="button" (click)="editing.set(true)">Edit post</button>
                  }
                  @if (post().status === 'published' || post().status === 'draft') {
                    <button type="button" (click)="settingsOpen.set(true)">
                      Who can reply or quote
                    </button>
                  }
                  @if (post().status === 'published' && !post().hidden) {
                    <button type="button" (click)="togglePin()">
                      {{ post().pinned ? 'Unpin from profile' : 'Pin to profile' }}
                    </button>
                  }
                }
                @if (post().canDelete) {
                  <button type="button" (click)="deleting.set('delete')">Delete post</button>
                }
                @if (rewriteAs()) {
                  <button type="button" (click)="deleting.set('rewrite')">
                    Delete and rewrite
                  </button>
                }
                @if (reportable()) {
                  <button type="button" (click)="openReport()">Report post</button>
                  @if (session.me() && !post().author.blocked && post().author.handle; as handle) {
                    <a [routerLink]="post().author | profileLink"
                      >Mute or block &#64;{{ handle }}</a
                    >
                  }
                }
              </div>
            </details>
          }
        </div>
        @if (showPinned() && post().pinned) {
          <p class="pinned-label"><app-icon name="pin" />Pinned</p>
        }
        @if (post().viaAgent; as via) {
          <p class="via-agent" title="An agent wrote or changed this post for its team">
            <app-icon name="agent" />
            @if (via.agent; as agent) {
              <a [routerLink]="agent | profileLink"
                >Via {{ agent | profileName }} <span class="kind-label">Agent</span></a
              >
            } @else {
              <span>Via an agent</span>
            }
          </p>
        }
        @if (post().approved) {
          <p class="via-agent" title="A person of its team published what the agent wrote">
            <app-icon name="badge" />Checked by a person
          </p>
        }
        @if (replyContext() && post().replyTo; as replyTo) {
          <p class="reply-context">
            <app-icon name="reply" />
            @if (replyTo.author; as parentAuthor) {
              <a [routerLink]="['/posts', replyTo.id]"
                >Replying to {{ parentAuthor | profileName }}</a
              >
            } @else if (replyTo.deleted) {
              <a [routerLink]="['/posts', replyTo.id]">Replying to a deleted post</a>
            } @else {
              <span>Replying to a post that isn’t available</span>
            }
          </p>
        }
        @if (post().audience === 'team') {
          <span class="audience-label"
            ><app-icon name="lock" />{{ teamName() ? 'Only ' + teamName() : 'Team only' }}</span
          >
        } @else if (post().space; as space) {
          @if (showSpace()) {
            <a class="audience-label" [routerLink]="['/s', space.slug]"
              ><app-icon [name]="post().audience === 'space' ? 'lock' : 'group'" />In
              {{ space.name }}</a
            >
          }
        } @else if (post().audience === 'space') {
          <span class="audience-label"
            ><app-icon name="lock" />In a Space that you are no longer in</span
          >
        }
        @if (post().status === 'draft') {
          @if (post().publishAt; as publishAt) {
            <!-- A scheduled draft (editors only see when) -->
            <span class="draft-label"
              >Scheduled for {{ publishAt | regionDate: 'monthDayTime' }}</span
            >
          } @else {
            <span class="draft-label">Draft</span>
          }
          @if (post().scheduleProblem; as problem) {
            <p class="form-error schedule-problem">{{ problem }}</p>
          }
        } @else if (post().status === 'waiting') {
          <span class="draft-label">Waiting for approval</span>
        } @else if (post().status === 'declined') {
          <span class="draft-label">Declined</span>
          @if (post().declineReason; as reason) {
            <p class="small-text">{{ reason }}</p>
          }
        }
        @if (post().kind === 'article') {
          <a class="post-body-link" [routerLink]="['/articles', post().id]">
            <div class="article-preview">
              @if (post().media?.[0]; as cover) {
                <img class="article-card-cover" [src]="cover.url" [alt]="cover.altText ?? ''" />
              }
              <span class="eyebrow"><app-icon name="article" />Long-form</span>
              <h2>{{ post().title }}</h2>
              <!-- A articles: the server's plain-text excerpt (at most 280 characters) -->
              <p>{{ post().excerpt ?? post().body.slice(0, 280) }}</p>
              <span class="read-article">Read article <app-icon name="arrow" /></span>
            </div>
          </a>
        } @else if (editing()) {
          <app-post-editor [post]="post()" (saved)="onEdited($event)" (cancelled)="closeEditor()" />
        } @else {
          <!-- Not a link itself: it holds links (URLs, mentions). The date and Reply link to the thread. -->
          <p class="post-body post-body-link" (click)="openThread($event)">
            <app-post-text [text]="post().body" [mentions]="post().mentions ?? []" />
          </p>
        }
        @if (post().kind !== 'article' && !editing()) {
          <!-- An article card shows only its cover; the gallery is in the article. -->
          <app-media-grid [media]="post().media ?? []" [postId]="post().id" />
          @if (post().link; as link) {
            <app-link-card
              [link]="link"
              [postId]="post().id"
              (ready)="changed.emit({ ...post(), link: $event })"
            />
          }
          @if (post().poll; as poll) {
            <app-poll-card
              [poll]="poll"
              [postId]="post().id"
              [answerable]="answerable()"
              (changed)="changed.emit({ ...post(), poll: $event })"
            />
          }
          @if (post().event; as event) {
            <app-event-card
              [event]="event"
              [post]="post()"
              [answerable]="answerable()"
              (coming)="toggle('coming')"
            />
          }
          <!-- Until it is published a thread is one thing. After that its own page shows the others. -->
          @if (post().status !== 'published') {
            @for (next of post().thread; track next.id) {
              <div class="thread-next">
                <p class="post-body">
                  <app-post-text [text]="next.body" [mentions]="next.mentions ?? []" />
                </p>
                <app-media-grid [media]="next.media ?? []" [postId]="next.id" />
              </div>
            }
          } @else if (showThread() && post().threadCount) {
            <a class="show-thread" [routerLink]="['/posts', post().id]"
              >Show all {{ post().threadCount! + 1 }} posts</a
            >
          }
        }
        @if (post().quote; as quote) {
          <app-quote-embed [quote]="quote" />
        }
        @if (showThread() && post().commentCount !== undefined) {
          <a
            class="show-thread"
            [routerLink]="[post().kind === 'article' ? '/articles' : '/posts', post().id]"
            >{{ comments(post().commentCount!) }}</a
          >
        }
        @if (post().hidden) {
          <app-hidden-notice />
        } @else if (answerable()) {
          <div class="post-actions">
            <a
              [routerLink]="['/posts', post().id]"
              [attr.aria-label]="'Reply, ' + post().replyCount + ' replies'"
              [attr.title]="
                session.me() && post().canReply === false ? 'Replies are limited' : null
              "
              ><app-icon name="reply" /><span>{{ post().replyCount || '' }}</span></a
            ><button
              type="button"
              [class.selected]="post().reposted"
              [attr.aria-pressed]="post().reposted"
              (click)="toggle('repost')"
              [attr.aria-label]="'Repost' + count(post().repostCount)"
            >
              <app-icon name="repost" /><span>{{ post().repostCount || '' }}</span></button
            ><button
              type="button"
              #quoteButton="quoteButton"
              [appQuoteButton]="post()"
              [(open)]="quoting"
              [attr.aria-label]="'Quote, ' + (post().quoteCount ?? 0) + ' quotes'"
            >
              <app-icon name="quote" /><span>{{ post().quoteCount || '' }}</span></button
            ><button
              type="button"
              [class.liked]="post().liked"
              [attr.aria-pressed]="post().liked"
              (click)="toggle('like')"
              [attr.aria-label]="'Like' + count(post().likeCount)"
            >
              <app-icon name="heart" /><span>{{ post().likeCount || '' }}</span></button
            ><button
              type="button"
              [class.selected]="post().bookmarked"
              [attr.aria-pressed]="post().bookmarked"
              (click)="toggle('bookmark')"
              aria-label="Bookmark"
            >
              <app-icon name="bookmark" />
            </button>
          </div>
          <app-quote-box
            [post]="post()"
            [button]="quoteButton"
            [(open)]="quoting"
            (quoted)="onQuoted($event)"
          />
        }
        @if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        }
        @if (deleting(); as how) {
          <div class="inline-confirm">
            <p>
              @if (how === 'rewrite') {
                Delete this post and write it again? You can change who sees it. Its likes, reposts
                and replies don’t come along{{
                  post().media?.length ? ', and its images have to be added again' : ''
                }}.
              } @else if (post().canEdit) {
                Delete this post? This cannot be undone.
              } @else {
                Delete {{ post().author | profileName }}’s post from
                {{ post().space?.name ?? 'your team’s conversations' }}? This cannot be undone.
              }
            </p>
            <button type="button" class="btn btn-danger" [disabled]="busy()" (click)="remove()">
              {{ how === 'rewrite' ? 'Delete and rewrite' : 'Delete' }}</button><button
              type="button"
              class="btn btn-ghost"
              (click)="deleting.set(null)"
            >
              Cancel
            </button>
          </div>
        }
        @if (reportOpen()) {
          <app-report-dialog
            heading="Report this post"
            kind="post"
            [itemId]="post().id"
            (closed)="reportOpen.set(false)"
          />
        }
        @if (settingsOpen()) {
          <app-interaction-settings [post]="post()" (closed)="onSettingsClosed($event)" />
        }
        @if (historyOpen()) {
          <app-edit-history [post]="post()" (closed)="historyOpen.set(false)" />
        }
      </div>
    </article>
  `,
  styles: `
    .history-button {
      background: none;
      border: 0;
      padding: 0;
      font-family: inherit;
      cursor: pointer;
    }
    .history-button:hover {
      text-decoration: underline;
    }
    .schedule-problem {
      margin-top: 0.4rem;
    }
    .thread-next {
      border-top: 1px solid var(--color-line);
    }
    .show-thread {
      display: inline-block;
      margin-bottom: 0.6rem;
      color: var(--accent-fg);
      font-size: 0.8rem;
      line-height: 1.5rem;
    }
  `,
})
export class PostCard {
  /** A reaction button's count as part of its name (the name includes what's visible). */
  comments(count: number): string {
    return count ? `${count} ${count === 1 ? 'comment' : 'comments'}` : 'Comment';
  }
  count(value: number): string {
    return value ? `, ${value}` : '';
  }

  readonly post = input.required<Post>();
  /** Whether a reply says what it answers; off where the conversation is shown around it. */
  readonly replyContext = input(true);
  /** Whether the first post of a thread says how many it has; off where they are shown below it. */
  readonly showThread = input(true);
  /** Whether the card says which Space it is in; off in the Space itself. */
  readonly showSpace = input(true);
  /** Whether the card says it is pinned (on its author's profile, where it is shown first). */
  readonly showPinned = input(false);
  readonly changed = output<Post | null>();
  /** A quote of this post was published (the page may show it). */
  readonly quoted = output<Post>();
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly announcer = inject(Announcer);
  private readonly toast = inject(ToastService);
  private readonly reactions = inject(Reactions);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  private readonly destroyRef = inject(DestroyRef);
  readonly quoting = signal(false);
  readonly session = inject(Session);
  private readonly workspaces = inject(WorkspaceService);
  /** The team whose members alone read a team-only post. */
  readonly teamName = computed(() => this.workspaces.byId(this.post().workspaceId)?.name);
  readonly shareable = computed(() => this.post().status === 'published' && !this.post().hidden);
  /** Whether this person may react to it. Someone signed out is asked to sign in first. */
  protected readonly answerable = computed(
    () => this.shareable() && !this.session.profile()?.suspended && !this.post().author.blocked
  );
  /** A team looks after its own conversations itself, and nobody reports their own workspace's posts. */
  readonly reportable = computed(
    () => this.post().audience !== 'team' && !this.workspaces.byId(this.post().workspaceId)
  );
  /** The identity that can write the post again: its own author's, for a post that stands alone. */
  protected readonly rewriteAs = computed(() => {
    const { kind, status, author, canEdit, replyToId, quote, threadCount, body, space } =
      this.post();
    return body &&
      kind === 'post' &&
      status === 'published' &&
      canEdit &&
      !replyToId &&
      !quote &&
      !space &&
      !threadCount
      ? this.workspaces.workspaces().find((w) => w.externalId === author.id && w.canPublish)
      : undefined;
  });
  private readonly links = inject(PostLinks);
  private readonly drafts = inject(PostDrafts);
  private readonly fields = inject(PageFields);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly reportOpen = signal(false);
  /** What the person is asked to confirm. */
  readonly deleting = signal<'delete' | 'rewrite' | null>(null);
  /** The short post's editor in place of its text and images. */
  readonly editing = signal(false);
  /** Who may reply or quote. */
  readonly settingsOpen = signal(false);
  /** The "Edited" history. */
  readonly historyOpen = signal(false);
  private readonly actions = viewChild<ElementRef<HTMLDetailsElement>>('actions');
  async toggle(action: Reaction): Promise<void> {
    this.error.set('');
    try {
      await this.reactions.toggle(this.post(), action, (change) => {
        if (!this.destroyRef.destroyed) this.changed.emit(change(this.post()));
      });
    } catch (e) {
      if (this.destroyRef.destroyed) this.toast.error(errorMessage(e));
      else this.error.set(errorMessage(e));
    }
  }
  onQuoted(quote: Post): void {
    this.changed.emit({ ...this.post(), quoteCount: (this.post().quoteCount ?? 0) + 1 });
    this.quoted.emit(quote);
  }
  /** Opens the thread from a click on the text, unless it was on a link or selected text. */
  openThread(event: MouseEvent): void {
    if ((event.target as Element | null)?.closest('a')) return;
    if (globalThis.getSelection?.()?.toString()) return;
    void this.router.navigate(['/posts', this.post().id]);
  }
  onEdited(updated: Post): void {
    this.editing.set(false);
    this.changed.emit(this.keepRepost(updated));
    this.focusMenu();
  }
  closeEditor(): void {
    this.editing.set(false);
    this.focusMenu();
  }
  onSettingsClosed(updated: Post | null): void {
    this.settingsOpen.set(false);
    if (updated) this.changed.emit(this.keepRepost(updated));
  }
  /** A feed entry keeps its "reposted by" header; the post itself doesn't carry it. */
  private keepRepost(updated: Post): Post {
    const post = this.post();
    return { ...updated, repostedBy: post.repostedBy ?? null, repostedAt: post.repostedAt ?? null };
  }
  /** Back to the post's menu once the editor that took the focus is gone. */
  private focusMenu(): void {
    setTimeout(() => this.actions()?.nativeElement.querySelector('summary')?.focus());
  }
  async copyLink(): Promise<void> {
    const link = this.links.for(this.post());
    try {
      await navigator.clipboard.writeText(link);
      this.toast.success('Link copied.');
    } catch {
      // No clipboard access (an insecure origin, or the permission was refused).
      this.toast.info(`Copy this link: ${link}`, 15_000);
    }
  }
  /** Pins the post to its author's profile, in place of the one pinned before, or unpins it. */
  async togglePin(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    const post = this.post();
    try {
      const path = `/posts/${post.id}/pin`;
      const updated = post.pinned
        ? await this.api.delete<Post>(path)
        : await this.api.put<Post>(path);
      this.changed.emit({
        ...updated,
        repostedBy: post.repostedBy ?? null,
        repostedAt: post.repostedAt ?? null,
      });
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
  async remove(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    const post = this.post();
    const again = this.deleting() === 'rewrite' && this.rewriteAs();
    try {
      await this.api.delete(`/posts/${post.id}`);
      const next = this.neighbour();
      if (again) {
        this.announcer.announce('Post deleted. Its text is in the box for a new post.');
        this.drafts.rewrite(again, post, post.audience === 'team' ? post.workspaceId : null);
        this.changed.emit(null);
        return await this.fields.write(again.slug);
      }
      this.announcer.announce('Post deleted.');
      this.changed.emit(null);
      // The button that had the focus is gone with the card: go on from the next post.
      setTimeout(() => focusPost(next));
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
  /** The post after this one on the page, or the one before the last. */
  private neighbour(): Element | undefined {
    const cards = [...document.querySelectorAll('app-post-card')];
    const at = cards.indexOf(this.host);
    return cards[at + 1] ?? cards[at - 1];
  }
  async openReport(): Promise<void> {
    if (!this.session.me()) {
      await this.session.auth.login();
      return;
    }
    this.reportOpen.set(true);
  }
}
