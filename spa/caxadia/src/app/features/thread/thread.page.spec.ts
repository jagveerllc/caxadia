import { HttpErrorResponse } from '@angular/common/http';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { ActivatedRoute, convertToParamMap } from '@angular/router';
import { of } from 'rxjs';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import { WorkspaceService } from '@/core/workspaces';
import {
  personalWorkspace,
  providePageTesting,
  settle,
  teamWorkspace,
  testPost,
  testProfile,
  testSession,
} from '@/features/testing';
import type { Post, PostDetail } from '@/api/types';
import { Composer, PostCard } from '@/features/posts';
import { ThreadPage } from './thread.page';

const alice = testProfile();
const bob = testProfile({ id: 'bob', handle: 'bob', name: 'Bob' });
const shortPost = (id: string, overrides: Partial<Post> = {}) =>
  testPost(id, {
    kind: 'post',
    title: null,
    author: bob,
    canEdit: false,
    canDelete: false,
    ...overrides,
  });

describe('reply context', () => {
  const api = { get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() };
  beforeEach(() => {
    for (const fn of Object.values(api)) fn.mockReset();
    TestBed.configureTestingModule({
      providers: [
        ...providePageTesting().providers,
        { provide: Api, useValue: api },
        { provide: Session, useValue: testSession() },
        {
          provide: ActivatedRoute,
          useValue: { paramMap: of(convertToParamMap({ id: 'reply' })) },
        },
      ],
    });
  });

  function card(post: Post, replyContext?: boolean): HTMLElement {
    const fixture = TestBed.createComponent(PostCard);
    fixture.componentRef.setInput('post', post);
    if (replyContext !== undefined) fixture.componentRef.setInput('replyContext', replyContext);
    fixture.detectChanges();
    return fixture.nativeElement as HTMLElement;
  }

  it('says which post a reply answers, linking to it', () => {
    const root = card(
      shortPost('reply', { replyToId: 'root', replyTo: { id: 'root', author: alice } })
    );
    const link = root.querySelector('.reply-context a');
    expect(link?.textContent?.trim()).toBe('Replying to Alice');
    expect(link?.getAttribute('href')).toBe('/posts/root');
  });

  it('names nobody when the post replied to is unavailable', () => {
    const root = card(
      shortPost('reply', { replyToId: 'gone', replyTo: { id: 'gone', author: null } })
    );
    expect(root.querySelector('.reply-context')?.textContent?.trim()).toBe(
      'Replying to a post that isn’t available'
    );
    expect(root.querySelector('.reply-context a')).toBeNull();
  });

  it('shows nothing for a post that is not a reply, or where the context is turned off', () => {
    expect(card(shortPost('root')).querySelector('.reply-context')).toBeNull();
    const reply = shortPost('reply', { replyToId: 'root', replyTo: { id: 'root', author: alice } });
    expect(card(reply, false).querySelector('.reply-context')).toBeNull();
  });

  it('shows the conversation above a reply, joined, with context only at its top', async () => {
    const root = shortPost('root', { author: alice });
    const middle = shortPost('middle', {
      replyToId: 'root',
      replyTo: { id: 'root', author: alice },
    });
    const reply = shortPost('reply', {
      author: alice,
      replyToId: 'middle',
      replyTo: { id: 'middle', author: bob },
    });
    const answer = shortPost('answer', {
      replyToId: 'reply',
      replyTo: { id: 'reply', author: alice },
    });
    const detail: PostDetail = { post: reply, replies: [answer], ancestors: [root, middle] };
    api.get.mockResolvedValue(detail);

    const fixture = TestBed.createComponent(ThreadPage);
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    expect(api.get).toHaveBeenCalledWith('/posts/reply');
    const above = page.querySelectorAll('.thread-ancestors > li');
    expect([...above].map((li) => li.textContent)).toEqual([
      expect.stringContaining('Body root'),
      expect.stringContaining('Body middle'),
    ]);
    expect(page.querySelector('.thread-ancestors')?.getAttribute('aria-label')).toBe(
      'Earlier in this conversation'
    );
    // Only the root could say what it answers (it answers nothing); the joined posts don't repeat it.
    expect(page.querySelectorAll('.reply-context')).toHaveLength(0);
  });

  it('keeps the context on a reply whose conversation above is unavailable', async () => {
    const reply = shortPost('reply', { replyToId: 'gone', replyTo: { id: 'gone', author: null } });
    api.get.mockResolvedValue({ post: reply, replies: [], ancestors: [] } satisfies PostDetail);

    const fixture = TestBed.createComponent(ThreadPage);
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;

    expect(page.querySelector('.thread-ancestors')).toBeNull();
    expect(page.querySelector('.reply-context')?.textContent).toContain('isn’t available');
  });

  it('says who may reply, and offers no reply box to someone who may not', async () => {
    const limited = shortPost('reply', { replyPolicy: 'following', canReply: false });
    api.get.mockResolvedValue({ post: limited, replies: [], ancestors: [] } satisfies PostDetail);
    const fixture = TestBed.createComponent(ThreadPage);
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('.reply-limit')?.textContent?.trim()).toBe(
      'Only profiles Bob follows or mentions can reply.'
    );
    expect(page.querySelector('app-composer')).toBeNull();
    expect(page.querySelector('.empty-state p')?.textContent).toBe('No replies yet.');

    // Someone it lets in sees the note and the box; a reply's note names no one.
    api.get.mockResolvedValue({
      post: shortPost('reply', { replyToId: 'root', replyPolicy: 'humans', canReply: true }),
      replies: [],
      ancestors: [],
    } satisfies PostDetail);
    const allowed = TestBed.createComponent(ThreadPage);
    allowed.detectChanges();
    await settle();
    allowed.detectChanges();
    const open = allowed.nativeElement as HTMLElement;
    expect(open.querySelector('.reply-limit')?.textContent?.trim()).toBe(
      'Only people can reply to this conversation, not agents.'
    );
    expect(open.querySelector('app-composer')).not.toBeNull();
  });

  it('tells a Viewer of the team why there is no reply box', async () => {
    const viewer = { ...teamWorkspace, role: 'Viewer' as const, canPublish: false };
    TestBed.inject(WorkspaceService).setWorkspaces([personalWorkspace, viewer]);
    api.get.mockResolvedValue({
      post: shortPost('reply', { audience: 'team', workspaceId: 'team', canReply: false }),
      replies: [],
      ancestors: [],
    } satisfies PostDetail);
    const fixture = TestBed.createComponent(ThreadPage);
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('.audience-label')?.textContent).toBe('Only Design studio');
    expect(page.querySelector('.back-link')?.getAttribute('href')).toBe('/w/studio/conversations');
    expect(page.querySelector('.composer-refusal')?.textContent).toContain(
      'You’re a Viewer in Design studio'
    );
    expect(page.querySelector('app-composer form')).toBeNull();
  });

  it('lets a team’s manager delete what someone else wrote in its conversations, not change it', () => {
    const menu = (post: Post) =>
      [...card(post).querySelectorAll('.menu-panel button, .menu-panel a')].map((item) =>
        item.textContent?.trim()
      );
    const theirs = shortPost('q', { audience: 'team', workspaceId: 'team' });
    expect(menu({ ...theirs, canDelete: true })).toEqual(['Copy link', 'Delete post']);
    expect(menu({ ...theirs, canDelete: false })).toEqual(['Copy link']);

    const page = card({ ...theirs, canDelete: true });
    page.querySelector<HTMLButtonElement>('.menu-panel button:last-child')!.click();
    TestBed.tick();
    expect(page.querySelector('.inline-confirm p')?.textContent).toContain('Bob’s post');
  });

  it('turns the quote button off where the post refuses your quote', () => {
    const blocked = card(shortPost('q', { quotePolicy: 'nobody', canQuote: false }));
    const quote = blocked.querySelector<HTMLButtonElement>('button[aria-label^="Quote"]')!;
    expect(quote.disabled).toBe(true);
    expect(quote.title).toBe('This post can’t be quoted');
    const open = card(shortPost('o')).querySelector<HTMLButtonElement>(
      'button[aria-label^="Quote"]'
    )!;
    expect(open.disabled).toBe(false);
  });

  it('shows more replies from the cursor until there are none', async () => {
    const root = shortPost('reply');
    const first = shortPost('r1', { replyToId: 'reply' });
    const second = shortPost('r2', { replyToId: 'reply' });
    const third = shortPost('r3', { replyToId: 'reply' });
    api.get.mockResolvedValueOnce({
      post: root,
      replies: [first],
      ancestors: [],
      repliesCursor: 'c:1',
    } satisfies PostDetail);
    const fixture = TestBed.createComponent(ThreadPage);
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const more = () =>
      [...page.querySelectorAll('button')].find((b) =>
        b.textContent?.includes('Show more replies')
      );
    expect(more()).toBeTruthy();

    // The page repeats one the reader already has (a reply published here meanwhile): it isn't shown twice.
    api.get.mockResolvedValueOnce({ items: [first, second], nextCursor: 'c:2' });
    await fixture.componentInstance.replyList.more();
    expect(api.get).toHaveBeenLastCalledWith('/posts/reply/replies', { cursor: 'c:1' });
    api.get.mockResolvedValueOnce({ items: [third], nextCursor: null });
    await fixture.componentInstance.replyList.more();
    fixture.detectChanges();
    expect(fixture.componentInstance.replies().map((p) => p.id)).toEqual(['r1', 'r2', 'r3']);
    expect(more()).toBeUndefined();
  });

  it('shows the replies below each one, two levels deep, and reads the rest on request', async () => {
    const third = shortPost('r1-1-1', { replyToId: 'r1-1', replyCount: 2 });
    const second = shortPost('r1-1', { replyToId: 'r1', replyCount: 1, replies: [third] });
    const first = shortPost('r1', {
      replyToId: 'reply',
      replyCount: 3,
      replies: [second, shortPost('r1-2', { replyToId: 'r1' })],
      repliesCursor: 'c:1',
    });
    api.get.mockResolvedValueOnce({
      post: shortPost('reply', { replyCount: 1 }),
      replies: [first],
    } satisfies PostDetail);
    const fixture = TestBed.createComponent(ThreadPage);
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const below = () =>
      [...page.querySelector('.replies-below')!.querySelectorAll('.post-body')].map((body) =>
        body.textContent?.trim()
      );
    expect(below()).toEqual(['Body r1-1', 'Body r1-1-1', 'Body r1-2']);
    const deeper = page.querySelector<HTMLAnchorElement>('.replies-below a.btn')!;
    expect(deeper.textContent?.trim()).toBe('Show 2 replies');
    expect(deeper.getAttribute('href')).toBe('/posts/r1-1-1');

    const more = [...page.querySelectorAll('button')].find(
      (button) => button.textContent?.trim() === 'Show 1 more reply'
    )!;
    api.get.mockResolvedValueOnce({
      items: [shortPost('r1-3', { replyToId: 'r1' })],
      nextCursor: null,
    });
    more.click();
    await settle();
    fixture.detectChanges();
    expect(api.get).toHaveBeenLastCalledWith('/posts/r1/replies', { cursor: 'c:1' });
    expect(below().at(-1)).toBe('Body r1-3');
  });

  it('keeps the replies to a deleted post reachable', async () => {
    api.get.mockRejectedValueOnce(new HttpErrorResponse({ status: 404 }));
    api.get.mockResolvedValueOnce({ items: [shortPost('r1', { replyToId: 'reply' })] });
    const fixture = TestBed.createComponent(ThreadPage);
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('[data-testid="post-deleted"] p')?.textContent).toBe(
      'It’s gone for everyone. The replies to it stay.'
    );
    expect(page.querySelector('.post-body')?.textContent?.trim()).toBe('Body r1');
    expect(page.querySelector('[role="alert"]')).toBeNull();

    const link = card(
      shortPost('r1', { replyToId: 'gone', replyTo: { id: 'gone', author: null, deleted: true } })
    ).querySelector('.reply-context a');
    expect(link?.textContent?.trim()).toBe('Replying to a deleted post');
    expect(link?.getAttribute('href')).toBe('/posts/gone');
  });

  it('quotes an article from its own page', async () => {
    const article = shortPost('reply', {
      kind: 'article',
      title: 'Tides',
      body: '**Low**',
      excerpt: 'Low',
    });
    api.get.mockResolvedValue({ post: article, replies: [], ancestors: [] } satisfies PostDetail);
    api.post.mockResolvedValue(shortPost('created', { author: alice }));
    const fixture = TestBed.createComponent(ThreadPage);
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    const quote = [...page.querySelectorAll<HTMLButtonElement>('.article-reactions button')].find(
      (button) => button.textContent?.trim() === 'Quote'
    )!;
    quote.click();
    fixture.detectChanges();
    expect(quote.getAttribute('aria-expanded')).toBe('true');
    expect(page.querySelector('.quote-composer .quote-title')?.textContent).toBe('Tides');
    expect(page.querySelector('.quote-composer .quote-text')?.textContent).toBe('Low');

    const composer = fixture.debugElement.query(By.css('.quote-composer app-composer'))
      .componentInstance as Composer;
    composer.draft().body = 'Read this';
    await composer.publish();
    fixture.detectChanges();
    expect(api.post.mock.calls[0][1]).toMatchObject({ body: 'Read this', quoteOfId: 'reply' });
    expect(page.querySelector('.quote-composer')).toBeNull();
    expect(page.querySelector('.post-counts')?.textContent).toContain('1 quote');
    expect(page.querySelector('a[href="/posts/created"]')?.textContent).toBe('View it');
  });

  it('counts every reply, not only the ones loaded', async () => {
    const root = shortPost('reply', { replyCount: 150 });
    api.get.mockResolvedValueOnce({
      post: root,
      replies: [shortPost('r1', { replyToId: 'reply' })],
      ancestors: [],
      repliesCursor: 'c:1',
    } satisfies PostDetail);
    const fixture = TestBed.createComponent(ThreadPage);
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    const heading = (fixture.nativeElement as HTMLElement).querySelector('.section-heading span');
    expect(heading?.textContent?.trim()).toBe('150 replies');

    fixture.componentInstance.post.update((post) => (post ? { ...post, replyCount: 1 } : null));
    fixture.detectChanges();
    expect(heading?.textContent?.trim()).toBe('1 reply');
  });
});
