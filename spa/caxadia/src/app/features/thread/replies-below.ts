import { Component, OnInit, computed, inject, input, output } from '@angular/core';
import { RouterLink } from '@angular/router';
import { LoadMore, pagedList, type Page } from '@jagveerllc/platform/lists';
import type { Post } from '@/api/types';
import { Api } from '@/core/api';
import { PostCard } from '@/features/posts';
import { ProfileNamePipe } from '@/core/profiles';
import { MutedPost } from '@/features/tags/muted-post';

/** How many levels of replies a page shows below each reply. The next one is a link to the reply it is below. */
const LEVELS = 2;

const replies = (count: number) => (count === 1 ? '1 reply' : `${count} replies`);

/** The replies to a reply: the first ones came with it, the rest are read when asked for. */
@Component({
  selector: 'app-replies-below',
  host: { class: 'replies-below' },
  imports: [RouterLink, PostCard, LoadMore, MutedPost, ProfileNamePipe],
  template: `
    <ol #below [attr.aria-label]="'Replies to ' + (reply().author | profileName)">
      @for (post of list.items(); track post.id) {
        <li>
          <app-muted-post [post]="post">
            <app-post-card
              [post]="post"
              [replyContext]="false"
              (changed)="update(post.id, $event)"
            />
          </app-muted-post>
          @if (post.replyCount) {
            @if (level() < levels) {
              <app-replies-below
                [reply]="post"
                [level]="level() + 1"
                (changed)="update(post.id, $event)"
              />
            } @else {
              <div class="mb-4 flex justify-center">
                <a class="btn btn-ghost btn-sm" [routerLink]="['/posts', post.id]"
                  >Show {{ count(post.replyCount) }}</a
                >
              </div>
            }
          }
        </li>
      }
    </ol>
    <app-load-more [list]="list" [within]="below" [label]="more()" [quiet]="true" />
  `,
})
export class RepliesBelow implements OnInit {
  readonly reply = input.required<Post>();
  readonly level = input(1);
  /** The reply, when its number of replies changed. */
  readonly changed = output<Post>();
  private readonly api = inject(Api);
  protected readonly levels = LEVELS;
  protected readonly count = replies;
  protected readonly list = pagedList<Post>({
    fetch: (cursor) => this.api.get<Page<Post>>(`/posts/${this.reply().id}/replies`, { cursor }),
    noun: ['reply', 'replies'],
  });
  protected readonly more = computed(() => {
    const left = this.reply().replyCount - this.list.items().length;
    return left > 0 ? `Show ${left} more ${left === 1 ? 'reply' : 'replies'}` : 'Show more replies';
  });

  ngOnInit(): void {
    this.list.items.set(this.reply().replies ?? []);
    this.list.cursor.set(this.reply().repliesCursor ?? null);
    this.list.loading.set(false);
  }

  protected update(id: string, post: Post | null): void {
    this.list.replace(id, post);
    const reply = this.reply();
    if (!post) this.changed.emit({ ...reply, replyCount: Math.max(0, reply.replyCount - 1) });
  }
}
