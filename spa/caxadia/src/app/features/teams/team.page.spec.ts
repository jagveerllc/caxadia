import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { Api } from '@/core/api';
import { PageFields } from '@/core/page-fields';
import { Session } from '@/core/session';
import type { AgentSettings, Profile, Workspace, WorkspaceMember } from '@/api/types';
import {
  personalWorkspace,
  providePageTesting,
  settle,
  testProfile,
  testSession,
  testWorkspace,
} from '../testing';
import { TeamPage } from './team.page';

const team = testWorkspace({ id: 'a', slug: 'team-a', name: 'Team A', externalId: 'ws_a' });
const person = (id: string, kind: Profile['kind'] = 'person') =>
  testProfile({ id, kind, handle: id, name: id });
const looksAfter: AgentSettings = {
  approval: 'never',
  dailyPosts: 100,
  pausedAt: null,
  responsibleId: 'alice',
};
const members: WorkspaceMember[] = [
  { profile: person('alice'), role: 'Owner' },
  { profile: person('human'), role: 'Member' },
  { profile: person('bot', 'agent'), role: 'Member', agent: looksAfter },
  {
    profile: person('paused', 'agent'),
    role: 'Viewer',
    agent: { ...looksAfter, responsibleId: null, pausedAt: '2026-12-22T10:00:00Z' },
  },
];

describe('TeamPage', () => {
  const api = { get: vi.fn(), post: vi.fn(), patch: vi.fn(), delete: vi.fn() };

  async function render(current: Workspace = team) {
    for (const call of Object.values(api)) call.mockReset().mockResolvedValue(undefined);
    api.get.mockResolvedValue({ workspace: current, members });
    TestBed.configureTestingModule({
      providers: [
        ...providePageTesting({
          workspaces: [personalWorkspace, current],
          current: current.slug,
          config: { account: { manageWorkspace: 'https://account.example.org/workspace' } },
        }).providers,
        { provide: Api, useValue: api },
        {
          provide: Session,
          useValue: testSession({ profile: person('alice'), workspaces: [], followingCount: 0 }),
        },
      ],
    });
    const fixture = TestBed.createComponent(TeamPage);
    const show = async () => {
      fixture.detectChanges();
      await settle();
      fixture.detectChanges();
    };
    await show();
    const root = fixture.nativeElement as HTMLElement;
    const row = (id: string) => root.querySelector(`[data-testid="member-${id}"]`)!;
    const actions = (id: string) =>
      [...row(id).querySelectorAll('.menu-panel > *')].map((item) => item.textContent?.trim());
    const button = (text: string, within: Element = root) =>
      [...within.querySelectorAll('button')].find((b) => b.textContent?.trim() === text)!;
    return { root, row, actions, button, show };
  }

  beforeEach(() => vi.restoreAllMocks());

  it('says who is in the team, who answers for its agents, and which are paused', async () => {
    const { root, row } = await render();
    expect(api.get).toHaveBeenCalledWith('/workspaces/team-a');
    expect(row('alice').textContent).toContain('(you)');
    expect(row('bot').textContent).toContain('alice answers for it');
    expect(row('bot').textContent).not.toContain('Paused');
    expect(row('paused').textContent).toContain('Nobody answers for it');
    expect(row('paused').textContent).toContain('Paused');
    const manage = root.querySelector<HTMLAnchorElement>('[data-testid="manage-in-account"]')!;
    expect(manage.href).toContain('https://account.example.org/workspace');
    expect(new URL(manage.href).searchParams.get('workspace')).toBe('ws_a');
  });

  it('lets managers change agents only: people are managed in the account center', async () => {
    const { row, actions } = await render();
    expect(actions('human')).toEqual([]);
    expect(row('human').querySelector('select')).toBeNull();
    expect(actions('bot')).toEqual(['Settings', 'API keys', 'Remove from team']);
    expect(
      [...row('bot').querySelectorAll('.menu-panel a')].map((a) => a.getAttribute('href'))
    ).toEqual(['/w/team-a/members/bot', '/w/team-a/members/bot/keys']);
  });

  it('opens the settings to whoever answers for an agent, and shows others the list', async () => {
    const { root, actions } = await render({ ...team, role: 'Member', canManage: false });
    expect(actions('bot')).toEqual(['Settings']);
    expect(actions('paused')).toEqual([]);
    expect(root.querySelector('select')).toBeNull();
    expect(root.textContent).not.toContain('Connect an agent');
  });

  it('publishes as the team when the role may', async () => {
    const { button } = await render();
    const write = vi.spyOn(TestBed.inject(PageFields), 'write').mockResolvedValue(undefined);
    button('Publish as team').click();
    expect(write).toHaveBeenCalledWith('team-a');
    TestBed.resetTestingModule();
    const viewer = await render({ ...team, role: 'Viewer', canPublish: false });
    expect(viewer.button('Publish as team').disabled).toBe(true);
  });

  it('changes an agent’s role and shows the role it has until then', async () => {
    const { root, show } = await render();
    const menu = root.querySelector<HTMLSelectElement>('#role-bot')!;
    expect([...menu.options].map((option) => option.value)).toEqual(['Member', 'Viewer']);
    menu.value = 'Viewer';
    menu.dispatchEvent(new Event('change'));
    expect(menu.value).toBe('Member');
    await show();
    expect(api.patch).toHaveBeenCalledWith('/workspaces/team-a/agents/bot', { role: 'Viewer' });
    expect(api.get.mock.calls.filter(([path]) => path === '/workspaces/team-a')).toHaveLength(2);
  });

  it('asks before it removes an agent, and says when it couldn’t', async () => {
    const { root, row, button, show } = await render();
    button('Remove from team', row('bot')).click();
    await show();
    const dialog = root.querySelector('app-confirm-dialog')!;
    expect(dialog.textContent).toContain('Remove bot?');
    expect(api.delete).not.toHaveBeenCalled();
    api.delete.mockRejectedValue(new Error('It didn’t work'));
    button('Remove', dialog).click();
    await show();
    expect(api.delete).toHaveBeenCalledWith('/workspaces/team-a/agents/bot');
    expect(root.querySelector('app-confirm-dialog')).toBeNull();
    expect(root.querySelector('[role="alert"]')).not.toBeNull();
  });

  it('goes on to the keys of a new agent, or to its feed', async () => {
    const { root, show } = await render();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    api.post.mockResolvedValue(person('new', 'agent'));
    const type = (id: string, value: string) => {
      const field = root.querySelector<HTMLInputElement>(id)!;
      field.value = value;
      field.dispatchEvent(new Event('input'));
    };
    type('#agent-name', 'Scout');
    type('#agent-handle', 'Scout-bot');
    await show();
    root.querySelector('form')!.dispatchEvent(new Event('submit'));
    await show();
    expect(api.post).toHaveBeenCalledWith('/workspaces/team-a/agents', {
      handle: 'scout-bot',
      name: 'Scout',
    });
    expect(navigate).toHaveBeenLastCalledWith(['/w', 'team-a', 'members', 'new', 'keys']);

    const source = root.querySelector<HTMLSelectElement>('#agent-source')!;
    source.value = 'feed';
    source.dispatchEvent(new Event('change'));
    root.querySelector('form')!.dispatchEvent(new Event('submit'));
    await show();
    expect(navigate).toHaveBeenLastCalledWith(['/w', 'team-a', 'members', 'new'], {
      fragment: 'feed',
    });
  });
});
