import { FeedHistory } from '@/features/feed/feed-history';
import {
  Component,
  DestroyRef,
  ElementRef,
  computed,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import { WorkspaceService } from '@/core/workspaces';
import { HiddenNotice, ReportDialogComponent } from '@jagveerllc/platform/accounts';
import { errorMessage, isNotFound } from '@jagveerllc/platform/http';
import { LoadMore, pagedList, type Page } from '@jagveerllc/platform/lists';
import {
  Composer,
  CountRead,
  DraftComments,
  PostCard,
  QuoteBox,
  QuoteButton,
  Reactions,
  replyLimit,
  type Reaction,
} from '@/features/posts';
import { ArticleReader } from '@/features/articles/article-reader';
import { Icon } from '@/shared/components/icon';
import type { Post, PostDetail } from '@/api/types';
import { PostCounts } from './post-counts';
import { RepliesBelow } from './replies-below';
import { ProfileNamePipe } from '@/core/profiles';
import { MutedPost } from '@/features/tags/muted-post';

@Component({
  selector: 'app-thread-page',
  imports: [
    RouterLink,
    Composer,
    CountRead,
    DraftComments,
    PostCard,
    PostCounts,
    QuoteBox,
    QuoteButton,
    RepliesBelow,
    ArticleReader,
    Icon,
    LoadMore,
    MutedPost,
    HiddenNotice,
    ReportDialogComponent,
    ProfileNamePipe,
  ],
  template: ` <div class="reading-column">
    <div class="page-heading">
      <div>
        <a class="back-link" [routerLink]="back()" [replaceUrl]="!!origin()">
          <app-icon name="back" />Back to {{ isDraft() ? 'drafts' : 'conversations' }}
        </a>
        <h1>{{ heading() }}</h1>
      </div>
    </div>
    @if (loading()) {
      <div class="loading-state" role="status">Loading conversation…</div>
    }
    @if (error()) {
      <div class="banner error" role="alert">
        {{ error() }}
        @if (!post() && !notFound()) {
          <button type="button" class="quiet-button" (click)="reload()">Try again</button>
        }
      </div>
    }
    @if (deleted(); as gone) {
      <div class="empty-state" data-testid="post-deleted">
        <h2 #deletedHeading tabindex="-1">Post deleted</h2>
        <p>It’s gone for everyone.{{ replies().length ? ' The replies to it stay.' : '' }}</p>
        @if (gone.replyTo?.author; as parentAuthor) {
          <a class="btn btn-secondary" [routerLink]="['/posts', gone.replyTo!.id]"
            >Go to {{ parentAuthor | profileName }}’s post</a
          >
        } @else {
          <a class="btn btn-secondary" [routerLink]="back()">Back to conversations</a>
        }
      </div>
    }
    @if (post(); as item) {
      @if (item.kind === 'article') {
        <article class="article-reader" [appCountRead]="item">
          @if (item.hidden) {
            <app-hidden-notice />
          }
          <app-article-reader [post]="item" />
          <app-post-counts [post]="item" />
          @if (item.status === 'published' && !item.hidden && !session.profile()?.suspended) {
            <div class="post-actions article-reactions">
              <button
                type="button"
                [class.liked]="item.liked"
                [attr.aria-pressed]="item.liked"
                (click)="toggle('like')"
              >
                <app-icon name="heart" />{{ item.liked ? 'Liked' : 'Like' }}
              </button>
              <button
                type="button"
                [class.selected]="item.reposted"
                [attr.aria-pressed]="item.reposted"
                (click)="toggle('repost')"
              >
                <app-icon name="repost" />{{ item.reposted ? 'Reposted' : 'Repost' }}
              </button>
              <button
                type="button"
                #quoteButton="quoteButton"
                [appQuoteButton]="item"
                [(open)]="quoting"
              >
                <app-icon name="quote" />Quote
              </button>
              <button
                type="button"
                [class.selected]="item.bookmarked"
                [attr.aria-pressed]="item.bookmarked"
                (click)="toggle('bookmark')"
              >
                <app-icon name="bookmark" />{{ item.bookmarked ? 'Saved' : 'Save' }}
              </button>
              @if (reportable()) {
                <button type="button" (click)="openReport()">
                  <app-icon name="shield" />Report
                </button>
              }
            </div>
            <app-quote-box
              [post]="item"
              [button]="quoteButton"
              [(open)]="quoting"
              (quoted)="onQuoted()"
            />
            @if (reportOpen()) {
              <app-report-dialog
                heading="Report this article"
                kind="post"
                [itemId]="item.id"
                (closed)="reportOpen.set(false)"
              />
            }
          }
        </article>
      } @else {
        @if (ancestors().length) {
          <ol class="thread-ancestors" aria-label="Earlier in this conversation">
            @for (ancestor of ancestors(); track ancestor.id; let first = $first) {
              <li>
                <app-muted-post [post]="ancestor">
                  <app-post-card
                    [post]="ancestor"
                    [replyContext]="first"
                    (changed)="updateAncestor(ancestor.id, $event)"
                  />
                </app-muted-post>
              </li>
            }
          </ol>
        }
        <app-post-card
          [post]="item"
          [replyContext]="!ancestors().length"
          [showThread]="false"
          (changed)="onChanged($event)"
        />
        <app-post-counts [post]="item" />
        @if (item.status === 'published' && item.thread?.length) {
          <ol class="thread-ancestors thread-rest" aria-label="The rest of this thread">
            @for (next of item.thread; track next.id) {
              <li>
                <app-post-card
                  [post]="next"
                  [replyContext]="false"
                  (changed)="updateThread(next.id, $event)"
                />
              </li>
            }
          </ol>
        }
      }
      @if (item.commentCount !== undefined) {
        <app-draft-comments [postId]="item.id" />
      }
      @if (item.status === 'published' && !item.hidden) {
        <div class="section-heading">
          <h2>Replies</h2>
          <!-- Every reply this reader can see, not only the ones loaded so far (50 a page). -->
          <span>{{ item.replyCount }} {{ item.replyCount === 1 ? 'reply' : 'replies' }}</span>
        </div>
        @let space = item.space;
        @if (space && !space.joined) {
          <p class="reply-limit" role="note">
            <app-icon name="group" /><span
              >Only members of
              <a class="text-link" [routerLink]="['/s', space.slug]">{{ space.name }}</a> can
              reply.</span
            >
          </p>
        } @else if (replyNote(item); as note) {
          <p class="reply-limit" role="note"><app-icon name="lock" />{{ note }}</p>
        }
        <!-- Where it isn't the conversation's limit (above), the box itself says why there is none. -->
        @if (
          (!space || space.joined) && (!session.me() || item.canReply !== false || !replyNote(item))
        ) {
          <app-composer
            [inSpace]="space ?? null"
            [closed]="item.audience === 'space'"
            [replyTo]="item.id"
            [inTeam]="item.audience === 'team' ? item.workspaceId : null"
            (published)="addReply($event)"
          />
        }
        @if (!replies().length) {
          <div class="empty-state compact">
            <app-icon name="reply" />
            <p>{{ item.canReply === false ? 'No replies yet.' : 'Be the first to reply.' }}</p>
          </div>
        }
      }
    }
    @if (!post()?.hidden) {
      @for (reply of replies(); track reply.id) {
        <app-muted-post [post]="reply">
          <app-post-card
            [post]="reply"
            [replyContext]="false"
            (changed)="updateReply(reply.id, $event)"
          />
        </app-muted-post>
        @if (reply.replyCount) {
          <app-replies-below [reply]="reply" (changed)="updateReply(reply.id, $event)" />
        }
      }
      <app-load-more [list]="replyList" label="Show more replies" />
    }
  </div>`,
})
export class ThreadPage {
  private readonly api = inject(Api);
  readonly origin = inject(FeedHistory).destination;
  readonly session = inject(Session);
  private readonly workspaces = inject(WorkspaceService);
  protected readonly isDraft = computed(() => this.post()?.status === 'draft');
  /** The list this was opened from, else the team's own conversations or the Space it is in, else Home. */
  readonly back = computed(() => {
    const post = this.post();
    if (this.isDraft()) return '/drafts';
    const team = post?.audience === 'team' ? this.workspaces.byId(post.workspaceId) : null;
    const place = team
      ? ['/w', team.slug, 'conversations']
      : post?.space && ['/s', post.space.slug];
    return this.origin() ?? place ?? '/';
  });
  readonly heading = computed(() => {
    const post = this.post();
    if (post && post.status !== 'published') return 'Draft';
    return post?.kind === 'article' ? 'Article' : 'Conversation';
  });
  /** What the conversation's reply policy means, naming its author when this is its first post. */
  replyNote(post: Post): string | null {
    return replyLimit(post.replyPolicy, post.replyToId ? undefined : post.author);
  }
  /** A team looks after its own conversations itself, and nobody reports their own workspace's posts. */
  readonly reportable = computed(() => {
    const post = this.post();
    return !!post && post.audience !== 'team' && !this.workspaces.byId(post.workspaceId);
  });
  private readonly route = inject(ActivatedRoute);
  readonly post = signal<Post | null>(null);
  /** This page's post was deleted, here or before: its replies are still shown. */
  readonly deleted = signal<Pick<Post, 'replyTo'> | null>(null);
  /** Unknown, or not something this reader may see: trying again won't help. */
  readonly notFound = signal(false);
  /** The post comes with its first page of replies, 50 at a time; {@link load} reads both. */
  readonly replyList = pagedList<Post>({
    fetch: (after) => this.fetchReplies(after),
    noun: ['reply', 'replies'],
  });
  readonly replies = this.replyList.items;
  /** The readable conversation above a reply, furthest first. */
  readonly ancestors = signal<Post[]>([]);
  readonly loading = this.replyList.loading;
  readonly error = this.replyList.error;
  readonly quoting = signal(false);
  readonly reportOpen = signal(false);
  private readonly deletedHeading = viewChild<ElementRef<HTMLElement>>('deletedHeading');
  private readonly reactions = inject(Reactions);
  private id = '';
  constructor() {
    this.route.paramMap
      .pipe(takeUntilDestroyed(inject(DestroyRef)))
      .subscribe((params) => void this.load(params.get('id')!));
  }
  async load(id: string): Promise<void> {
    this.id = id;
    this.post.set(null);
    this.deleted.set(null);
    this.notFound.set(false);
    this.ancestors.set([]);
    this.quoting.set(false);
    this.reportOpen.set(false);
    await this.replyList.load();
  }
  reload(): Promise<void> {
    return this.load(this.id);
  }
  private async fetchReplies(cursor?: string): Promise<Page<Post>> {
    const id = this.id;
    if (cursor) return this.api.get<Page<Post>>(`/posts/${id}/replies`, { cursor });
    try {
      const data = await this.api.get<PostDetail>(`/posts/${id}`);
      if (id === this.id) {
        this.post.set(data.post);
        this.ancestors.set(data.ancestors ?? []);
      }
      return { items: data.replies, nextCursor: data.repliesCursor };
    } catch (e) {
      const left = isNotFound(e) ? await this.repliesToDeleted(id) : null;
      if (id === this.id) {
        this.notFound.set(isNotFound(e) && !left);
        if (left) this.deleted.set({});
      }
      if (!left) throw e;
      return left;
    }
  }
  /** A deleted post isn't found, but the replies that this reader may read still are. */
  private repliesToDeleted(id: string): Promise<Page<Post> | null> {
    return this.api.get<Page<Post>>(`/posts/${id}/replies`).catch(() => null);
  }
  /** The post changed on its card, or its author deleted it: then say so, and where to go next. */
  onChanged(post: Post | null): void {
    const before = this.post();
    if (post && before && post.status !== before.status) return void this.reload();
    this.post.set(post && { ...post, thread: post.thread ?? before?.thread });
    if (post || !before) return;
    this.ancestors.set([]);
    this.deleted.set(before);
    setTimeout(() => this.deletedHeading()?.nativeElement.focus());
  }
  async toggle(action: Reaction): Promise<void> {
    const post = this.post();
    if (!post) return;
    this.error.set('');
    try {
      await this.reactions.toggle(post, action, (change) =>
        this.post.update((current) => (current?.id === post.id ? change(current) : current))
      );
    } catch (e) {
      if (this.post()?.id === post.id) this.error.set(errorMessage(e));
    }
  }
  onQuoted(): void {
    this.post.update((item) => item && { ...item, quoteCount: (item.quoteCount ?? 0) + 1 });
  }
  async openReport(): Promise<void> {
    if (!this.session.me()) {
      await this.session.auth.login();
      return;
    }
    this.reportOpen.set(true);
  }

  addReply(post: Post): void {
    if (post.replyToId !== this.post()?.id || this.replies().some((item) => item.id === post.id))
      return;
    this.replies.update((items) => [...items, post]);
    this.post.update((item) => (item ? { ...item, replyCount: item.replyCount + 1 } : null));
  }
  /** An ancestor changed, or was deleted (then what was above it is no longer connected: reload). */
  updateAncestor(id: string, post: Post | null): void {
    if (post) this.ancestors.update((items) => items.map((p) => (p.id === id ? post : p)));
    else if (this.post()) void this.load(this.post()!.id);
  }
  /** One of the posts after this one in its thread changed, or was deleted. */
  updateThread(id: string, post: Post | null): void {
    this.post.update(
      (item) =>
        item && {
          ...item,
          thread: item.thread?.flatMap((next) => (next.id !== id ? [next] : post ? [post] : [])),
        }
    );
  }
  updateReply(id: string, post: Post | null): void {
    if (!post && this.replies().some((item) => item.id === id))
      this.post.update((item) =>
        item ? { ...item, replyCount: Math.max(0, item.replyCount - 1) } : null
      );
    this.replyList.replace(id, post);
  }
}
