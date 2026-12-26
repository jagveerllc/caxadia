import {
  Component,
  DestroyRef,
  computed,
  inject,
  input,
  linkedSignal,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { Icon } from '@/shared/components/icon';
import { APP_CONFIG } from '@/core/config';
import { formatDate } from '@jagveerllc/platform/i18n';
import { Announcer } from '@jagveerllc/platform/ui';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import { errorMessage } from '@jagveerllc/platform/http';
import { WorkspaceService } from '@/core/workspaces';
import { SignInPrompt } from '@/features/auth/sign-in-prompt';
import type { Post, PostSpace, Workspace } from '@/api/types';
import { QUOTE_CHOICES, REPLY_CHOICES, choiceLabel } from './interactions';
import { postingAs, postingAsLabel, publishRefusal, speaksIn } from './posting-as';
import { ComposerDraft, PostDrafts } from './post-drafts';
import { PostFields } from './post-fields';
import { QuoteEmbed } from './quote-embed';
import { ScheduleDialog } from './schedule-dialog';
import { ProfilePicture } from '@jagveerllc/platform/profiles';

@Component({
  selector: 'app-composer',
  imports: [
    FormsModule,
    RouterLink,
    Icon,
    QuoteEmbed,
    PostFields,
    ScheduleDialog,
    ProfilePicture,
    SignInPrompt,
  ],
  template: `
    @if (session.me()) {
      @if (refusal(); as reason) {
        <div class="composer-refusal">
          <p>{{ reason }}</p>
          @if (instead(); as other) {
            <button type="button" class="btn btn-secondary btn-sm" (click)="postAs(other.id)">
              {{ verb() }} as {{ label(other) }}
            </button>
          }
        </div>
      } @else {
        @for (buffer of [draft()]; track buffer) {
          <form
            class="composer"
            [class.composer-empty]="buffer.blank() && !buffer.thread().length"
            (ngSubmit)="publish()"
            (keydown.control.enter)="$event.preventDefault(); publish()"
            (keydown.meta.enter)="$event.preventDefault(); publish()"
            (input)="saved.set(''); posts.keep(buffer)"
            (change)="posts.keep(buffer)"
          >
            <app-profile-picture
              [profile]="face()"
              class="size-10 max-md:size-8 max-[30rem]:hidden"
            />
            <div class="composer-content">
              <app-post-fields
                [writing]="buffer"
                [fieldId]="bodyId()"
                [label]="quoteOf() ? 'Your quote' : replyTo() ? 'Your reply' : 'Your post'"
                [placeholder]="
                  quoteOf()
                    ? 'Add your thoughts…'
                    : replyTo()
                      ? 'Add to the conversation…'
                      : 'What’s on your mind?'
                "
                [disabled]="busy() || !workspace()?.canPublish"
                [threads]="starts()"
                [asks]="starts()"
                [articles]="!team() && !space()"
                [authorId]="workspace()?.externalId"
                [teamId]="team()"
                [spaceId]="space()?.id ?? null"
                (changed)="posts.keep(buffer)"
                (toArticle)="toArticle()"
              />
              @if (quoteEmbed(); as quote) {
                <app-quote-embed [quote]="quote" />
              }
              <div class="composer-options">
                <div class="composer-meta">
                  @if (choices().length > 1) {
                    <span class="composer-identity"
                      ><label [for]="bodyId() + '-as'">{{ verb() }} as</label
                      ><select
                        [id]="bodyId() + '-as'"
                        name="as"
                        class="select text-xs"
                        [ngModel]="workspace()?.id"
                        (ngModelChange)="postAs($event)"
                        [disabled]="busy()"
                      >
                        @for (choice of choices(); track choice.id) {
                          <option [value]="choice.id">{{ label(choice) }}</option>
                        }
                      </select></span
                    >
                  } @else if (workspace(); as only) {
                    <span>{{ verb() }} as {{ label(only) }}</span>
                  }
                </div>
                <div class="composer-bottom">
                  @if (adjustable()) {
                    <details class="composer-settings" [open]="!audienceAllowed()">
                      <summary>
                        <app-icon [name]="team() ? 'lock' : 'globe'" />{{ summary()
                        }}<app-icon name="chevron" />
                      </summary>
                      <div class="audience-field">
                        <label [for]="audienceId()">
                          <span>Who can see it</span>
                          <select
                            [id]="audienceId()"
                            name="audience"
                            class="select text-xs"
                            [ngModel]="buffer.team ?? ''"
                            (ngModelChange)="buffer.team = $event || null"
                            [disabled]="busy()"
                          >
                            <option value="">
                              {{
                                config.settings.visibility === 'private'
                                  ? 'Entire network'
                                  : 'Everyone'
                              }}
                            </option>
                            @for (choice of audiences(); track choice.id) {
                              <option [value]="choice.id">Only {{ choice.name }}</option>
                            }
                          </select>
                        </label>
                        @if (!quoteOf()) {
                          <label for="post-replies">
                            <span>Who can reply</span>
                            <select
                              id="post-replies"
                              name="replies"
                              class="select text-xs"
                              [(ngModel)]="buffer.replies"
                              [disabled]="busy()"
                            >
                              @for (choice of replyChoices; track choice.value) {
                                <option [value]="choice.value">{{ choice.label }}</option>
                              }
                            </select>
                          </label>
                          <label for="post-quotes">
                            <span>Who can quote</span>
                            <select
                              id="post-quotes"
                              name="quotes"
                              class="select text-xs"
                              [(ngModel)]="buffer.quotes"
                              [disabled]="busy()"
                            >
                              @for (choice of quoteChoices; track choice.value) {
                                <option [value]="choice.value">{{ choice.label }}</option>
                              }
                            </select>
                          </label>
                        }
                      </div>
                      <p class="muted small-text">
                        Who can see it can’t be changed after posting{{
                          quoteOf() ? '.' : '. Who can reply or quote can.'
                        }}
                      </p>
                    </details>
                  } @else {
                    <span class="composer-settings"
                      ><app-icon [name]="team() || membersOnly() ? 'lock' : 'globe'" />{{
                        summary()
                      }}</span
                    >
                  }
                  <div class="composer-actions">
                    @if (starts()) {
                      @if (buffer.blank()) {
                        <a class="quiet-button" routerLink="/drafts">Drafts</a>
                      } @else {
                        <button
                          type="button"
                          class="icon-button"
                          aria-label="Schedule"
                          title="Schedule"
                          aria-haspopup="dialog"
                          [disabled]="!ready()"
                          (click)="scheduling.set(true)"
                        >
                          <app-icon name="clock" />
                        </button>
                        <button
                          type="button"
                          class="btn btn-ghost"
                          [disabled]="!ready()"
                          (click)="saveDraft()"
                        >
                          Save draft
                        </button>
                      }
                    }
                    <button class="btn btn-primary" type="submit" [disabled]="!ready()">
                      {{ busy() ? 'Publishing…' : verb() }}<app-icon name="arrow" />
                    </button>
                  </div>
                </div>
              </div>
              @if (!audienceAllowed()) {
                <p class="form-error" role="status">
                  This draft is for {{ teamName() }} only. Post as yourself or as that team, or
                  change who can see it.
                </p>
              }
              @if (error()) {
                <p class="form-error" role="alert">{{ error() }}</p>
              }
              @if (saved()) {
                <p class="small-text muted">
                  {{ saved() }} <a routerLink="/drafts">See your drafts</a>
                </p>
              }
            </div>
          </form>
        }
        @if (scheduling()) {
          <app-schedule-dialog
            [author]="label(workspace()!)"
            (chosen)="saveDraft($event)"
            (closed)="scheduling.set(false)"
          />
        }
      }
    } @else if (!session.loading()) {
      <app-sign-in-prompt class="signin-prompt"><p>Join the conversation.</p></app-sign-in-prompt>
    }
  `,
})
export class Composer {
  readonly session = inject(Session);
  readonly config = inject(APP_CONFIG);
  private readonly api = inject(Api);
  private readonly destroyRef = inject(DestroyRef);
  private readonly workspaces = inject(WorkspaceService);
  private readonly announcer = inject(Announcer);
  private readonly router = inject(Router);
  private readonly fields = viewChild(PostFields);
  readonly replyTo = input<string | null>(null);
  /** The post this quotes (a quote is a published short post, never a reply). */
  readonly quoteOf = input<Post | null>(null);
  readonly quoteEmbed = computed(() => {
    const quoted = this.quoteOf();
    return quoted ? { id: quoted.id, post: quoted } : null;
  });
  /** The team in whose own (team-only) conversations this is written, by workspace id. */
  readonly inTeam = input<string | null>(null);
  /** The Space this is written in, and whether only its members read it. */
  readonly inSpace = input<Pick<PostSpace, 'id' | 'name'> | null>(null);
  readonly closed = input(false);
  /** The Space this is in: a quote of what only its members read is for them too. */
  readonly space = computed(() => {
    const quoted = this.quoteOf();
    return (quoted?.audience === 'space' ? quoted.space : null) ?? this.inSpace();
  });
  protected readonly membersOnly = computed(
    () => !!this.space() && (this.closed() || this.quoteOf()?.audience === 'space')
  );
  /** The team this is for whatever is chosen here: a quote of a team-only post is for that team too. */
  readonly pinnedTeam = computed(() => {
    const quoted = this.quoteOf();
    return quoted?.audience === 'team' ? quoted.workspaceId : this.inTeam();
  });
  /**
   * The identity picked here, until the switcher in the header changes the current workspace. In a
   * team's own conversations people speak for themselves unless they pick the team, and in a Space always.
   */
  private readonly picked = linkedSignal(() =>
    this.pinned() ? null : (this.workspaces.current()?.id ?? null)
  );
  private readonly pinned = computed(() => !!this.pinnedTeam() || !!this.space());
  /** Everyone this person can post as here: in a team's own conversations, themselves and the team. */
  readonly choices = computed(() => {
    if (this.session.profile()?.suspended) return [];
    const mine = this.workspaces.workspaces().filter((workspace) => workspace.canPublish);
    if (this.space()) return mine.filter((workspace) => workspace.kind === 'Personal');
    const pinned = this.pinnedTeam();
    if (!pinned) return mine;
    const team = this.workspaces.byId(pinned);
    return team && speaksIn(team, !!this.replyTo())
      ? mine.filter((workspace) => workspace.kind === 'Personal' || workspace.id === pinned)
      : [];
  });
  /** Who this is published as: the identity picked here, else the current workspace or oneself. */
  readonly workspace = computed(() =>
    this.pinned()
      ? (this.choices().find((choice) => choice.id === this.picked()) ?? this.choices()[0] ?? null)
      : this.workspaces.byId(this.picked() ?? '')
  );
  /** Why there is nothing to write with here. While workspaces load, the box is only disabled. */
  readonly refusal = computed(() => {
    const me = this.session.me();
    const pinned = this.pinnedTeam();
    if (!me || (pinned ? this.workspaces.status() !== 'ready' : !this.workspace())) return null;
    if (pinned && this.workspace()) return null;
    return publishRefusal(this.workspaces.byId(pinned ?? '') ?? this.workspace(), me, !!pinned);
  });
  /** Someone else to post as when this workspace refuses: the person themselves first. */
  readonly instead = computed(
    () => this.choices().find((choice) => choice.kind === 'Personal') ?? this.choices()[0]
  );
  readonly bodyId = computed(() => {
    const quoted = this.quoteOf();
    return quoted ? `quote-body-${quoted.id}` : this.replyTo() ? 'reply-body' : 'post-body';
  });
  readonly audienceId = computed(() => this.bodyId().replace('-body', '-audience'));
  readonly published = output<Post>();
  /** A new post, not a reply or a quote: it can start a thread, and be kept or scheduled as a draft. */
  readonly starts = computed(() => !this.replyTo() && !this.quoteOf());
  protected readonly scheduling = signal(false);
  /** What became of the draft just saved here. */
  protected readonly saved = signal('');
  protected readonly posts = inject(PostDrafts);
  private readonly used = new Set<ComposerDraft>();
  // Key the form too so late picker events and uploads stay attached to the original draft.
  readonly draft = computed(() => {
    const workspace = this.workspace();
    if (!this.session.me() || !workspace?.canPublish) return new ComposerDraft();
    const buffer = this.posts.open(workspace, this.place());
    this.used.add(buffer);
    return buffer;
  });
  readonly busy = computed(() => this.draft().busy());
  readonly error = computed(() => this.draft().error());
  constructor() {
    this.destroyRef.onDestroy(() => {
      this.posts.releaseEmpty(this.used);
    });
  }

  private readonly place = computed(() => ({
    replyTo: this.replyTo(),
    quoteOf: this.quoteOf()?.id,
    inTeam: this.inTeam(),
    inSpace: this.inSpace()?.id,
  }));
  /** Throws away what is written here. */
  discard(): void {
    this.draft().clear();
    this.posts.keep(this.draft());
  }
  /**
   * Posts as another identity from here on. What is written comes along, unless that identity
   * already has something unsent here: then that is shown and this stays with the identity it had.
   */
  postAs(id: string): void {
    const from = this.workspace();
    const to = this.choices().find((choice) => choice.id === id);
    if (!to || this.busy()) return;
    if (from?.canPublish) this.posts.move(from, to, this.place());
    this.picked.set(id);
  }
  label(workspace: Workspace): string {
    return postingAsLabel(workspace, this.session.me()!.profile);
  }
  readonly face = computed(() => {
    const me = this.session.me()!.profile;
    const workspace = this.workspace();
    return workspace ? postingAs(workspace, me) : me;
  });
  readonly verb = computed(() => (this.quoteOf() ? 'Quote' : this.replyTo() ? 'Reply' : 'Post'));
  /** The teams this person writes in as themselves: a post can be for one of them only. */
  readonly teams = computed(() =>
    this.workspaces.workspaces().filter((team) => team.kind === 'Team' && team.canPublish)
  );
  /** A reply, and what is written in a team's own conversations, is seen by whoever sees those. */
  readonly adjustable = computed(
    () => !this.replyTo() && !this.pinned() && (!this.quoteOf() || this.teams().length > 0)
  );
  /** The teams a post by this identity can be for, and the one this draft is for in any case. */
  audiences(): Workspace[] {
    const { team } = this.draft();
    return this.teams().filter((choice) => choice.id === team || this.writesIn(choice.id));
  }
  /** The team whose members alone will read this, by workspace id; null when everyone will. */
  team(): string | null {
    return this.pinnedTeam() ?? (this.replyTo() ? null : this.draft().team);
  }
  teamName(): string {
    return this.workspaces.byId(this.team() ?? '')?.name ?? 'a team';
  }
  /** Who can see, reply and quote, in one line. */
  summary(): string {
    const who = this.team()
      ? `Only ${this.teamName()}`
      : this.membersOnly()
        ? `Only members of ${this.space()!.name}`
        : this.config.settings.visibility === 'private'
          ? 'Everyone on this network'
          : 'Everyone';
    if (this.replyTo() || this.quoteOf()) return `${who} can see it`;
    if (this.space()) return this.membersOnly() ? who : `${who} can see it, members can reply`;
    const { replies, quotes } = this.draft();
    const limits = [
      ...(replies === 'anyone' ? [] : [`Replies: ${choiceLabel(REPLY_CHOICES, replies)}`]),
      ...(quotes === 'anyone' ? [] : [`Quotes: ${choiceLabel(QUOTE_CHOICES, quotes)}`]),
    ];
    return [`${who} can see${replies === 'anyone' ? ' and reply' : ' it'}`, ...limits].join(' · ');
  }

  readonly replyChoices = REPLY_CHOICES;
  readonly quoteChoices = QUOTE_CHOICES;
  /** Whether this identity writes in a team's own conversations: a person in theirs, a team in its own. */
  private writesIn(team: string): boolean {
    const workspace = this.workspace();
    return workspace?.kind === 'Personal'
      ? this.teams().some((choice) => choice.id === team)
      : workspace?.id === team;
  }
  audienceAllowed(): boolean {
    const team = this.team();
    return !team || !!this.pinnedTeam() || this.writesIn(team);
  }
  /** Whether what is written can be sent: complete, its images uploaded, by somebody who may. */
  ready(): boolean {
    return (
      !this.busy() &&
      this.draft().complete(this.config.settings.shortPostCharacters) &&
      !!this.workspace()?.canPublish &&
      this.audienceAllowed() &&
      (this.fields()?.ready() ?? true)
    );
  }
  publish(): Promise<void> {
    return this.send({}, (post) => {
      this.published.emit(post);
      return this.quoteOf() ? 'Quote posted.' : this.replyTo() ? 'Reply posted.' : 'Posted.';
    });
  }
  /** Keeps what is written on the server instead of publishing it, or has it published at a time. */
  saveDraft(publishAt?: string | null): Promise<void> {
    this.scheduling.set(false);
    return this.send({ status: 'draft', ...(publishAt ? { publishAt } : {}) }, (post) => {
      const said = post.publishAt
        ? `Scheduled for ${formatDate(post.publishAt, 'dateTime')}.`
        : 'Draft saved.';
      this.saved.set(said);
      return said;
    });
  }
  /** Goes on in the article editor with what is written here, as the same identity. */
  async toArticle(): Promise<void> {
    const draft = this.draft();
    this.workspaces.select(this.workspace()!.slug);
    if (await this.router.navigate(['/articles/new'], { state: { body: draft.body } })) {
      draft.clear();
      this.posts.keep(draft);
    }
  }
  /** Sends the draft as it is and empties the box. `done` answers with what to announce. */
  private async send(as: object, done: (post: Post) => string): Promise<void> {
    if (!this.ready()) return;
    const buffer = this.draft();
    const fields = this.fields();
    if (fields && fields.writing() !== buffer) return;
    this.saved.set('');
    buffer.busy.set(true);
    buffer.error.set('');
    try {
      // The workspace switcher is still available while alt text saves. Keep the exact
      // payload behind the retry key and never silently publish a draft under a new identity.
      const team = this.team();
      const space = this.space();
      const { thread, ...first } = buffer.content();
      const content = {
        authorId: this.workspace()!.externalId,
        ...first,
        audience: team ? 'team' : 'instance',
        ...(team ? { teamId: team } : {}),
        ...(space ? { spaceId: space.id } : {}),
        replyToId: this.replyTo(),
        quoteOfId: this.quoteOf()?.id ?? null,
        ...(this.starts() ? { replies: buffer.replies, quotes: buffer.quotes } : {}),
        ...(thread.length ? { thread } : {}),
        ...as,
      };
      const fingerprint = JSON.stringify(content);
      if (buffer.fingerprint !== fingerprint) {
        buffer.requestKey = crypto.randomUUID();
        buffer.fingerprint = fingerprint;
      }
      await fields?.saveAltText();
      if (this.destroyRef.destroyed) return;
      if (
        this.draft() !== buffer ||
        content.authorId !== this.workspace()?.externalId ||
        !this.workspace()?.canPublish ||
        content.replyToId !== this.replyTo() ||
        content.quoteOfId !== (this.quoteOf()?.id ?? null)
      ) {
        buffer.error.set('The posting context changed. Check who you’re posting as and try again.');
        return;
      }
      const post = await this.api.post<Post>('/posts', content, buffer.requestKey);
      // The server may have accepted this after navigation. Clear exactly the submitted draft.
      buffer.clear();
      buffer.replies = 'anyone';
      buffer.quotes = 'anyone';
      this.posts.keep(buffer);
      buffer.requestKey = crypto.randomUUID();
      if (this.destroyRef.destroyed || this.draft() !== buffer) return;
      this.announcer.announce(done(post));
    } catch (e) {
      buffer.error.set(errorMessage(e));
    } finally {
      buffer.busy.set(false);
    }
    // The Post button is disabled again now (the box is empty): keep the keyboard in the box.
    if (!buffer.error() && !this.destroyRef.destroyed && this.draft() === buffer) fields?.focus();
  }
}
