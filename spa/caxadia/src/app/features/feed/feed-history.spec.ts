import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { Preferences } from '@jagveerllc/platform/preferences';
import { type StubAuthProvider } from '@jagveerllc/platform/testing';
import { Api } from '@/core/api';
import { EXPLORE_REPLIES, FEED_AUTHORS } from '@/core/preferences';
import { Session } from '@/core/session';
import {
  personalWorkspace,
  providePageTesting,
  settle,
  testPost,
  testProfile,
  testSession,
} from '@/features/testing';
import { ThreadPage } from '../thread/thread.page';
import { FeedPage } from './feed.page';

describe('conversation return link', () => {
  const post = testPost('first', { kind: 'post', title: null });
  let auth: StubAuthProvider;
  beforeEach(() => {
    const setup = providePageTesting();
    auth = setup.auth;
    localStorage.clear();
    const get = vi.fn(async (path: string, options?: { cursor?: string }) => {
      const reply = testPost('reply', { kind: 'post', title: null, replyToId: 'first' });
      if (path === '/posts/first') return { post, replies: [reply] };
      if (path === '/posts/reply') return { post: reply, replies: [] };
      if (path === '/feed')
        return options?.cursor
          ? { items: [testPost('second')], nextCursor: null }
          : { items: [post], nextCursor: 'first' };
      return { items: [] };
    });
    TestBed.configureTestingModule({
      providers: [
        ...setup.providers,
        { provide: Api, useValue: { get } },
        { provide: Session, useValue: testSession() },
      ],
    });
    TestBed.inject(Router).resetConfig([
      { path: 'explore', component: FeedPage, data: { feed: 'discover' } },
      { path: 'posts/:id', component: ThreadPage },
    ]);
  });
  afterEach(() => {
    vi.restoreAllMocks();
    localStorage.clear();
  });

  it('reopens the originating search with its filters and page depth, without caching posts', async () => {
    const scroll = vi.spyOn(window, 'scrollTo').mockImplementation(() => {});
    const harness = await RouterTestingHarness.create();
    const search = '/explore?q=River%20road';
    const feed = await harness.navigateByUrl(search, FeedPage);
    void TestBed.inject(Preferences).set(FEED_AUTHORS, 'humans');
    void TestBed.inject(Preferences).set(EXPLORE_REPLIES, 'all');
    TestBed.tick();
    await settle();
    await feed.list.more();
    expect(feed.items()).toHaveLength(2);
    const thread = await harness.navigateByUrl('/posts/first', ThreadPage);
    expect(thread.origin()?.toString()).toBe(search);
    expect(harness.routeNativeElement!.querySelector('.back-link')?.getAttribute('href')).toBe(
      search
    );
    const returned = await harness.navigateByUrl(search, FeedPage);
    await settle();
    expect(returned.authors()).toBe('humans');
    expect(returned.replies()).toBe('all');
    expect(returned.items().map((p) => p.id)).toEqual(['first', 'second']);
    await vi.waitFor(() => expect(scroll).toHaveBeenCalledWith(0, 0));
  });
  it('returns from a nested reply to the original search in one click and restores its depth', async () => {
    const scroll = vi.spyOn(window, 'scrollTo').mockImplementation(() => {});
    const harness = await RouterTestingHarness.create();
    const router = TestBed.inject(Router);
    const search = '/explore?q=School%20crossing';
    const feed = await harness.navigateByUrl(search, FeedPage);
    void TestBed.inject(Preferences).set(FEED_AUTHORS, 'humans');
    void TestBed.inject(Preferences).set(EXPLORE_REPLIES, 'all');
    TestBed.tick();
    await settle();
    await feed.list.more();
    const first = await harness.navigateByUrl('/posts/first', ThreadPage);
    const reply = await harness.navigateByUrl('/posts/reply', ThreadPage);
    expect(reply).toBe(first);
    const back = harness.routeNativeElement!.querySelector<HTMLAnchorElement>('.back-link')!;
    expect(back.getAttribute('href')).toBe(search);
    back.click();
    await vi.waitFor(() => expect(router.url).toBe(search));
    await harness.fixture.whenStable();
    const returned = harness.routeDebugElement!.componentInstance as FeedPage;
    expect(returned.authors()).toBe('humans');
    expect(returned.replies()).toBe('all');
    expect(returned.items().map((p) => p.id)).toEqual(['first', 'second']);
    await vi.waitFor(() => expect(scroll).toHaveBeenCalledWith(0, 0));
  });

  it('invalidates the open return link on account changes', async () => {
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/explore?q=private', FeedPage);
    await harness.navigateByUrl('/posts/first', ThreadPage);
    const back = harness.routeNativeElement!.querySelector<HTMLAnchorElement>('.back-link')!;
    expect(back.getAttribute('href')).toBe('/explore?q=private');
    auth.signIn({ sub: 'other' });
    TestBed.tick();
    harness.detectChanges();
    expect(back.getAttribute('href')).toBe('/');
  });

  it('sends a direct link to Home even with an untrusted return query', async () => {
    const harness = await RouterTestingHarness.create();
    const thread = await harness.navigateByUrl(
      '/posts/first?return=https://example.org',
      ThreadPage
    );
    expect(thread.origin()).toBeNull();
    expect(harness.routeNativeElement!.querySelector('.back-link')?.getAttribute('href')).toBe('/');
  });
});
