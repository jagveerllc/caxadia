import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { ConfirmService } from '@jagveerllc/platform/ui';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { Api } from '@/core/api';
import { rememberInvite, takeInvite } from '@/core/space-invite';
import { Session } from '@/core/session';
import type { Profile, Space } from '@/api/types';
import {
  personalWorkspace,
  providePageTesting,
  refusal,
  settle,
  teamWorkspace,
  testPost,
  testProfile,
  testSession,
} from '../testing';
import { SpaceForm } from './space-form';
import { SpaceLayout } from './space.layout';
import { SpaceMembersPage } from './space-members.page';
import { SpacePostsPage } from './space-posts.page';

const space = (overrides: Partial<Space> = {}): Space => ({
  id: 'garden-id',
  slug: 'garden',
  name: 'Garden',
  description: '',
  rules: '',
  access: 'open',
  allowAgents: true,
  memberCount: 2,
  createdAt: '2026-12-22T12:00:00Z',
  role: null,
  canModerate: false,
  canManage: false,
  hidden: false,
  ...overrides,
});
const bob = testProfile({ id: 'ws_bob', handle: 'bob', name: 'Bob' });

describe('Spaces', () => {
  const api = { get: vi.fn(), post: vi.fn(), put: vi.fn(), patch: vi.fn(), delete: vi.fn() };
  const confirm = { ask: vi.fn() };
  let shown: Space;
  let people: Profile[];

  beforeEach(() => {
    for (const mock of Object.values(api)) mock.mockReset();
    confirm.ask.mockReset().mockResolvedValue(true);
    [shown, people] = [space(), []];
    api.get.mockImplementation((path: string) =>
      Promise.resolve(
        path === '/spaces/garden'
          ? shown
          : { items: path === '/feed' ? [] : people, nextCursor: null }
      )
    );
    TestBed.configureTestingModule({
      providers: [
        ...providePageTesting({
          workspaces: [personalWorkspace, teamWorkspace],
          current: personalWorkspace.slug,
        }).providers,
        { provide: Api, useValue: api },
        { provide: ConfirmService, useValue: confirm },
        { provide: Session, useValue: testSession() },
        provideRouter([
          {
            path: 's/:slug',
            component: SpaceLayout,
            children: [
              { path: '', pathMatch: 'full', component: SpacePostsPage },
              { path: 'members', component: SpaceMembersPage },
            ],
          },
        ]),
      ],
    });
  });

  async function open(url: string) {
    const harness = await RouterTestingHarness.create(url);
    const show = async () => {
      for (let i = 0; i < 2; i++) {
        await settle();
        harness.detectChanges();
      }
    };
    await show();
    const root = harness.routeNativeElement!;
    const buttons = () =>
      [...root.querySelectorAll('.page-heading button, .people-results button')].map((button) =>
        button.textContent?.replace(/\s+/g, ' ').trim()
      );
    const press = async (label: string) => {
      const found = [...root.querySelectorAll('button')].find(
        (button) => button.textContent?.replace(/\s+/g, ' ').trim() === label
      );
      found!.click();
      await show();
    };
    return { root, show, buttons, press };
  }

  it('lets people join, and write once they are in', async () => {
    const { root, show, buttons, press } = await open('/s/garden');
    expect(buttons()).toEqual(['Join']);
    expect(root.querySelector('app-composer')).toBeNull();
    api.put.mockResolvedValue(space({ role: 'member' }));
    await press('Join');
    expect(api.put).toHaveBeenCalledWith('/spaces/garden/membership', { invite: undefined });
    expect(buttons()).toEqual(['Leave']);

    api.post.mockResolvedValue(
      testPost('p1', {
        kind: 'post',
        title: null,
        space: { id: 'garden-id', slug: 'garden', name: 'Garden', joined: true },
      })
    );
    const box = root.querySelector<HTMLTextAreaElement>('#post-body')!;
    box.value = 'Tomatoes';
    box.dispatchEvent(new Event('input'));
    await show();
    root.querySelector('form')!.dispatchEvent(new Event('submit'));
    await show();
    expect(api.post.mock.calls[0][1]).toMatchObject({
      authorId: personalWorkspace.externalId,
      spaceId: 'garden-id',
    });
    expect(root.querySelector('.post-body')?.textContent).toContain('Body p1');
  });

  it('says how somebody gets into a closed one', async () => {
    shown = space({ access: 'request' });
    const { root, buttons, press } = await open('/s/garden');
    expect(buttons()).toEqual(['Ask to join']);
    expect(root.textContent).toContain('Only members read what is written here.');
    expect(api.get).not.toHaveBeenCalledWith('/feed', expect.anything());
    api.put.mockResolvedValue(space({ access: 'request', role: 'asked' }));
    await press('Ask to join');
    expect(buttons()).toEqual(['Cancel request']);
    expect(root.textContent).toContain('A moderator has to let you in.');
  });

  it('uses the private invitation only once in the correct Space after sign-in', async () => {
    const code = 'aa11bb22cc33dd44ee55ff66';
    const ref = rememberInvite('/s/garden', code);
    expect(ref).toBeTruthy();
    expect(ref).not.toContain(code);
    expect(takeInvite('/s/other', ref)).toBeNull();
    const { buttons } = await open('/s/garden?joining=' + ref);
    expect(TestBed.inject(Router).url).toBe('/s/garden');
    expect(api.get).toHaveBeenCalledWith('/spaces/garden', {}, { 'X-Caxadia-Invite': code });
    expect(buttons()).toEqual(['Join']);
    expect(takeInvite('/s/garden', ref)).toBeNull();
  });

  it('takes the code of a link along', async () => {
    shown = space({ access: 'request' });
    const code = 'aa11bb22cc33dd44ee55ff66';
    const { buttons, press, root } = await open('/s/garden#invite=' + code);
    expect(TestBed.inject(Router).url).toBe('/s/garden');
    expect(root.querySelector('nav a[href*="invite"]')).toBeNull();
    expect(api.get).toHaveBeenCalledWith('/spaces/garden', {}, { 'X-Caxadia-Invite': code });
    expect(buttons()).toEqual(['Join']);
    api.put.mockResolvedValue(space({ access: 'request', role: 'member' }));
    await press('Join');
    expect(api.put).toHaveBeenCalledWith('/spaces/garden/membership', { invite: code });
  });

  it('offers nothing to whoever was removed', async () => {
    shown = space({ role: 'removed' });
    expect((await open('/s/garden')).buttons()).toEqual([]);
  });

  it('shows a deleted one to its owner, who can restore it', async () => {
    shown = space({ role: 'moderator', canManage: true, deletedAt: '2026-12-22T12:00:00Z' });
    const { root, press } = await open('/s/garden');
    expect(root.querySelector('nav')).toBeNull();
    api.post.mockResolvedValue(space({ role: 'moderator', canManage: true, canModerate: true }));
    await press('Restore');
    expect(api.post).toHaveBeenCalledWith('/spaces/garden/restore');
    expect([...root.querySelectorAll('nav a')].map((a) => a.textContent?.trim())).toEqual([
      'Posts',
      'About',
      'Members',
      'Settings',
    ]);
  });

  it('lets moderators decide who gets in', async () => {
    shown = space({ access: 'request', role: 'moderator', canModerate: true, askedCount: 1 });
    people = [bob];
    const { root, buttons, press } = await open('/s/garden/members');
    expect(api.get).toHaveBeenCalledWith('/spaces/garden/members', {
      role: 'asked',
      cursor: undefined,
    });
    expect(buttons()).toEqual(['Leave', 'Let in Bob', 'Decline Bob']);
    await press('Let in Bob');
    expect(api.put).toHaveBeenCalledWith('/spaces/garden/members/ws_bob', { role: 'member' });
    expect(root.textContent).toContain('Nobody asks to join.');

    // Who chooses the moderators manages the Space.
    await press('Members');
    expect(buttons()).toEqual(['Leave', 'Remove Bob']);
    confirm.ask.mockResolvedValue(false);
    await press('Remove Bob');
    expect(api.delete).not.toHaveBeenCalled();
    confirm.ask.mockResolvedValue(true);
    await press('Remove Bob');
    expect(api.delete).toHaveBeenCalledWith('/spaces/garden/members/ws_bob');
  });

  it('shows members nothing to decide', async () => {
    shown = space({ role: 'member' });
    people = [bob];
    const { root, buttons } = await open('/s/garden/members');
    expect(buttons()).toEqual(['Leave']);
    expect(
      [...root.querySelectorAll('.authors-filter button')].map((b) => b.textContent?.trim())
    ).toEqual(['Members', 'Moderators']);
  });

  async function form(changed: Space | null = null) {
    const fixture = TestBed.createComponent(SpaceForm);
    fixture.componentRef.setInput('space', changed);
    const show = async () => {
      fixture.detectChanges();
      await settle();
      fixture.detectChanges();
    };
    await show();
    const root = fixture.nativeElement as HTMLElement;
    const write = async (id: string, text: string) => {
      const field = root.querySelector<HTMLInputElement>(`#${id}`)!;
      field.value = text;
      field.dispatchEvent(new Event('input'));
      await show();
    };
    const send = async () => {
      root.querySelector('form')!.dispatchEvent(new Event('submit'));
      await show();
    };
    return { root, show, write, send };
  }

  it('suggests an address until it is written by hand', async () => {
    const { root, write, send } = await form();
    const slug = () => root.querySelector<HTMLInputElement>('#space-slug')!.value;
    await write('space-name', 'Balcony gardeners');
    expect(slug()).toBe('balcony-gardeners');
    await write('space-slug', 'garden');
    api.post.mockResolvedValue(space());
    await send();
    expect(api.post).toHaveBeenCalledWith('/spaces', {
      name: 'Balcony gardeners',
      slug: 'garden',
      description: '',
      rules: '',
      access: 'open',
      allowAgents: true,
      workspaceId: undefined,
    });
  });

  it('says what is in the way', async () => {
    const { root, write, send } = await form();
    await write('space-name', 'Garden');
    api.post.mockRejectedValue(refusal('Your plan includes 1 Space.', 402));
    await send();
    expect(root.querySelector('[role="alert"]')?.textContent).toContain(
      'Your plan includes 1 Space.'
    );
  });

  it('warns before what everyone reads is closed', async () => {
    const { root, show, send } = await form(space({ canManage: true }));
    expect(root.querySelector('#space-slug')).toBeNull();
    root.querySelectorAll<HTMLInputElement>('input[type="radio"]')[1].click();
    await show();
    expect(root.querySelector('[role="status"]')?.textContent).toContain(
      'Everything in it is only for its members then'
    );
    api.patch.mockResolvedValue(space({ access: 'request' }));
    await send();
    expect(api.patch.mock.calls[0]).toEqual([
      '/spaces/garden',
      expect.objectContaining({ access: 'request' }),
    ]);
  });
});
