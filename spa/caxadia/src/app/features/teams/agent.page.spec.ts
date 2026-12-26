import { TestBed } from '@angular/core/testing';
import { HttpTestingController } from '@angular/common/http/testing';
import { describe, expect, it, vi } from 'vitest';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import type { AgentFeed, AgentSettings, Profile, Workspace } from '@/api/types';
import {
  personalWorkspace,
  providePageTesting,
  settle,
  testProfile,
  testSession,
  testWorkspace,
} from '../testing';
import { AgentKeysPage } from './agent-keys.page';
import { AgentPage } from './agent.page';

const team = testWorkspace({ id: 'a', slug: 'team-a', name: 'Team A' });
const person = (id: string, kind: Profile['kind'] = 'person') =>
  testProfile({ id, kind, handle: id, name: id });
const settings: AgentSettings = {
  approval: 'never',
  dailyPosts: 100,
  pausedAt: null,
  responsibleId: 'bob',
};

describe('an agent of a team', () => {
  const api = { get: vi.fn(), post: vi.fn(), patch: vi.fn(), put: vi.fn(), delete: vi.fn() };

  async function render(
    page: typeof AgentPage | typeof AgentKeysPage,
    {
      current = team,
      agent = settings,
      me = 'alice',
      id = 'bot',
      role = 'Member',
      feed = null,
    }: Partial<{
      current: Workspace;
      agent: AgentSettings;
      me: string;
      id: string;
      role: string;
      feed: AgentFeed | null;
    }> = {}
  ) {
    for (const call of Object.values(api)) call.mockReset().mockResolvedValue(undefined);
    const detail = {
      workspace: current,
      members: [
        { profile: person('alice'), role: 'Owner' },
        { profile: person('bob'), role: 'Member' },
        { profile: person('viewer'), role: 'Viewer' },
        { profile: person('bot', 'agent'), role, agent },
      ],
    };
    api.get.mockImplementation(async (path: string) =>
      path.endsWith('/credentials') ? { items: [] } : path.endsWith('/feed') ? feed : detail
    );
    TestBed.configureTestingModule({
      providers: [
        ...providePageTesting({
          workspaces: [personalWorkspace, current],
          current: current.slug,
        }).providers,
        { provide: Api, useValue: api },
        {
          provide: Session,
          useValue: testSession({ profile: person(me), workspaces: [], followingCount: 0 }),
        },
      ],
    });
    const fixture = TestBed.createComponent<AgentPage | AgentKeysPage>(page);
    fixture.componentRef.setInput('agentId', id);
    const show = async () => {
      fixture.detectChanges();
      await settle();
      fixture.detectChanges();
    };
    await show();
    const root = fixture.nativeElement as HTMLElement;
    const button = (text: string) =>
      [...root.querySelectorAll('button')].find((b) => b.textContent?.trim() === text)!;
    return { root, button, show };
  }

  const details = () => api.get.mock.calls.filter(([path]) => path === '/workspaces/team-a');

  it('has who answers for it, what a person publishes, and how much it writes', async () => {
    const { root, button, show } = await render(AgentPage);
    const responsible = root.querySelector<HTMLSelectElement>('#agent-responsible')!;
    expect([...responsible.options].map((o) => o.value)).toEqual(['alice', 'bob']);
    expect(responsible.value).toBe('bob');
    responsible.value = 'alice';
    root.querySelector<HTMLSelectElement>('#agent-approval')!.value = 'outside';
    root.querySelector<HTMLInputElement>('#agent-daily')!.value = '20';
    button('Save').click();
    await show();
    expect(api.patch).toHaveBeenCalledWith('/workspaces/team-a/agents/bot', {
      responsibleId: 'alice',
      approval: 'outside',
      dailyPosts: 20,
    });
    expect(details()).toHaveLength(2);
  });

  it('asks for somebody when nobody answers for it', async () => {
    const { root } = await render(AgentPage, { agent: { ...settings, responsibleId: null } });
    const responsible = root.querySelector<HTMLSelectElement>('#agent-responsible')!;
    expect(responsible.selectedOptions[0].textContent).toContain('Nobody');
    expect(responsible.checkValidity()).toBe(false);
  });

  it('is paused and let go again by whoever answers for it', async () => {
    const member = { ...team, role: 'Member', canManage: false } as Workspace;
    const { root, button } = await render(AgentPage, { current: member, me: 'bob' });
    expect(root.querySelector('form')).toBeNull();
    button('Pause').click();
    await settle();
    expect(api.patch).toHaveBeenCalledWith('/workspaces/team-a/agents/bot', { paused: true });

    TestBed.resetTestingModule();
    const agent = { ...settings, pausedAt: '2026-12-22T10:00:00Z' };
    const paused = await render(AgentPage, { current: member, me: 'bob', agent });
    expect(paused.root.textContent).toContain('It can read, but not write.');
    paused.button('Let it write again').click();
    await settle();
    expect(api.patch).toHaveBeenCalledWith('/workspaces/team-a/agents/bot', { paused: false });
  });

  it('leads to its profile for its name and picture, which are the same in every app', async () => {
    const { root } = await render(AgentPage);
    const link = root.querySelector('.page-intro a');
    expect(link?.textContent).toBe('its profile');
    expect(link?.getAttribute('href')).toBe('/u/bot');
  });

  it('follows a feed, says how that goes, and stops', async () => {
    const { root, button, show } = await render(AgentPage);
    const address = root.querySelector<HTMLInputElement>('#agent-feed')!;
    expect(root.querySelector('[data-testid="agent-feed-state"]')).toBeNull();
    address.value = ' https://harbour.example/blog ';
    root.querySelector<HTMLSelectElement>('#agent-feed-audience')!.value = 'team';
    const feed: AgentFeed = {
      url: 'https://harbour.example/feed.xml',
      title: 'Harbour notes',
      audience: 'team',
      checkedAt: '2026-12-22T10:00:00Z',
      postedAt: null,
      error: null,
    };
    api.put.mockResolvedValue(feed);
    button('Follow the feed').click();
    await show();
    expect(api.put).toHaveBeenCalledWith('/workspaces/team-a/agents/bot/feed', {
      url: 'https://harbour.example/blog',
      audience: 'team',
    });
    expect(root.querySelector('[data-testid="agent-feed-state"]')?.textContent).toContain(
      'Harbour notes'
    );
    expect(address.value).toBe('https://harbour.example/feed.xml');

    api.put.mockRejectedValue(new Error('There is no feed at this address.'));
    root.querySelector<HTMLButtonElement>('app-agent-feed [type="submit"]')!.click();
    await show();
    expect(root.querySelector('app-agent-feed [role="alert"]')).not.toBeNull();
    expect(address.value).toBe('https://harbour.example/feed.xml');

    button('Stop following').click();
    await show();
    expect(api.delete).toHaveBeenCalledWith('/workspaces/team-a/agents/bot/feed');
    expect(root.querySelector('[data-testid="agent-feed-state"]')).toBeNull();
    expect(address.value).toBe('');
  });

  it('says why nothing came of the last look at the feed', async () => {
    const { root, show } = await render(AgentPage, {
      feed: {
        url: 'https://harbour.example/feed.xml',
        title: 'Harbour notes',
        audience: 'instance',
        checkedAt: '2026-12-22T10:00:00Z',
        postedAt: '2026-12-21T10:00:00Z',
        error: 'The address doesn’t answer.',
      },
    });
    await show();
    expect(root.querySelector('app-agent-feed .banner')?.textContent).toBe(
      'The address doesn’t answer.'
    );
  });

  it('has its server called, but neither that nor a feed when it only reads', async () => {
    const { root, show } = await render(AgentPage);
    TestBed.inject(HttpTestingController)
      .expectOne('/api/workspaces/team-a/agents/bot/channel')
      .flush(null, { status: 204, statusText: 'No Content' });
    await show();
    expect(root.querySelectorAll('[data-testid^="channel-event-"]')).toHaveLength(4);
    expect(root.querySelector('app-channel-card')?.textContent).not.toContain('Slack');

    TestBed.resetTestingModule();
    const viewer = await render(AgentPage, { role: 'Viewer' });
    expect(viewer.root.querySelector('app-channel-card')).toBeNull();
    expect(viewer.root.querySelector('app-agent-feed')).toBeNull();
  });

  it('says so when it left the team', async () => {
    const { root } = await render(AgentPage, { id: 'gone' });
    expect(root.textContent).toContain('This agent isn’t in the team any more.');
  });

  it('has its keys on the page that every key has', async () => {
    const { root, show } = await render(AgentKeysPage);
    await show();
    expect(api.get).toHaveBeenCalledWith('/workspaces/team-a/agents/bot/credentials');
    expect(root.textContent).toContain('bot · Team A');

    api.post.mockResolvedValue({ secret: 'cax_secret' });
    root.querySelector<HTMLButtonElement>('[data-testid="new-api-key"]')!.click();
    await show();
    const name = root.querySelector<HTMLInputElement>('[data-testid="api-key-name"]')!;
    name.value = 'Publisher';
    name.dispatchEvent(new Event('input'));
    root.querySelector<HTMLInputElement>('[data-testid="api-key-permission-post"]')!.click();
    root.querySelector<HTMLButtonElement>('[data-testid="create-api-key"]')!.click();
    await show();
    expect(api.post).toHaveBeenCalledWith('/workspaces/team-a/agents/bot/credentials', {
      name: 'Publisher',
      scopes: ['read', 'post'],
      expiresInDays: 30,
    });
    const secret = root.querySelector<HTMLInputElement>('[data-testid="api-key-value"]')!;
    expect(secret.value).toBe('cax_secret');
  });

  it('keeps the keys from everybody who doesn’t manage the team', async () => {
    const member = { ...team, role: 'Member', canManage: false } as Workspace;
    const { root } = await render(AgentKeysPage, { current: member });
    expect(root.querySelector('app-api-keys')).toBeNull();
    expect(root.textContent).toContain('Only the team’s Owners and Admins');
  });
});
