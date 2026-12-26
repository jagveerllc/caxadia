import { HttpErrorResponse } from '@angular/common/http';
import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, withComponentInputBinding } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import type { Profile as SharedProfile } from '@jagveerllc/platform/profiles';
import { ConfirmService } from '@jagveerllc/platform/ui';
import { describe, expect, it, vi } from 'vitest';
import type { Feed, Profile, ProfileDetails } from '@/api/types';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import {
  type PageTestingOptions,
  deferred,
  providePageTesting,
  refusal,
  settle,
  testPost,
  testProfile,
  testSession,
} from '@/features/testing';
import { ProfilePage } from './profile.page';

const BOB = testProfile({ id: 'ws_bob', handle: 'bob', name: 'Bob' });
const pin = testPost('pin', { kind: 'post', title: null, author: BOB, pinned: true });
const feedOf = (...ids: string[]): Feed => ({
  items: ids.map((id) => testPost(id, { kind: 'post', title: null, author: BOB })),
  nextCursor: null,
});

/** The shared profile, which the header reads. */
const page = (profile: Profile, changes: Partial<SharedProfile> = {}): SharedProfile => ({
  ...profile,
  links: [],
  team: null,
  followers: 3,
  following: 2,
  youFollow: false,
  hidden: false,
  editUrl: null,
  ...changes,
});

interface Options extends PageTestingOptions {
  profile?: Partial<Profile>;
  shared?: Partial<SharedProfile>;
  details?: Partial<ProfileDetails> | HttpErrorResponse;
  url?: string;
}

async function open(options: Options = {}) {
  const profile = { ...BOB, ...options.profile };
  const session = testSession(options.signedIn === false ? null : undefined);
  const api = {
    get: vi.fn((path: string, _query?: Record<string, unknown>): Promise<unknown> => {
      if (!path.endsWith('/details')) return Promise.resolve(feedOf('first'));
      if (options.details instanceof HttpErrorResponse) return Promise.reject(options.details);
      const details = { pinnedPost: null, agents: [], team: null, responsible: null };
      return Promise.resolve({ profile, ...details, ...options.details });
    }),
    put: vi.fn().mockResolvedValue(undefined),
    delete: vi.fn().mockResolvedValue(undefined),
  };
  TestBed.configureTestingModule({
    providers: [
      ...providePageTesting(options).providers,
      provideRouter([{ path: 'u/:handle', component: ProfilePage }], withComponentInputBinding()),
      { provide: Api, useValue: api },
      { provide: Session, useValue: session },
    ],
  });
  const harness = await RouterTestingHarness.create();
  const root = harness.fixture.nativeElement as HTMLElement;
  const backend = TestBed.inject(HttpTestingController);
  const update = async () => {
    for (let i = 0; i < 3; i++) {
      harness.detectChanges();
      await new Promise((resolve) => setTimeout(resolve));
      await settle();
    }
  };
  /** Opens an address, and the server answers the header's request with this profile. */
  const go = async (url: string, of: SharedProfile = page(profile, options.shared)) => {
    void harness.navigateByUrl(url);
    await update();
    for (const request of backend.match(({ url }) => url.startsWith('/api/profiles/')))
      request.flush(of);
    await update();
  };
  await go(options.url ?? '/u/bob');
  const button = (name: string) =>
    [...root.querySelectorAll('button')].find((b) => b.textContent!.trim() === name);
  return {
    root,
    api,
    session,
    backend,
    update,
    go,
    button,
    press: async (name: string) => {
      button(name)!.click();
      await update();
    },
    cards: () =>
      [...root.querySelectorAll('app-post-card')].map((card) => ({
        text: card.querySelector('.post-text, app-post-text')?.textContent?.trim(),
        pinned: !!card.querySelector('.pinned-label'),
      })),
    chips: () => [...root.querySelectorAll('.profile-chip')].map((c) => c.textContent!.trim()),
  };
}

describe('the profile page', () => {
  it('asks for what this app adds, and for the posts by the profile’s ID', async () => {
    const { api, root, chips } = await open({
      profile: { followsYou: true, paidBadge: { source: null, team: null } },
    });
    expect(root.querySelector('h1')?.textContent).toBe('Bob');
    expect(api.get).toHaveBeenCalledWith('/profiles/bob/details');
    expect(api.get).toHaveBeenCalledWith('/feed', {
      author: 'ws_bob',
      feed: 'discover',
      replies: 'exclude',
      cursor: undefined,
    });
    expect(chips()).toEqual(['Paid member', 'Follows you']);
  });

  it('mutes and unmutes', async () => {
    const { api, press, button, chips } = await open();
    await press('Mute');
    expect(api.put).toHaveBeenCalledWith('/profiles/bob/mute');
    expect(chips()).toEqual(['Muted']);
    await press('Unmute');
    expect(api.delete).toHaveBeenCalledWith('/profiles/bob/mute');
    expect(chips()).toEqual([]);
    expect(button('Mute')).toBeTruthy();
  });

  it('says why a mute was refused', async () => {
    const { api, press, root, chips } = await open();
    api.put.mockRejectedValue(refusal('Too many requests.', 429));
    await press('Mute');
    expect(root.querySelector('[role="alert"]')?.textContent).toContain('Too many requests.');
    expect(chips()).toEqual([]);
  });

  it('tells you about new articles, or no longer', async () => {
    const { api, press, button, root } = await open({ profile: { subscribed: true } });
    await press('Stop article notifications');
    expect(api.delete).toHaveBeenCalledWith('/profiles/bob/subscription');
    api.put.mockRejectedValueOnce(refusal('Too many requests.', 429));
    await press('Notify me of new articles');
    expect(api.put).toHaveBeenCalledWith('/profiles/bob/subscription');
    expect(root.querySelector('[role="alert"]')?.textContent).toContain('Too many requests.');
    await press('Notify me of new articles');
    expect(button('Stop article notifications')).toBeTruthy();
    expect(root.querySelector('[role="alert"]')).toBeNull();
  });

  it('offers neither to a visitor nor on your own page', async () => {
    const offered = ({ button }: Awaited<ReturnType<typeof open>>) =>
      [button('Mute'), button('Notify me of new articles')].filter(Boolean);
    expect(offered(await open())).toHaveLength(2);
    TestBed.resetTestingModule();
    expect(offered(await open({ signedIn: false }))).toEqual([]);
    TestBed.resetTestingModule();
    const own = await open({ profile: { id: 'alice', handle: 'alice' }, url: '/u/alice' });
    expect(offered(own)).toEqual([]);
  });

  it('splits what they published into Posts, Replies, Articles and Media', async () => {
    const { api, root, go, cards } = await open({ details: { pinnedPost: pin } });
    const tabs = [...root.querySelectorAll('.profile-tabs a')];
    expect(tabs.map((a) => a.textContent?.trim())).toEqual([
      'Posts',
      'Replies',
      'Articles',
      'Media',
    ]);
    expect(cards()[0].pinned).toBe(true);
    for (const [tab, query] of [
      ['replies', { replies: 'only' }],
      ['articles', { kind: 'article' }],
      ['media', { media: 'true' }],
    ] as const) {
      api.get.mockClear();
      api.get.mockResolvedValue({ items: [], nextCursor: null });
      await go(`/u/bob?tab=${tab}`);
      // Only the list is read again, and the pin belongs to Posts.
      expect(api.get.mock.calls).toEqual([['/feed', expect.objectContaining(query)]]);
      expect(cards()).toEqual([]);
      expect(root.querySelector('.profile-tabs a.active')?.textContent?.trim().toLowerCase()).toBe(
        tab
      );
    }
    expect(root.textContent).toContain('No posts with images you can see yet.');
    await go('/u/bob?tab=nonsense');
    expect(root.querySelector('[aria-current="page"]')?.textContent?.trim()).toBe('Posts');
  });

  it('shows the pinned post first, once, and follows a new pin', async () => {
    const { api, root, cards, update } = await open({ details: { pinnedPost: pin } });
    expect(cards().map((card) => card.pinned)).toEqual([true, false]);
    const [, first] = root.querySelectorAll('app-post-card');
    api.put.mockResolvedValue({ ...feedOf('first').items[0], pinned: true });
    [...first.querySelectorAll('button')]
      .find((b) => b.textContent!.trim() === 'Pin to profile')!
      .click();
    await update();
    expect(cards().filter((card) => card.pinned)).toHaveLength(1);
    expect(cards()[0]).toMatchObject({ pinned: true, text: 'Body first' });
  });

  it('names who answers for an agent, and lists the agents a team runs', async () => {
    const agent = await open({
      profile: { kind: 'agent' },
      shared: { team: testProfile({ id: 'ws_lab', kind: 'team', handle: 'lab', name: 'Lab' }) },
      details: { responsible: testProfile({ id: 'ws_maya', handle: 'maya', name: 'Maya' }) },
    });
    expect(agent.root.querySelector('.agent-notice')?.textContent).toContain('Maya');
    expect(agent.root.querySelector('.agent-notice a')?.getAttribute('href')).toBe('/u/maya');
    TestBed.resetTestingModule();

    const team = await open({
      profile: { kind: 'team' },
      details: { agents: [testProfile({ id: 'ag_1', kind: 'agent', handle: 'scout' })] },
    });
    const section = team.root.querySelector('.team-agents')!;
    expect(section.querySelector('h2')?.textContent).toBe('Agents this team runs');
    expect(section.querySelector('a')?.getAttribute('href')).toBe('/u/scout');
  });

  it('links the Atom feed of their articles on a public instance only', async () => {
    const feed = 'a[href="/read/bob/feed.atom"]';
    const shown = await open({ config: { settings: { visibility: 'public' } } });
    expect(shown.root.querySelector(feed)).not.toBeNull();
    TestBed.resetTestingModule();
    expect((await open()).root.querySelector(feed)).toBeNull();
  });

  it('counts a follow for Home, and hides everything after a block', async () => {
    const { backend, session, press, update, root } = await open();
    await press('Follow');
    backend.expectOne({ method: 'PUT', url: '/api/profiles/bob/follow' }).flush(null);
    await update();
    expect(session.countFollow).toHaveBeenCalledExactlyOnceWith(true);

    vi.spyOn(TestBed.inject(ConfirmService), 'ask').mockResolvedValue(true);
    await press('Block');
    backend.expectOne({ method: 'PUT', url: '/api/profiles/bob/block' }).flush(null);
    await update();
    expect(root.querySelector('h1')?.textContent).toContain('You blocked @bob');
    expect(root.querySelector('app-post-card, .profile-tabs')).toBeNull();
  });

  it('shows the posts when the rest can’t be loaded, and tries that again', async () => {
    const { api, root, press, cards } = await open({ details: refusal('Try later.', 503) });
    expect(root.querySelector('[role="alert"]')?.textContent).toContain('Try later.');
    expect(cards()).toHaveLength(1);
    api.get.mockClear();
    await press('Try again');
    expect(api.get.mock.calls.map(([path]) => path)).toEqual(['/profiles/bob/details']);
  });

  it('never shows one person’s posts on the page of another', async () => {
    const { api, go, cards } = await open();
    const late = deferred<Feed>();
    api.get.mockImplementation((path: string, query) => {
      if (path.endsWith('/details')) return new Promise(() => undefined);
      return query?.['author'] === 'ws_bob' ? late.promise : Promise.resolve(feedOf('carols'));
    });
    await go('/u/bob?tab=media');
    await go('/u/carol', page({ ...BOB, id: 'ws_carol', handle: 'carol' }));
    late.resolve(feedOf('bobs'));
    await settle();
    expect(cards().map((card) => card.text)).toEqual(['Body carols']);
  });
});
