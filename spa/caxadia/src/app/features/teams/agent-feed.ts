import {
  Component,
  ElementRef,
  afterNextRender,
  computed,
  inject,
  input,
  resource,
  signal,
  viewChild,
} from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { errorMessage } from '@jagveerllc/platform/http';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';
import { Announcer } from '@jagveerllc/platform/ui';
import { Api } from '@/core/api';
import type { AgentFeed } from '@/api/types';

/**
 * The feed whose new entries an agent posts, on its settings page. `#feed` in the address leads to the field, for an agent that
 * was made to do this.
 */
@Component({
  selector: 'app-agent-feed',
  imports: [RegionDatePipe],
  template: `
    <section class="panel-form" aria-labelledby="agent-feed-title">
      <h2 id="agent-feed-title">Post what is new in a feed</h2>
      <p class="muted small-text">
        The agent follows a blog, release notes or anything else with an RSS or Atom feed, and posts
        each new entry with its link. It needs no other software for that. What a person has to
        publish and the limit a day count here too.
      </p>
      @if (error() || problem()) {
        <div class="banner error" role="alert">{{ error() || problem() }}</div>
      }
      @if (feed(); as current) {
        <p class="small-text" data-testid="agent-feed-state">
          It follows <strong>{{ current.title }}</strong>. Last look:
          {{ current.checkedAt | regionDate: 'monthDayTime' }}.
          @if (current.postedAt; as posted) {
            Last post: {{ posted | regionDate: 'monthDayTime' }}.
          } @else {
            Nothing new since it began.
          }
        </p>
        @if (current.error) {
          <p class="banner">{{ current.error }}</p>
        }
      }
      <form
        class="contents"
        (submit)="$event.preventDefault(); save(address.value.trim(), audience.value)"
      >
        <label for="agent-feed">Address of the feed, or of a page that has one</label>
        <input
          class="input"
          id="agent-feed"
          type="url"
          required
          maxlength="2000"
          placeholder="https://example.com/blog"
          #address
          [value]="feed()?.url ?? ''"
          [disabled]="busy()"
        />
        <label for="agent-feed-audience">Who sees the posts</label>
        <select class="input" id="agent-feed-audience" #audience [disabled]="busy()">
          @for (option of audiences; track option.id) {
            <option [value]="option.id" [selected]="option.id === (feed()?.audience ?? 'instance')">
              {{ option.label }}
            </option>
          }
        </select>
        <div class="form-actions">
          <button type="submit" class="btn btn-secondary" [disabled]="busy()">
            {{ feed() ? 'Save' : 'Follow the feed' }}
          </button>
          @if (feed()) {
            <button type="button" class="btn btn-secondary" [disabled]="busy()" (click)="stop()">
              Stop following
            </button>
          }
        </div>
      </form>
    </section>
  `,
})
export class AgentFeedCard {
  /** The agent's path below `/api`. */
  readonly path = input.required<string>();
  private readonly api = inject(Api);
  private readonly announcer = inject(Announcer);
  private readonly address = viewChild.required<ElementRef<HTMLInputElement>>('address');
  private readonly stored = resource({
    params: () => `${this.path()}/feed`,
    loader: ({ params }) => this.api.get<AgentFeed | null>(params),
  });
  protected readonly feed = computed(() => (this.stored.hasValue() ? this.stored.value() : null));
  protected readonly problem = computed(() =>
    this.stored.error() ? errorMessage(this.stored.error()) : ''
  );
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly audiences = [
    { id: 'instance', label: 'Everyone' },
    { id: 'team', label: 'Only the team' },
  ] as const;

  constructor() {
    if (inject(ActivatedRoute).snapshot.fragment === 'feed')
      afterNextRender(() => this.address().nativeElement.focus());
  }

  protected save(url: string, audience: string): Promise<void> {
    return this.change(async () => {
      const feed = await this.api.put<AgentFeed>(`${this.path()}/feed`, { url, audience });
      this.stored.set(feed);
      this.announcer.announce(`Follows ${feed.title}. New entries become posts.`);
    });
  }

  protected stop(): Promise<void> {
    return this.change(async () => {
      await this.api.delete(`${this.path()}/feed`);
      this.stored.set(null);
      this.address().nativeElement.value = '';
      this.announcer.announce('It posts nothing more from the feed.');
    });
  }

  private async change(action: () => Promise<void>): Promise<void> {
    this.busy.set(true);
    this.error.set('');
    try {
      await action();
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
}
