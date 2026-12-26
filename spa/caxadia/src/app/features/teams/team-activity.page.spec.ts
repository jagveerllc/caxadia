import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, type Params } from '@angular/router';
import { BehaviorSubject, map } from 'rxjs';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { Api } from '@/core/api';
import {
  testWorkspace,
  deferred,
  personalWorkspace,
  providePageTesting,
  settle,
  testProfile,
} from '@/features/testing';
import type { ActivityEntry, ActivityPage, Workspace, WorkspaceDetail } from '@/api/types';
import { TeamActivityPage } from './team-activity.page';

const team: Workspace = testWorkspace({ id: 'team-a', slug: 'team-a', name: 'Team A' });
const viewerTeam: Workspace = testWorkspace({
  id: 'team-b',
  slug: 'team-b',
  name: 'Team B',
  role: 'Member',
  canManage: false,
});
const alice = testProfile({ id: 'alice', handle: 'alice', name: 'Alice' });
const bot = testProfile({
  id: 'bot',
  kind: 'agent',
  handle: 'research-bot',
  name: 'Research bot',
});
const published: ActivityEntry = {
  id: 'e2',
  createdAt: '2026-12-10T08:00:00Z',
  action: 'post.create',
  actor: bot,
  credential: { id: 'c1', kind: 'agent', name: 'Publisher' },
  target: {
    kind: 'post',
    id: 'p1',
    profile: null,
    post: { id: 'p1', kind: 'post', status: 'published', title: null, excerpt: 'A finding' },
    credential: null,
    role: null,
    revision: null,
  },
};
const created: ActivityEntry = {
  id: 'e1',
  createdAt: '2026-12-10T07:00:00Z',
  action: 'agent.create',
  actor: alice,
  credential: null,
  target: {
    kind: 'profile',
    id: 'bot',
    profile: bot,
    post: null,
    credential: null,
    role: null,
    revision: null,
  },
};
const detail: WorkspaceDetail = {
  workspace: team,
  members: [
    { profile: bot, role: 'Member' },
    { profile: alice, role: 'Owner' },
  ],
};

describe('TeamActivityPage', () => {
  const get = vi.fn();
  let query: BehaviorSubject<Params>;

  function configure(current: Workspace, params: Params = {}) {
    query = new BehaviorSubject<Params>(params);
    TestBed.configureTestingModule({
      providers: [
        ...providePageTesting({
          workspaces: [personalWorkspace, team, viewerTeam],
          current: current.slug,
        }).providers,
        { provide: Api, useValue: { get } },
        {
          provide: ActivatedRoute,
          useValue: { queryParamMap: query.pipe(map((p) => convertToParamMap(p))) },
        },
      ],
    });
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  }

  function activityCalls() {
    return get.mock.calls.filter(([path]) => path === '/workspaces/team-a/activity');
  }

  beforeEach(() => {
    vi.resetAllMocks();
    get.mockImplementation(async (path: string): Promise<ActivityPage | WorkspaceDetail> => {
      if (path === '/workspaces/team-a') return detail;
      if (path === '/workspaces/team-a/activity')
        return { items: [published, created], nextCursor: null };
      throw new Error(`Unexpected request: ${path}`);
    });
  });

  it('shows who did what, and through which credential', async () => {
    configure(team);
    const fixture = TestBed.createComponent(TeamActivityPage);
    fixture.detectChanges();
    await vi.waitFor(() => expect(fixture.componentInstance.items()).toHaveLength(2));
    fixture.detectChanges();
    expect(activityCalls()).toEqual([
      [
        '/workspaces/team-a/activity',
        {
          actors: undefined,
          actor: undefined,
          credential: undefined,
          cursor: undefined,
          limit: 50,
        },
      ],
    ]);
    const root = fixture.nativeElement as HTMLElement;
    const rows = [...root.querySelectorAll('[data-testid="activity-entry"]')];
    const text = (el: Element) => el.textContent!.replace(/\s+/g, ' ').trim();
    expect(text(rows[0].querySelector('p')!)).toBe('Research bot Agent published “A finding”');
    expect(rows[0].querySelector('a[href="/posts/p1"]')).not.toBeNull();
    expect(text(rows[0].querySelector('.muted')!)).toContain('with the API key “Publisher”');
    expect(
      rows[0].querySelector('[data-testid="activity-by-credential"]')?.getAttribute('href')
    ).toBe('/w/team-a/activity?credential=c1');
    expect(text(rows[1].querySelector('p')!)).toBe('Alice created the agent Research bot');
    // People first, then agents, in the member filter.
    const options = [...root.querySelectorAll('#activity-who option')].map((o) => text(o));
    expect(options).toEqual([
      'Everyone',
      'People',
      'Agents',
      'Alice @alice',
      'Research bot @research-bot',
    ]);
  });

  it('keeps its filter in the URL and asks for that', async () => {
    configure(team, { actors: 'agents' });
    const page = TestBed.runInInjectionContext(() => new TeamActivityPage());
    TestBed.tick();
    await vi.waitFor(() => expect(page.items()).toHaveLength(2));
    expect(activityCalls().at(-1)![1]).toMatchObject({ actors: 'agents', actor: undefined });
    expect(page.choice()).toBe('agents');

    query.next({ credential: 'c1' });
    await vi.waitFor(() =>
      expect(activityCalls().at(-1)![1]).toMatchObject({ credential: 'c1', actors: undefined })
    );
    expect(page.choice()).toBe('credential:c1');
    await vi.waitFor(() => expect(page.credentialLabel()).toBe('The API key “Publisher”'));

    const navigate = TestBed.inject(Router).navigate as ReturnType<typeof vi.fn>;
    page.choose('actor:bot');
    expect(navigate).toHaveBeenLastCalledWith(
      [],
      expect.objectContaining({ queryParams: { actor: 'bot' } })
    );
    page.choose('humans');
    expect(navigate).toHaveBeenLastCalledWith(
      [],
      expect.objectContaining({ queryParams: { actors: 'humans' } })
    );
    page.choose('');
    expect(navigate).toHaveBeenLastCalledWith(
      [],
      expect.objectContaining({ queryParams: { actors: null } })
    );
  });

  it('pages with the cursor and drops an answer for an earlier filter', async () => {
    configure(team);
    const first = deferred<ActivityPage>();
    get.mockImplementation(async (path: string, params?: Record<string, unknown>) => {
      if (path === '/workspaces/team-a') return detail;
      if (params?.['cursor'] === 'next') return { items: [created], nextCursor: null };
      if (params?.['actors'] === 'agents') return { items: [published], nextCursor: 'next' };
      return first.promise;
    });
    const page = TestBed.runInInjectionContext(() => new TeamActivityPage());
    TestBed.tick();
    query.next({ actors: 'agents' });
    await vi.waitFor(() => expect(page.items()).toEqual([published]));
    first.resolve({ items: [created], nextCursor: null });
    await settle();
    expect(page.items()).toEqual([published]);
    expect(page.list.cursor()).toBe('next');
    await page.list.more();
    expect(page.items()).toEqual([published, created]);
    expect(page.list.cursor()).toBeNull();
  });

  it('tells members who don’t manage the team that it isn’t theirs to see', async () => {
    configure(viewerTeam);
    const fixture = TestBed.createComponent(TeamActivityPage);
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    expect(get).not.toHaveBeenCalled();
    expect((fixture.nativeElement as HTMLElement).textContent).toContain(
      'Only the team’s Owners and Admins see its activity.'
    );
  });
});
