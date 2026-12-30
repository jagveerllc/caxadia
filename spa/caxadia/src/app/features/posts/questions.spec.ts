import { Type } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { beforeEach, describe, expect, it, vi } from 'vitest';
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
import type { PlannedEvent, Poll, Post } from '@/api/types';
import { calendarFile } from './calendar-file';
import { Composer } from './composer';
import { PostCard } from './post-card';
import { PostDrafts } from './post-drafts';
import { PostEditor } from './post-editor';

const shortPost = (id: string, overrides: Partial<Post> = {}) =>
  testPost(id, { kind: 'post', title: null, body: `Text of ${id}`, ...overrides });
const poll = (overrides: Partial<Poll> = {}): Poll => ({
  options: [
    { text: 'Tea', voteCount: null },
    { text: 'Coffee', voteCount: null },
  ],
  voteCount: 4,
  days: 3,
  endsAt: '2099-01-01T00:00:00Z',
  choice: null,
  ...overrides,
});
const event = (overrides: Partial<PlannedEvent> = {}): PlannedEvent => ({
  startsAt: '2099-05-04T16:00:00Z',
  endsAt: '2099-05-04T18:00:00Z',
  place: 'https://example.org/room',
  comingCount: 2,
  coming: false,
  over: false,
  ...overrides,
});

describe('polls and events', () => {
  const api = { get: vi.fn(), post: vi.fn(), patch: vi.fn(), put: vi.fn(), delete: vi.fn() };
  beforeEach(() => {
    for (const fn of Object.values(api)) fn.mockReset();
    api.post.mockResolvedValue(shortPost('new'));
    TestBed.configureTestingModule({
      providers: [
        ...providePageTesting().providers,
        { provide: Api, useValue: api },
        { provide: Session, useValue: testSession() },
      ],
    });
  });

  async function render<T>(component: Type<T>, inputs: Record<string, unknown> = {}) {
    const fixture = TestBed.createComponent(component);
    const set = (values: Record<string, unknown>) => {
      for (const [name, value] of Object.entries(values))
        fixture.componentRef.setInput(name, value);
    };
    set(inputs);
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
      root,
      button,
      settled,
      page: fixture.componentInstance,
      set: async (values: Record<string, unknown>) => {
        set(values);
        await settled();
      },
      click: async (name: string) => {
        if (!button(name)) throw new Error(`No button "${name}"`);
        button(name)!.click();
        await settled();
      },
      type: async (field: Element | null, text: string) => {
        const box = field as HTMLInputElement;
        box.value = text;
        box.dispatchEvent(new Event('input', { bubbles: true }));
        await settled();
      },
    };
  }

  it('posts a poll once it has two options, and keeps it on the device until then', async () => {
    const { page, root, button, click, type } = await render(Composer);
    await type(root.querySelector('textarea'), 'What shall we drink?');
    await click('Add a poll');
    expect(document.activeElement?.getAttribute('aria-label')).toBe('Option 1');
    expect(button('Add an event')).toBeUndefined();
    expect(page.ready()).toBe(false);
    const option = (n: number) => root.querySelector(`[aria-label="Option ${n}"]`);
    await type(option(1), 'Tea');
    await click('Add an option');
    expect(document.activeElement).toBe(option(3));
    await type(option(3), ' Coffee ');
    expect(page.ready()).toBe(true);

    const device = TestBed.inject(DeviceDrafts);
    expect(device.read<object>(`post.new.${personalWorkspace.id}`)?.value).toMatchObject({
      poll: { options: ['Tea', '', ' Coffee '], days: 1 },
    });
    TestBed.inject(PostDrafts).buffers.clear();
    const again = await render(Composer);
    expect(again.root.querySelectorAll('.question-option')).toHaveLength(3);

    await page.publish();
    expect(api.post.mock.lastCall![1]).toMatchObject({
      poll: { options: ['Tea', 'Coffee'], days: 1 },
      event: { startsAt: null },
    });
    expect(page.draft().poll()).toBeNull();
  });

  it('posts an event with its times, and nothing of one that was removed again', async () => {
    const { page, root, click, type } = await render(Composer);
    await type(root.querySelector('textarea'), 'Our first evening');
    await click('Add an event');
    expect(page.ready()).toBe(false);
    const [start, end] = root.querySelectorAll('input[type=datetime-local]');
    await type(start, '2099-05-04T18:00');
    await type(end, '2099-05-04T20:00');
    await type(root.querySelector('input[maxlength="120"]'), 'The library');
    await page.publish();
    expect(api.post.mock.lastCall![1]).toMatchObject({
      event: {
        startsAt: new Date('2099-05-04T18:00').toISOString(),
        endsAt: new Date('2099-05-04T20:00').toISOString(),
        place: 'The library',
      },
    });

    await type(root.querySelector('textarea'), 'Only words');
    await click('Add an event');
    await click('Remove event');
    expect(document.activeElement).toBe(root.querySelector('textarea'));
    await page.publish();
    expect(api.post.mock.lastCall![1]).not.toHaveProperty('event');

    const reply = await render(Composer, { replyTo: 'p1' });
    expect(reply.button('Add a poll')).toBeUndefined();
  });

  it('moves a published event, and leaves a published poll alone', async () => {
    const post = shortPost('p1', { event: event({ endsAt: null }) });
    const { root, button, click, type } = await render(PostEditor, { post });
    expect(button('Remove event')).toBeUndefined();
    await type(root.querySelector('input[maxlength="120"]'), 'Next door');
    api.patch.mockResolvedValue(post);
    await click('Save');
    expect(api.patch.mock.lastCall![1]).toMatchObject({
      event: { startsAt: '2099-05-04T16:00:00.000Z', endsAt: null, place: 'Next door' },
      expectedUpdatedAt: post.updatedAt,
    });

    const question = shortPost('p2', { poll: poll() });
    const asked = await render(PostEditor, { post: question });
    expect(asked.root.querySelector('fieldset')).toBeNull();
    await asked.type(asked.root.querySelector('textarea'), 'Another question');
    await asked.click('Save');
    expect(api.patch.mock.lastCall![1]).toEqual({
      body: 'Another question',
      mediaIds: [],
      expectedUpdatedAt: question.updatedAt,
    });

    const draft = shortPost('p3', { status: 'draft', poll: poll({ endsAt: null }) });
    const editor = await render(PostEditor, { post: draft });
    await editor.click('Remove poll');
    await editor.click('Save draft');
    expect(api.patch.mock.lastCall![1]).toMatchObject({ poll: { options: [] } });
  });

  it('takes one vote and then shows how the others voted', async () => {
    const post = shortPost('p1', { poll: poll() });
    const { page, root, button, click, set, settled } = await render(PostCard, { post });
    page.changed.subscribe((changed) => void set({ post: changed }));
    expect(root.querySelector('.poll-share')).toBeNull();
    expect(button('Vote')!.disabled).toBe(true);
    const [, coffee] = root.querySelectorAll<HTMLInputElement>('input[type=radio]');
    coffee.click();
    await settled();
    const voted = poll({
      options: [
        { text: 'Tea', voteCount: 1 },
        { text: 'Coffee', voteCount: 4 },
      ],
      voteCount: 5,
      choice: 1,
    });
    api.put.mockResolvedValue({ ...post, poll: voted });
    await click('Vote');
    expect(api.put).toHaveBeenCalledWith('/posts/p1/vote', { choice: 1 });
    expect(root.querySelector('input[type=radio]')).toBeNull();
    expect([...root.querySelectorAll('.poll-share')].map((el) => el.textContent)).toEqual([
      '20%',
      '80%',
    ]);
    expect(root.querySelector('.chosen')?.textContent).toMatch(/Coffee.*\(your vote\)/);
    expect(root.querySelector('.poll-foot')?.textContent).toContain('5 votes');
  });

  it('shows a poll that is over or a draft without anything to choose', async () => {
    const over = await render(PostCard, {
      post: shortPost('p1', { poll: poll({ endsAt: '2020-01-01T00:00:00Z' }) }),
    });
    expect(over.root.querySelector('input[type=radio]')).toBeNull();
    expect(over.root.querySelector('.poll-foot')?.textContent).toContain('Ended');
    const draft = await render(PostCard, {
      post: shortPost('p2', { status: 'draft', poll: poll({ endsAt: null }) }),
    });
    expect(draft.root.querySelector('input[type=radio]')).toBeNull();
    expect(draft.root.querySelector('.poll-foot')?.textContent).toContain('Open for 3 days once');
  });

  it('says that you are coming, takes it back, and leads to who else is', async () => {
    const post = shortPost('p1', { event: event() });
    const { page, root, button, click, set } = await render(PostCard, { post });
    page.changed.subscribe((changed) => void set({ post: changed }));
    const link = () => root.querySelector('.event-foot a');
    expect(root.querySelector('.event strong')?.textContent).toMatch(/2099.* to /);
    expect(root.querySelector('.event a')?.getAttribute('href')).toBe('https://example.org/room');
    await click('I’m coming');
    expect(api.put).toHaveBeenCalledWith('/posts/p1/coming');
    expect(button('I’m coming')?.getAttribute('aria-pressed')).toBe('true');
    expect(link()?.textContent).toBe('3 coming');
    expect(link()?.getAttribute('href')).toBe('/posts/p1/coming');
    await click('I’m coming');
    expect(api.delete).toHaveBeenCalledWith('/posts/p1/coming');
    expect(link()?.textContent).toBe('2 coming');

    const saved = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockReturnValue();
    URL.createObjectURL = vi.fn(() => 'blob:event');
    URL.revokeObjectURL = vi.fn();
    await click('Add to calendar');
    expect(saved.mock.contexts[0]).toMatchObject({ href: 'blob:event', download: 'event.ics' });
    saved.mockRestore();
    await set({ post: shortPost('p1', { event: event({ over: true }) }) });
    expect(root.querySelector('.event')?.textContent).toContain('This event is over.');
    expect(root.querySelector('.event button')).toBeNull();
  });

  it('writes a calendar file with whole lines, escaped and folded', () => {
    const file = calendarFile(
      {
        ...event({ place: 'Library; room 2, first floor' }),
        id: 'p1',
        title: 'Evening',
        text: `First line\n${'é'.repeat(60)}`,
        link: 'https://social.example/posts/p1',
      },
      new Date('2026-12-22T19:30:15.123Z')
    );
    const lines = file.split('\r\n');
    expect(lines).toContain('DTSTAMP:20261222T193015Z');
    expect(lines).toContain('DTSTART:20990504T160000Z');
    expect(lines).toContain('DTEND:20990504T180000Z');
    expect(lines).toContain('UID:p1@social.example');
    expect(lines).toContain('LOCATION:Library\\; room 2\\, first floor');
    expect(Math.max(...lines.map((line) => new TextEncoder().encode(line).length))).toBe(75);
    expect(file.replaceAll('\r\n ', '')).toContain(
      `DESCRIPTION:First line\\n${'é'.repeat(60)}\\n\\nhttps://social.example/posts/p1\r\n`
    );
    expect(file.endsWith('END:VCALENDAR\r\n')).toBe(true);
  });

  it('keeps text from adding lines to the calendar file', () => {
    const file = calendarFile({
      ...event({ place: 'Library\rATTENDEE:mailto:b@example.org' }),
      id: 'p1',
      title: 'Evening\r\nATTENDEE:mailto:a@example.org',
      text: 'One\rATTACH:https://example.org/file\u0085\u0000',
      link: 'https://social.example/posts/p1',
    });
    const lines = file.replaceAll('\r\n ', '').split(/[\r\n]+/);
    expect(lines).toContain('SUMMARY:Evening\\nATTENDEE:mailto:a@example.org');
    expect(lines).toContain('LOCATION:Library\\nATTENDEE:mailto:b@example.org');
    expect(lines).toContain(
      'DESCRIPTION:One\\nATTACH:https://example.org/file\\n\\nhttps://social.example/posts/p1'
    );
    expect(lines.filter((line) => /^AT/.test(line))).toEqual([]);
  });
});
