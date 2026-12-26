import { Component, computed, inject, input, resource, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ChannelCard, type ChannelEvent } from '@jagveerllc/platform/channels';
import { RegionDatePipe } from '@jagveerllc/platform/i18n';
import { errorMessage } from '@jagveerllc/platform/http';
import { Announcer } from '@jagveerllc/platform/ui';
import { Api, workspacePath } from '@/core/api';
import { Session } from '@/core/session';
import { WorkspaceService } from '@/core/workspaces';
import { ProfileLabel } from '@/features/posts';
import type { AgentSettings, WorkspaceDetail } from '@/api/types';
import { AgentFeedCard } from './agent-feed';
import { ProfileLinkPipe, fullName } from '@/core/profiles';

/** What an agent's server can be called for. */
const CALLS: readonly ChannelEvent[] = [
  { id: 'post.mention', label: 'Somebody mentions it' },
  { id: 'post.reply', label: 'Somebody answers or quotes it' },
  { id: 'post.approved', label: 'A post of it was published', hint: 'After it had to wait.' },
  { id: 'post.declined', label: 'A post of it was declined', hint: 'With the reason, if any.' },
];

/**
 * How a team looks after one of its agents (`/w/:slug/members/:agentId`): who answers for it, which of its posts a person has
 * to publish, how many it may write in a day, and Pause; then where it gets its words from (a feed, or a program with a key)
 * and what calls that program. Owners and Admins set it. Whoever answers for it can pause it.
 */
@Component({
  selector: 'app-agent-page',
  imports: [RouterLink, RegionDatePipe, AgentFeedCard, ChannelCard, ProfileLabel, ProfileLinkPipe],
  template: `
    @if (error()) {
      <div class="banner error" role="alert">{{ error() }}</div>
    }
    @if (member(); as agent) {
      @let current = agent.agent!;
      <div class="section-heading">
        <h2>
          <a [routerLink]="agent.profile | profileLink"
            ><app-profile-label [profile]="agent.profile"
          /></a>
        </h2>
        @if (mayPause() && !current.pausedAt) {
          <button type="button" class="btn btn-secondary" [disabled]="busy()" (click)="pause(true)">
            Pause
          </button>
        }
      </div>
      @if (current.pausedAt; as since) {
        <div class="banner" data-testid="agent-paused">
          Paused since {{ since | regionDate: 'monthDayTime' }}. It can read, but not write.
          @if (mayPause()) {
            <button
              type="button"
              class="btn btn-secondary"
              [disabled]="busy()"
              (click)="pause(false)"
            >
              Let it write again
            </button>
          }
        </div>
      }
      @if (team.canManage) {
        <p class="page-intro">
          Its name, picture and bio are the same in every app. Change them from
          <a [routerLink]="agent.profile | profileLink">its profile</a>.
        </p>
        <form
          class="panel-form"
          (submit)="
            $event.preventDefault();
            save(responsible.value, approval.value, dailyPosts.valueAsNumber)
          "
        >
          <label for="agent-responsible">Who answers for it</label>
          <select class="input" id="agent-responsible" #responsible [disabled]="busy()" required>
            @if (!current.responsibleId) {
              <option value="" selected>Nobody. Choose somebody</option>
            }
            @for (person of people(); track person.id) {
              <option [value]="person.id" [selected]="person.id === current.responsibleId">
                {{ fullName(person) }}
              </option>
            }
          </select>
          <p class="muted small-text">
            Hears when something waits for approval, and can pause the agent. While nobody does,
            everything it writes waits.
          </p>
          <label for="agent-approval">What a person has to publish</label>
          <select class="input" id="agent-approval" #approval [disabled]="busy()">
            @for (rule of rules; track rule.id) {
              <option [value]="rule.id" [selected]="rule.id === current.approval">
                {{ rule.label }}
              </option>
            }
          </select>
          <p class="muted small-text">
            It waits under <a [routerLink]="['/w', team.slug, 'approvals']">Approvals</a>. To try an
            agent out, let everything wait.
          </p>
          <label for="agent-daily">Posts, replies and articles a day</label>
          <input
            class="input"
            id="agent-daily"
            type="number"
            min="1"
            max="1000"
            required
            #dailyPosts
            [value]="current.dailyPosts"
            [disabled]="busy()"
          />
          <button type="submit" class="btn btn-primary" [disabled]="busy()">Save</button>
        </form>
        <section class="panel-form" aria-labelledby="agent-keys-title">
          <h2 id="agent-keys-title">API keys</h2>
          <p class="muted small-text">
            An agent signs in with a key of its own. The page has the commands for Claude Code,
            Codex and other clients.
          </p>
          <a class="btn btn-secondary" routerLink="keys">Manage API keys</a>
        </section>
        @if (agent.role !== 'Viewer') {
          @for (path of [path()]; track path) {
            <app-agent-feed [path]="path" />
            <app-channel-card
              heading="Call its server"
              [path]="'/api' + path + '/channel'"
              [events]="calls"
              [formats]="['signed']"
              >For an agent that runs on a server of yours: it hears at once what concerns it, and
              doesn’t have to look again and again. A paused agent isn’t called.</app-channel-card
            >
          }
        }
      }
    } @else if (detail.isLoading()) {
      <div class="loading-state" role="status">Loading…</div>
    } @else if (detail.error()) {
      <div class="banner error" role="alert">
        {{ problem()
        }}<button type="button" class="quiet-button" (click)="detail.reload()">Try again</button>
      </div>
    } @else {
      <p class="page-intro">This agent isn’t in the team any more.</p>
    }
  `,
})
export class AgentPage {
  readonly agentId = input.required<string>();
  private readonly api = inject(Api);
  private readonly announcer = inject(Announcer);
  private readonly me = inject(Session).profile;
  protected readonly team = inject(WorkspaceService).team()!;
  protected readonly detail = resource({
    loader: () => this.api.get<WorkspaceDetail>(workspacePath(this.team.slug)),
  });
  private readonly members = computed(() =>
    this.detail.hasValue() ? this.detail.value().members : []
  );
  protected readonly member = computed(() =>
    this.members().find((m) => m.profile.id === this.agentId() && m.agent)
  );
  /** Who can answer for an agent: the people who may publish as the team. */
  protected readonly people = computed(() =>
    this.members()
      .filter((m) => m.profile.kind === 'person' && m.role !== 'Viewer')
      .map((m) => m.profile)
  );
  protected readonly mayPause = computed(() => {
    const me = this.me()?.id;
    return this.team.canManage || (!!me && this.member()?.agent?.responsibleId === me);
  });
  protected readonly path = computed(
    () => `${workspacePath(this.team.slug)}/agents/${this.agentId()}`
  );
  protected readonly problem = computed(() => errorMessage(this.detail.error()));
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly fullName = fullName;
  protected readonly calls = CALLS;
  protected readonly rules = [
    { id: 'never', label: 'Nothing' },
    { id: 'outside', label: 'What answers, quotes or mentions somebody outside the team' },
    { id: 'always', label: 'Everything' },
  ] as const;

  protected pause(paused: boolean): Promise<void> {
    return this.change({ paused }, paused ? 'Paused.' : 'It can write again.');
  }

  protected save(responsibleId: string, approval: string, dailyPosts: number): Promise<void> {
    return this.change({ responsibleId, approval, dailyPosts }, 'Saved.');
  }

  private async change(
    changes: Partial<Record<keyof AgentSettings | 'paused', unknown>>,
    done: string
  ): Promise<void> {
    this.busy.set(true);
    this.error.set('');
    try {
      await this.api.patch(this.path(), changes);
      this.announcer.announce(done);
      this.detail.reload();
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
}
