import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, Router } from '@angular/router';
import { BehaviorSubject } from 'rxjs';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { Preferences } from '@jagveerllc/platform/preferences';
import { Announcer } from '@jagveerllc/platform/ui';
import { Api } from '@/core/api';
import { FEED_AUTHORS } from '@/core/preferences';
import { Session } from '@/core/session';
import {
  deferred,
  personalWorkspace,
  providePageTesting,
  settle,
  teamWorkspace,
  testPost,
  testProfile,
  testSession,
} from '@/features/testing';
import type { Feed, Me } from '@/api/types';
import { FeedPage, NEW_POSTS_POLL_MS } from './feed.page';

describe('FeedPage', () => {
  let api: { get: ReturnType<typeof vi.fn> };
  let data: BehaviorSubject<Record<string, unknown>>;
  let queryParams: BehaviorSubject<ReturnType<typeof convertToParamMap>>;

  beforeEach(() => {
    localStorage.clear();
    api = { get: vi.fn() };
    data = new BehaviorSubject<Record<string, unknown>>({});
    queryParams = new BehaviorSubject(convertToParamMap({}));
    TestBed.configureTestingModule({
      providers: [
        ...providePageTesting().providers,
        { provide: Api, useValue: api },
        { provide: Session, useValue: testSession() },
        {
          provide: ActivatedRoute,
          useValue: { data, queryParamMap: queryParams },
        },
      ],
    });
  });

  afterEach(() => localStorage.clear());

  // The feed race: a post published while the first page loads used to
  // vanish when the page arrived, until a refresh.
  it('keeps a post published while the first page loads, once, on top', async () => {
    const first = deferred<Feed>();
    api.get.mockReturnValueOnce(first.promise);
    const page = TestBed.runInInjectionContext(() => new FeedPage());
    await settle();
    expect(page.loading()).toBe(true);

    const mine = testPost('mine', { kind: 'post', title: null });
    page.onPublished(mine);
    first.resolve({ items: [testPost('older', { kind: 'post' })], nextCursor: null });
    await settle();
    expect(page.items().map((p) => p.id)).toEqual(['mine', 'older']);

    // A later load that already has it shows it once, where the server puts it.
    api.get.mockResolvedValueOnce({
      items: [testPost('newer'), mine, testPost('older')],
      nextCursor: null,
    });
    await page.load();
    expect(page.items().map((p) => p.id)).toEqual(['newer', 'mine', 'older']);
  });

  it('replaces the list on a refresh and appends the next page without duplicates', async () => {
    api.get.mockResolvedValueOnce({ items: [testPost('a'), testPost('b')], nextCursor: 'c1' });
    const page = TestBed.runInInjectionContext(() => new FeedPage());
    await settle();
    expect(page.items().map((p) => p.id)).toEqual(['a', 'b']);

    api.get.mockResolvedValueOnce({ items: [testPost('b'), testPost('c')], nextCursor: null });
    await page.list.more();
    expect(page.items().map((p) => p.id)).toEqual(['a', 'b', 'c']);
    expect(api.get).toHaveBeenLastCalledWith('/feed', {
      feed: 'following',
      cursor: 'c1',
      authors: undefined,
    });

    api.get.mockResolvedValueOnce({ items: [testPost('d')], nextCursor: null });
    await page.load();
    expect(page.items().map((p) => p.id)).toEqual(['d']);
  });

  it('keeps posts by people or by agents, and remembers the choice', async () => {
    api.get.mockResolvedValue({ items: [], nextCursor: null });
    const fixture = TestBed.createComponent(FeedPage);
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    const buttons = () => [...root.querySelectorAll<HTMLButtonElement>('.authors-filter button')];
    expect(buttons().map((b) => b.textContent?.trim())).toEqual(['Everyone', 'People', 'Agents']);
    expect(buttons()[0].getAttribute('aria-pressed')).toBe('true');

    buttons()[1].click();
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    expect(api.get).toHaveBeenLastCalledWith('/feed', {
      feed: 'following',
      cursor: undefined,
      authors: 'humans',
    });
    expect(buttons()[1].getAttribute('aria-pressed')).toBe('true');
    expect(root.querySelector('.empty-state h2')?.textContent?.trim()).toBe(
      'Nothing from people here yet.'
    );
    expect(root.querySelector('.empty-state a')).toBeNull();
    root.querySelector<HTMLButtonElement>('.empty-state button')!.click();
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    expect(buttons()[0].getAttribute('aria-pressed')).toBe('true');
    expect(root.querySelector('.empty-state a')?.textContent).toContain('Explore the network');
    buttons()[1].click();
    fixture.detectChanges();
    await settle();

    // A new page starts from the remembered choice.
    const again = TestBed.runInInjectionContext(() => new FeedPage());
    await settle();
    expect(again.authors()).toBe('humans');
    void TestBed.inject(Preferences).set(FEED_AUTHORS, 'all');
    TestBed.tick();
    await settle();
    expect(api.get).toHaveBeenLastCalledWith('/feed', {
      feed: 'following',
      cursor: undefined,
      authors: undefined,
    });
  });
  // Explore shows top-level posts unless its reader asks for replies too.
  it('shows Explore without replies by default, and remembers Posts & replies', async () => {
    data.next({ feed: 'discover' });
    api.get.mockResolvedValue({ items: [], nextCursor: null });
    const fixture = TestBed.createComponent(FeedPage);
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    const buttons = () => [...root.querySelectorAll<HTMLButtonElement>('.replies-filter button')];
    expect(buttons().map((b) => b.textContent?.trim())).toEqual(['Posts', 'Posts & replies']);
    expect(buttons()[0].getAttribute('aria-pressed')).toBe('true');
    expect(api.get).toHaveBeenCalledWith('/feed', expect.objectContaining({ replies: 'exclude' }));

    buttons()[1].click();
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    expect(api.get).toHaveBeenCalledWith(
      '/feed',
      expect.objectContaining({ feed: 'discover', replies: undefined })
    );
    expect(buttons()[1].getAttribute('aria-pressed')).toBe('true');

    // Home has no such switch and asks for replies as before.
    data.next({});
    await settle();
    fixture.detectChanges();
    expect(root.querySelector('.replies-filter')).toBeNull();
    expect(api.get).toHaveBeenLastCalledWith(
      '/feed',
      expect.objectContaining({ replies: undefined })
    );
  });

  it('folds what an agent wrote in a row in Explore, and opens it', async () => {
    const bot = testProfile({ id: 'bot', kind: 'agent', name: 'Harbour bot' });
    const items = [
      ...['b1', 'b2', 'b3'].map((id) => testPost(id, { author: bot })),
      testPost('mine'),
    ];
    data.next({ feed: 'discover' });
    api.get.mockImplementation((path: string) =>
      Promise.resolve(path === '/feed' ? { items, nextCursor: null } : { items: [] })
    );
    const fixture = TestBed.createComponent(FeedPage);
    const show = async () => {
      fixture.detectChanges();
      await settle();
      fixture.detectChanges();
    };
    await show();
    const root = fixture.nativeElement as HTMLElement;
    const more = root.querySelector<HTMLButtonElement>('.more-by-agent')!;
    expect(root.querySelectorAll('app-post-card')).toHaveLength(2);
    expect(more.textContent?.trim()).toBe('Show 2 more by Harbour bot');
    more.click();
    await show();
    expect(root.querySelectorAll('app-post-card')).toHaveLength(4);
    expect(more.textContent?.trim()).toBe('Hide 2 more by Harbour bot');

    data.next({ feed: 'following' });
    await show();
    expect(root.querySelectorAll('app-post-card')).toHaveLength(4);
    expect(root.querySelector('.more-by-agent')).toBeNull();
  });

  it('shows the three closest profiles above search results, and leads to the others', async () => {
    data.next({ feed: 'discover' });
    const profiles = [1, 2, 3, 4].map((i) => testProfile({ id: String(i) }));
    api.get.mockImplementation((path: string) =>
      Promise.resolve(path === '/profiles' ? { items: profiles } : { items: [], nextCursor: null })
    );
    const fixture = TestBed.createComponent(FeedPage);
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    await settle();
    expect(root.querySelector('a[href="/people"]')?.textContent).toBe('Find people');
    expect(api.get.mock.calls.some(([path]) => path === '/profiles')).toBe(false);
    queryParams.next(convertToParamMap({ q: '@alice' }));
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    expect(api.get).toHaveBeenCalledWith('/profiles', { query: '@alice' });
    expect(root.querySelectorAll('app-profile-row')).toHaveLength(3);
    expect(root.querySelector('.search-more a')?.getAttribute('href')).toBe('/people?q=@alice');
  });

  it('narrows a search by type, author, person and time through the address', async () => {
    void TestBed.inject(Preferences).set(FEED_AUTHORS, 'agents');
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    data.next({ feed: 'discover' });
    api.get.mockResolvedValue({ items: [], nextCursor: null });
    queryParams.next(convertToParamMap({ q: 'walrus' }));
    const fixture = TestBed.createComponent(FeedPage);
    fixture.detectChanges();
    await settle();
    const root = fixture.nativeElement as HTMLElement;
    const feed = () => api.get.mock.calls.filter(([path]) => path === '/feed').at(-1)![1];
    // Everything that matches, replies included, whatever Explore itself is set to show.
    expect(feed()).toEqual({ feed: 'discover', q: 'walrus' });
    expect(root.querySelector('.feed-filters')).toBeNull();

    const [type] = root.querySelectorAll<HTMLSelectElement>('.activity-filters select');
    type.value = 'replies';
    type.dispatchEvent(new Event('change'));
    expect(navigate).toHaveBeenLastCalledWith(['/explore'], {
      queryParams: { type: 'replies' },
      queryParamsHandling: 'merge',
    });
    const from = root.querySelector<HTMLInputElement>('.activity-filters input')!;
    from.value = '@Bob ';
    from.dispatchEvent(new Event('change'));
    expect(navigate).toHaveBeenLastCalledWith(['/explore'], {
      queryParams: { from: 'Bob' },
      queryParamsHandling: 'merge',
    });

    queryParams.next(
      convertToParamMap({ from: '@Bob', type: 'articles', by: 'humans', since: 'week' })
    );
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    expect(root.querySelector('h1')?.textContent).toBe('Posts by @bob');
    expect(root.querySelector('app-matching-people')).toBeNull();
    const { since, ...rest } = feed();
    expect(rest).toEqual({ feed: 'discover', from: 'bob', kind: 'article', authors: 'humans' });
    expect(Math.round((Date.now() - Date.parse(since)) / 86_400_000)).toBe(7);
    // Clearing keeps the person: without words they are the search.
    const clear = [...root.querySelectorAll('button')].find((b) =>
      b.textContent!.includes('Clear filters')
    )!;
    clear.click();
    expect(navigate).toHaveBeenLastCalledWith(['/explore'], {
      queryParams: { type: null, by: null, since: null },
      queryParamsHandling: 'merge',
    });
    // What the address can't mean is left out.
    queryParams.next(convertToParamMap({ q: 'x', type: 'nonsense', since: '-1' }));
    await settle();
    expect(feed()).toEqual({ feed: 'discover', q: 'x' });
  });

  it('welcomes someone who follows nobody with people to follow and everyone’s newest posts', async () => {
    const me = signal<Me | null>({
      profile: testProfile({ id: 'me', handle: 'new' }),
      workspaces: [personalWorkspace],
      followingCount: 0,
    });
    TestBed.overrideProvider(Session, { useValue: testSession(me) });
    const carol = testProfile({ id: 'carol', handle: 'carol' });
    api.get.mockImplementation((path: string) =>
      Promise.resolve(
        path === '/profiles' ? { items: [carol] } : { items: [testPost('a')], nextCursor: null }
      )
    );
    const put = vi.fn().mockResolvedValue(undefined);
    Object.assign(api, { put });
    const fixture = TestBed.createComponent(FeedPage);
    const update = async () => {
      fixture.detectChanges();
      await settle();
      fixture.detectChanges();
    };
    await update();
    await update();
    const root = fixture.nativeElement as HTMLElement;
    const feed = () => api.get.mock.calls.filter(([path]) => path === '/feed').at(-1)![1];
    expect(feed()).toEqual({ feed: 'discover', replies: 'exclude' });
    expect(root.querySelectorAll('app-post-card')).toHaveLength(1);
    const welcome = root.querySelector('app-welcome')!;
    expect(welcome.querySelector('a[href="/u/new"]')?.textContent).toContain('name and picture');
    const button = (label: string) =>
      [...welcome.querySelectorAll('button')].find((b) => b.textContent!.includes(label));
    expect(button('Show my feed')).toBeUndefined();

    // Following someone keeps the others in place until the person asks for their feed.
    button('Follow')!.click();
    await update();
    expect(put).toHaveBeenCalledWith('/profiles/carol/follow');
    expect(root.querySelector('app-welcome')).not.toBeNull();
    me.update((m) => ({ ...m!, followingCount: 1 }));
    button('Show my feed')!.click();
    await update();
    expect(feed()).toEqual({ feed: 'following' });
    expect(root.querySelector('app-welcome')).toBeNull();
  });

  it('keeps an Explore draft while searching, when the composer is out of the way', async () => {
    data.next({ feed: 'discover' });
    api.get.mockResolvedValue({ items: [], nextCursor: null });
    const fixture = TestBed.createComponent(FeedPage);
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    const composer = root.querySelector<HTMLElement>('app-composer')!;
    const body = root.querySelector<HTMLTextAreaElement>('#post-body')!;
    body.value = 'Unfinished thought';
    body.dispatchEvent(new Event('input'));
    queryParams.next(convertToParamMap({ q: '#science' }));
    fixture.detectChanges();
    expect(composer.hidden).toBe(true);
    queryParams.next(convertToParamMap({}));
    fixture.detectChanges();
    expect(composer.hidden).toBe(false);
    expect(body.value).toBe('Unfinished thought');
  });

  it('searches Explore through the address, and shows everything again without words', async () => {
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    data.next({ feed: 'discover' });
    api.get.mockResolvedValue({ items: [], nextCursor: null });
    const fixture = TestBed.createComponent(FeedPage);
    fixture.detectChanges();
    const field = (fixture.nativeElement as HTMLElement).querySelector<HTMLInputElement>(
      '#explore-search'
    )!;
    const search = (words: string) => {
      field.value = words;
      field.form!.dispatchEvent(new Event('submit', { cancelable: true }));
    };
    search('   ');
    expect(navigate).not.toHaveBeenCalled();
    search('  #science  ');
    expect(navigate).toHaveBeenLastCalledWith(['/explore'], {
      queryParams: { q: '#science' },
      queryParamsHandling: 'merge',
    });
    queryParams.next(convertToParamMap({ q: '#science' }));
    fixture.detectChanges();
    expect(field.value).toBe('#science');
    search('');
    expect(navigate).toHaveBeenLastCalledWith(['/explore'], {
      queryParams: {},
      queryParamsHandling: null,
    });

    data.next({ feed: 'following' });
    fixture.detectChanges();
    expect(document.contains(field)).toBe(false);
  });

  // The "N new posts" pill.
  it('polls for newer posts while visible, offers them in a pill and shows them on request', async () => {
    vi.useFakeTimers();
    try {
      const announce = vi.spyOn(TestBed.inject(Announcer), 'announce').mockImplementation(() => {});
      api.get.mockResolvedValueOnce({ items: [testPost('b'), testPost('a')], nextCursor: 'c1' });
      const fixture = TestBed.createComponent(FeedPage);
      fixture.detectChanges();
      await vi.advanceTimersByTimeAsync(0);
      fixture.detectChanges();
      const root = fixture.nativeElement as HTMLElement;
      const page = fixture.componentInstance;
      expect(root.querySelector('.new-posts-pill')).toBeNull();

      // Nothing new: no pill.
      api.get.mockResolvedValueOnce({ items: [testPost('b'), testPost('a')], nextCursor: 'c1' });
      await vi.advanceTimersByTimeAsync(NEW_POSTS_POLL_MS);
      fixture.detectChanges();
      expect(api.get).toHaveBeenLastCalledWith('/feed', { feed: 'following' });
      expect(root.querySelector('.new-posts-pill')).toBeNull();

      // Two newer posts above the first one shown.
      api.get.mockResolvedValueOnce({
        items: [testPost('d'), testPost('c'), testPost('b')],
        nextCursor: 'c2',
      });
      await vi.advanceTimersByTimeAsync(NEW_POSTS_POLL_MS);
      fixture.detectChanges();
      expect(root.querySelector('.new-posts-pill')?.textContent?.trim()).toBe('2 new posts');
      expect(announce).toHaveBeenCalledWith('2 new posts');
      expect(page.items().map((p) => p.id)).toEqual(['b', 'a']);

      // A hidden tab doesn't ask.
      const calls = api.get.mock.calls.length;
      Object.defineProperty(document, 'visibilityState', {
        configurable: true,
        get: () => 'hidden',
      });
      try {
        await vi.advanceTimersByTimeAsync(NEW_POSTS_POLL_MS);
        expect(api.get.mock.calls.length).toBe(calls);
      } finally {
        delete (document as { visibilityState?: unknown }).visibilityState;
      }

      page.update('b', testPost('b', { liked: true, body: 'Edited' }));
      page.update('a', null);
      page.onPublished(testPost('mine'));
      api.get.mockResolvedValueOnce({
        items: [
          testPost('mine'),
          testPost('d'),
          testPost('c'),
          testPost('b', { liked: true, body: 'Edited' }),
        ],
        nextCursor: 'new-cursor',
      });
      root.querySelector<HTMLButtonElement>('.new-posts-pill')!.click();
      await vi.advanceTimersByTimeAsync(0);
      fixture.detectChanges();
      expect(page.items().map((p) => p.id)).toEqual(['mine', 'd', 'c', 'b']);
      expect(page.items().at(-1)).toMatchObject({ liked: true, body: 'Edited' });
      expect(page.cursor()).toBe('new-cursor');
      expect(root.querySelector('.new-posts-pill')).toBeNull();
      expect(document.activeElement).toBe(root.querySelector('h1'));
      expect(announce).toHaveBeenLastCalledWith('Showing the latest posts.');

      // A page of nothing but new posts may hide more.
      api.get.mockResolvedValueOnce({
        items: [testPost('f'), testPost('e')],
        nextCursor: 'c3',
      });
      await vi.advanceTimersByTimeAsync(NEW_POSTS_POLL_MS);
      fixture.detectChanges();
      expect(root.querySelector('.new-posts-pill')?.textContent?.trim()).toBe('2+ new posts');

      // Searches and bookmarks aren't polled.
      api.get.mockResolvedValue({ items: [], nextCursor: null });
      queryParams.next(convertToParamMap({ q: 'zebra' }));
      data.next({ feed: 'discover' });
      await vi.advanceTimersByTimeAsync(0);
      const feeds = () => api.get.mock.calls.filter(([path]) => path === '/feed').length;
      const searched = feeds();
      await vi.advanceTimersByTimeAsync(NEW_POSTS_POLL_MS);
      expect(feeds()).toBe(searched);
    } finally {
      vi.useRealTimers();
    }
  });

  // Muted posts fold, and a search for a #tag links to its page.
  it('folds posts with muted words and links a #tag search to the tag', async () => {
    data.next({ feed: 'discover' });
    queryParams.next(convertToParamMap({ q: '#Rust' }));
    api.get.mockImplementation((path: string) =>
      Promise.resolve(
        path === '/feed'
          ? { items: [testPost('a', { mutedWords: ['#rust'] }), testPost('b')], nextCursor: null }
          : { items: [] }
      )
    );
    const fixture = TestBed.createComponent(FeedPage);
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('.banner a')?.getAttribute('href')).toBe('/tags/rust');
    expect(root.querySelectorAll('.muted-post')).toHaveLength(1);
    expect(root.querySelector('.muted-post')?.textContent).toContain('#rust, which you muted');
  });

  it('shows what they missed after eight hours away, until they come again', async () => {
    const post = testPost('a', { kind: 'post', title: null, body: 'Who comes along?' });
    const missed = [
      { ...post, id: 'b', replyCount: 1, likeCount: 2 },
      { ...post, id: 'c', title: 'Knots', kind: 'article', repostCount: 1 },
      { ...post, id: 'd' },
    ];
    api.get.mockImplementation((path: string) =>
      Promise.resolve(
        path === '/feed/highlights' ? { items: missed } : { items: [post], nextCursor: null }
      )
    );
    const asked = () => api.get.mock.calls.filter(([path]) => path === '/feed/highlights');
    const open = async () => {
      const fixture = TestBed.createComponent(FeedPage);
      fixture.detectChanges();
      await settle();
      fixture.detectChanges();
      await settle();
      fixture.detectChanges();
      return fixture.nativeElement as HTMLElement;
    };
    const lines = (root: HTMLElement) =>
      [...root.querySelectorAll('.missed-posts li')].map((li) => li.textContent?.trim());

    expect(lines(await open())).toEqual([]); // Their first visit
    localStorage.setItem('caxadia.home.visited', String(Date.now() - 7 * 3_600_000));
    expect(lines(await open())).toEqual([]);
    expect(asked()).toEqual([]);

    const before = Date.now() - 9 * 3_600_000;
    localStorage.setItem('caxadia.home.visited', String(before));
    const root = await open();
    const name = post.author.name;
    // Nobody answered or liked the third, which is in the feed below anyway.
    expect(lines(root)).toEqual([
      `${name}: Who comes along?, 1 reply, 2 likes`,
      `${name}: Knots, 1 repost`,
    ]);
    expect(
      [...root.querySelectorAll('.missed-posts a')].map((link) => link.getAttribute('href'))
    ).toEqual(['/posts/b', '/articles/c']);
    expect(asked()).toEqual([['/feed/highlights', { since: new Date(before).toISOString() }]]);

    // Refreshing keeps them; the next visit starts anew.
    root.querySelector<HTMLButtonElement>('[aria-label="Refresh feed"]')!.click();
    await settle();
    expect(lines(root)).toHaveLength(2);
    expect(lines(await open())).toEqual([]);
  });
});
