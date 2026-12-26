import { Type } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { DeviceDrafts } from '@jagveerllc/platform/auth';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import {
  personalWorkspace,
  providePageTesting,
  settle,
  testPost,
  testSession,
} from '@/features/testing';
import type { Post } from '@/api/types';
import { Composer } from './composer';
import { DraftsPage } from './drafts.page';
import { PostCard } from './post-card';
import { countCharacters, splitText } from './writing';

const shortPost = (id: string, overrides: Partial<Post> = {}) =>
  testPost(id, { kind: 'post', title: null, body: `Text of ${id}`, ...overrides });

describe('splitting a text', () => {
  it('ends each post where a reader would pause, and loses nothing', () => {
    expect(splitText('Short', 10)).toEqual(['Short']);
    expect(splitText('First part.\n\nSecond part is here.', 20)).toEqual([
      'First part.',
      'Second part is here.',
    ]);
    expect(splitText('One is done. Two is on its way now', 22)).toEqual([
      'One is done.',
      'Two is on its way now',
    ]);
    expect(splitText('words without any full stop', 12)).toEqual([
      'words',
      'without any',
      'full stop',
    ]);
    // A short paragraph at the start doesn't make a post of its own, and an address stays whole.
    expect(splitText('Hi\n\nthis goes on for a while', 14)[0]).toBe('Hi\n\nthis goes');
    expect(splitText('see https://example.org/a/b now', 26)).toEqual([
      'see',
      'https://example.org/a/b',
      'now',
    ]);
    const emoji = '👩🏽‍💻'.repeat(25);
    expect(splitText(emoji, 10).map(countCharacters)).toEqual([10, 10, 5]);
    expect(splitText(emoji, 10).join('')).toBe(emoji);
  });
});

describe('threads and drafts', () => {
  const api = { get: vi.fn(), post: vi.fn(), patch: vi.fn(), delete: vi.fn() };
  beforeEach(() => {
    for (const fn of Object.values(api)) fn.mockReset();
    api.post.mockImplementation(async (_: string, content: object) => ({
      ...shortPost('new'),
      ...content,
    }));
    TestBed.configureTestingModule({
      providers: [
        ...providePageTesting({ config: { settings: { shortPostCharacters: 20 } } }).providers,
        { provide: Api, useValue: api },
        { provide: Session, useValue: testSession() },
      ],
    });
  });
  afterEach(() => vi.useRealTimers());

  async function render<T>(component: Type<T>, inputs: Record<string, unknown> = {}) {
    const fixture = TestBed.createComponent(component);
    for (const [name, value] of Object.entries(inputs)) fixture.componentRef.setInput(name, value);
    const root = fixture.nativeElement as HTMLElement;
    const settled = async () => {
      for (let i = 0; i < 3; i++) {
        fixture.detectChanges();
        await settle();
        await fixture.whenStable();
      }
      fixture.detectChanges();
    };
    const button = (name: string) =>
      [...root.querySelectorAll('button')].find(
        (el) => (el.getAttribute('aria-label') ?? el.textContent?.trim()) === name
      );
    await settled();
    return {
      fixture,
      root,
      button,
      page: fixture.componentInstance,
      boxes: () => [...root.querySelectorAll<HTMLTextAreaElement>('.mention-field textarea')],
      click: async (name: string) => {
        if (!button(name)) throw new Error(`No button "${name}"`);
        button(name)!.click();
        await settled();
      },
      type: async (index: number, text: string) => {
        const box = root.querySelectorAll<HTMLTextAreaElement>('.mention-field textarea')[index];
        box.value = text;
        box.dispatchEvent(new Event('input', { bubbles: true }));
        await settled();
      },
    };
  }

  it('posts a thread in one go, without the boxes left empty', async () => {
    const { page, boxes, button, click, type } = await render(Composer);
    const published = vi.fn();
    page.published.subscribe(published);
    expect(button('Add another post')!.disabled).toBe(true);
    await type(0, 'One');
    await click('Add another post');
    expect(boxes()).toHaveLength(2);
    expect(document.activeElement).toBe(boxes()[1]);
    await type(1, 'Two');
    await click('Add another post');
    await type(2, 'This one is much too long');
    expect(button('Schedule')!.disabled).toBe(true);
    await click('Remove post 3');
    expect(document.activeElement).toBe(boxes()[1]);
    await click('Add another post');
    expect(
      TestBed.inject(DeviceDrafts).read<object>(`post.new.${personalWorkspace.id}`)?.value
    ).toMatchObject({ body: 'One', thread: ['Two', ''] });

    await page.publish();
    expect(api.post.mock.lastCall![1]).toMatchObject({
      body: 'One',
      thread: [{ body: 'Two', mediaIds: [] }],
    });
    expect(api.post.mock.lastCall![1].status).toBeUndefined();
    expect(published).toHaveBeenCalledOnce();
    expect(page.draft().posts()).toHaveLength(1);
    expect(page.draft().body).toBe('');
  });

  it('offers a thread or an article when a text is too long', async () => {
    const { page, boxes, button, click, type } = await render(Composer);
    const text = 'The first sentence. And the second one.';
    await type(0, text);
    await click('Split into a thread');
    expect(boxes().map((box) => box.value)).toEqual(['The first sentence.', 'And the second one.']);
    expect(button('Split into a thread')).toBeUndefined();

    await type(0, 'word '.repeat(200));
    expect(button('Turn into an article')).toBeUndefined(); // A thread already
    await click('Split into a thread');
    expect(boxes()).toHaveLength(2);
    expect(page.draft().body).toBe('word '.repeat(200));

    page.discard();
    await type(0, text);
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    await click('Turn into an article');
    expect(navigate).toHaveBeenCalledWith(['/articles/new'], { state: { body: text } });
    expect(page.draft().body).toBe('');
  });

  it('keeps a draft or schedules one, and only a new post', async () => {
    const { page, root, button, click, type } = await render(Composer);
    const published = vi.fn();
    page.published.subscribe(published);
    expect(root.querySelector('.composer-actions a')?.getAttribute('href')).toBe('/drafts');
    await type(0, 'Later');
    await click('Save draft');
    expect(api.post.mock.lastCall![1]).toMatchObject({ body: 'Later', status: 'draft' });
    expect(root.textContent).toContain('Draft saved.');
    expect(page.draft().body).toBe('');

    await type(0, 'Tomorrow');
    expect(root.textContent).not.toContain('Draft saved.');
    await click('Schedule');
    const time = root.querySelector<HTMLInputElement>('#publish-at')!;
    expect(time.value).toMatch(/T09:00$/);
    root.querySelector<HTMLButtonElement>('app-schedule-dialog [type=submit]')!.click();
    await settle();
    expect(api.post.mock.lastCall![1]).toMatchObject({
      status: 'draft',
      publishAt: new Date(time.value).toISOString(),
    });
    expect(published).not.toHaveBeenCalled();

    const reply = await render(Composer, { replyTo: 'p1' });
    await reply.type(0, 'An answer that is far too long');
    for (const name of ['Save draft', 'Schedule', 'Add another post', 'Split into a thread'])
      expect(reply.button(name)).toBeUndefined();
    expect(button('Save draft')).toBeUndefined();
  });

  it('edits a draft with its thread, and publishes or schedules it from the list', async () => {
    const draft = shortPost('d1', {
      status: 'draft',
      publishAt: '2030-01-01T09:00:00Z',
      thread: [shortPost('d2', { status: 'draft' }), shortPost('d3', { status: 'draft' })],
    });
    api.get.mockResolvedValue({ items: [draft] });
    const { page, root, boxes, click, type } = await render(DraftsPage);
    expect([...root.querySelectorAll('.post-body')].map((el) => el.textContent?.trim())).toEqual([
      'Text of d1',
      'Text of d2',
      'Text of d3',
    ]);
    await click('Edit post');
    expect(boxes().map((box) => box.value)).toEqual(['Text of d1', 'Text of d2', 'Text of d3']);
    await type(1, 'Changed');
    await click('Remove post 3');
    api.patch.mockResolvedValue({ ...draft, thread: [draft.thread![0]] });
    await click('Save draft');
    expect(api.patch).toHaveBeenCalledWith('/posts/d1', {
      body: 'Text of d1',
      mediaIds: [],
      thread: [{ id: 'd2', body: 'Changed', mediaIds: [] }],
      expectedUpdatedAt: draft.updatedAt,
    });
    expect(page.list.items()).toHaveLength(1);

    await click('Edit post');
    await click('Change schedule');
    await click('Cancel schedule');
    expect(api.patch.mock.lastCall![1]).toMatchObject({ unschedule: true });

    await click('Edit post');
    api.patch.mockResolvedValue(shortPost('d1'));
    await click('Post');
    expect(api.patch.mock.lastCall![1]).toMatchObject({ status: 'published' });
    expect(page.list.items()).toEqual([]);
  });

  it('leads from the first post of a thread to all of it', async () => {
    const post = shortPost('p1', { threadCount: 2 });
    const { root, fixture } = await render(PostCard, { post });
    const link = root.querySelector<HTMLAnchorElement>('.show-thread')!;
    expect(link.textContent?.trim()).toBe('Show all 3 posts');
    expect(link.getAttribute('href')).toBe('/posts/p1');
    fixture.componentRef.setInput('showThread', false);
    fixture.detectChanges();
    expect(root.querySelector('.show-thread')).toBeNull();
  });
});
