import { Type, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { Api } from '@/core/api';
import { PageFields } from '@/core/page-fields';
import { Session } from '@/core/session';
import { WorkspaceService } from '@/core/workspaces';
import {
  type TestConfig,
  personalWorkspace,
  providePageTesting,
  settle,
  teamWorkspace,
  testPost,
  testProfile,
  testSession,
} from '@/features/testing';
import { MediaApi, MediaAttach } from '@/features/media';
import type { Media, Post, PostVersion } from '@/api/types';
import { PostCard } from './post-card';
import { PostDrafts } from './post-drafts';
import { PostEditor } from './post-editor';

// Editing a short post, who may reply or quote it, and its edit history.

const alice = testProfile();
const image = (id: string, altText: string | null): Media => ({
  id,
  url: `/media/${id}.webp`,
  altText,
  width: 10,
  height: 10,
  contentType: 'image/webp',
});
const shortPost = (id: string, overrides: Partial<Post> = {}) =>
  testPost(id, { kind: 'post', title: null, body: 'Hello there', ...overrides });

describe('writing: post editing, reply and quote settings, edit history', () => {
  const api = { get: vi.fn(), post: vi.fn(), patch: vi.fn(), put: vi.fn(), delete: vi.fn() };
  const media = { upload: vi.fn(), updateAltText: vi.fn() };

  function setup(config: TestConfig = {}) {
    for (const fn of [...Object.values(api), ...Object.values(media)]) fn.mockReset();
    TestBed.configureTestingModule({
      providers: [
        ...providePageTesting({ config }).providers,
        { provide: Api, useValue: api },
        { provide: MediaApi, useValue: media },
        { provide: Session, useValue: testSession() },
      ],
    });
  }
  beforeEach(() => setup());
  afterEach(() => localStorage.clear());

  async function render<T>(component: Type<T>, inputs: Record<string, unknown>) {
    const fixture = TestBed.createComponent(component);
    for (const [name, value] of Object.entries(inputs)) fixture.componentRef.setInput(name, value);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return { fixture, root: fixture.nativeElement as HTMLElement };
  }
  const menuItems = (root: HTMLElement) =>
    [...root.querySelectorAll('.menu-panel button, .menu-panel a')].map((el) =>
      el.textContent?.trim()
    );
  function click(root: HTMLElement, text: string) {
    const button = [...root.querySelectorAll('button')].find(
      (el) => el.textContent?.trim() === text
    );
    if (!button) throw new Error(`No button "${text}"`);
    button.click();
  }
  async function settled(fixture: { detectChanges(): void; whenStable(): Promise<unknown> }) {
    await settle();
    await settle();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
  }

  it('offers editing and reply and quote settings to editors only', async () => {
    let { root } = await render(PostCard, { post: shortPost('p1') });
    expect(menuItems(root)).toEqual([
      'Copy link',
      'Edit post',
      'Who can reply or quote',
      'Pin to profile',
      'Delete post',
      'Delete and rewrite',
    ]);

    ({ root } = await render(PostCard, {
      post: shortPost('p2', {
        canEdit: false,
        workspaceId: 'theirs',
        author: testProfile({ id: 'bob', handle: 'bob' }),
      }),
    }));
    expect(menuItems(root)).toEqual(['Copy link', 'Report post', 'Mute or block @bob']);
    expect(root.querySelector('.menu-panel a')?.getAttribute('href')).toBe('/u/bob');

    // An article is edited in its editor.
    ({ root } = await render(PostCard, { post: testPost('a1', { status: 'draft' }) }));
    expect(menuItems(root)).toEqual(['Edit article', 'Who can reply or quote', 'Delete post']);
  });

  it('deletes a post and puts its text into the box for a new one, below what is unsent', async () => {
    const write = vi.spyOn(TestBed.inject(PageFields), 'write').mockResolvedValue(undefined);
    const drafts = TestBed.inject(PostDrafts);
    drafts.open(teamWorkspace).body = 'Unsent';
    const post = shortPost('p1', {
      author: testProfile({ id: teamWorkspace.externalId }),
      body: 'For the team only',
      audience: 'team',
      workspaceId: teamWorkspace.id,
      replyPolicy: 'nobody',
    });
    const { fixture, root } = await render(PostCard, { post });
    const changed = vi.fn();
    fixture.componentInstance.changed.subscribe(changed);
    api.delete.mockResolvedValue(undefined);
    click(root, 'Delete and rewrite');
    fixture.detectChanges();
    expect(root.querySelector('.inline-confirm')?.textContent).toContain('write it again?');
    root.querySelector<HTMLButtonElement>('.inline-confirm .btn-danger')!.click();
    await settled(fixture);
    expect(api.delete).toHaveBeenCalledExactlyOnceWith('/posts/p1');
    expect(changed).toHaveBeenCalledExactlyOnceWith(null);
    expect(write).toHaveBeenCalledExactlyOnceWith(teamWorkspace.slug);
    expect(drafts.open(teamWorkspace)).toMatchObject({
      body: 'Unsent\n\nFor the team only',
      team: teamWorkspace.id,
      replies: 'nobody',
    });
  });

  it('offers to rewrite only a post that stands alone', async () => {
    for (const post of [
      shortPost('reply', { replyToId: 'p0' }),
      shortPost('quote', { quote: { id: 'p0', post: null } }),
      shortPost('thread', { threadCount: 2 }),
      shortPost('draft', { status: 'draft' }),
      shortPost('agent', { author: testProfile({ id: 'bot', kind: 'agent' }) }),
    ]) {
      const { root } = await render(PostCard, { post });
      expect(menuItems(root), post.id).toContain('Delete post');
      expect(menuItems(root), post.id).not.toContain('Delete and rewrite');
    }
  });

  it('saves against the version opened for editing even if the card has refreshed', async () => {
    const post = shortPost('p1');
    const { fixture, root } = await render(PostEditor, { post });
    const box = root.querySelector('textarea')!;
    box.value = 'My unsaved change';
    box.dispatchEvent(new Event('input'));
    fixture.componentRef.setInput('post', {
      ...post,
      body: 'Another edit',
      updatedAt: '2026-12-10T10:00:00Z',
    });
    fixture.detectChanges();
    api.patch.mockRejectedValue(new Error('An editor saved first.'));
    await fixture.componentInstance.save();
    expect(api.patch).toHaveBeenCalledWith('/posts/p1', {
      body: 'My unsaved change',
      mediaIds: [],
      expectedUpdatedAt: post.updatedAt,
    });
    expect(box.value).toBe('My unsaved change');
  });

  it('saves on Ctrl+Enter and ⌘+Enter', async () => {
    api.patch.mockImplementation((_path: string, changes: object) =>
      Promise.resolve(shortPost('p1', changes))
    );
    for (const key of [{ ctrlKey: true }, { metaKey: true }]) {
      api.patch.mockClear();
      const { fixture, root } = await render(PostEditor, { post: shortPost('p1') });
      const box = root.querySelector('textarea')!;
      box.value = 'Changed';
      box.dispatchEvent(new Event('input'));
      box.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, ...key }));
      await settled(fixture);
      expect(api.patch).toHaveBeenCalledOnce();
    }
  });

  it('copies the page for anyone on a public instance, else the one in the app', async () => {
    const readUrl = 'https://social.example.org/read/alice/p1';
    const writeText = vi.fn().mockResolvedValue(undefined);
    vi.stubGlobal('navigator', { clipboard: { writeText } });
    for (const visibility of ['private', 'public'] as const) {
      TestBed.resetTestingModule();
      setup({ settings: { visibility } });
      const { root } = await render(PostCard, { post: shortPost('p1', { readUrl }) });
      click(root, 'Copy link');
    }
    vi.unstubAllGlobals();
    expect(writeText.mock.calls).toEqual([[`${location.origin}/posts/p1`], [readUrl]]);
  });

  it('returns focus on Escape and closes post actions when focus or a click moves outside', async () => {
    const { root } = await render(PostCard, { post: shortPost('p1') });
    const actions = root.querySelector('details')!;
    const trigger = actions.querySelector('summary')!;
    const open = () => {
      actions.open = true;
      actions.dispatchEvent(new Event('toggle'));
    };
    open();
    const first = actions.querySelector('button')!;
    first.focus();
    first.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    expect(actions.open).toBe(false);
    expect(document.activeElement).toBe(trigger);
    open();
    root.click();
    expect(actions.open).toBe(false);
    open();
    root.querySelector<HTMLButtonElement>('.post-actions button')!.focus();
    expect(actions.open).toBe(false);
  });

  it('edits the text and images in place and saves alt text first', async () => {
    const post = shortPost('p1', { media: [image('m1', 'A cat'), image('m2', 'A dog')] });
    const { fixture, root } = await render(PostCard, { post });
    const changed = vi.fn();
    fixture.componentInstance.changed.subscribe(changed);
    click(root, 'Edit post');
    await settled(fixture);

    const field = root.querySelector<HTMLTextAreaElement>('#edit-body-p1')!;
    expect(field.value).toBe('Hello there');
    expect(document.activeElement).toBe(field);
    expect(root.querySelector('.post-body')).toBeNull();
    const alts = root.querySelectorAll<HTMLTextAreaElement>('app-media-attach textarea');
    expect([...alts].map((el) => el.value)).toEqual(['A cat', 'A dog']);

    field.value = 'Hello again';
    field.dispatchEvent(new Event('input'));
    alts[0].value = 'A sleeping cat';
    alts[0].dispatchEvent(new Event('input'));
    root.querySelector<HTMLButtonElement>('[aria-label="Remove image 2"]')!.click();
    await settled(fixture);

    const saved = shortPost('p1', {
      body: 'Hello again',
      media: [image('m1', 'A sleeping cat')],
      editedAt: '2026-12-10T10:00:00Z',
    });
    const order: string[] = [];
    media.updateAltText.mockImplementation(async () => {
      order.push('alt');
      return image('m1', 'A sleeping cat');
    });
    api.patch.mockImplementation(async () => {
      order.push('post');
      return saved;
    });
    click(root, 'Save');
    await settled(fixture);

    expect(media.updateAltText).toHaveBeenCalledWith('m1', 'A sleeping cat');
    expect(api.patch).toHaveBeenCalledWith('/posts/p1', {
      body: 'Hello again',
      mediaIds: ['m1'],
      expectedUpdatedAt: post.updatedAt,
    });
    expect(order).toEqual(['alt', 'post']);
    expect(changed).toHaveBeenCalledWith({ ...saved, repostedBy: null, repostedAt: null });
    expect(root.querySelector('app-post-editor')).toBeNull();
  });

  it('cancels without a request, and keeps Save off past the limit or with nothing left', async () => {
    setup({ settings: { shortPostCharacters: 5 } });
    const { fixture, root } = await render(PostCard, { post: shortPost('p1', { body: 'Hi' }) });
    click(root, 'Edit post');
    await settled(fixture);
    const field = root.querySelector<HTMLTextAreaElement>('#edit-body-p1')!;
    const save = () =>
      [...root.querySelectorAll<HTMLButtonElement>('app-post-editor button')].find(
        (el) => el.textContent?.trim() === 'Save'
      )!;

    field.value = 'Too long';
    field.dispatchEvent(new Event('input'));
    await settled(fixture);
    expect(save().disabled).toBe(true);
    expect(root.textContent).toContain('8 / 5');

    field.value = '   ';
    field.dispatchEvent(new Event('input'));
    await settled(fixture);
    expect(save().disabled).toBe(true);

    // Leaving asks first while something would be lost, with Escape too.
    field.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    await settled(fixture);
    expect(root.querySelector('[role="alertdialog"]')?.textContent).toContain(
      'Discard your changes?'
    );
    click(root, 'Keep editing');
    await settled(fixture);
    expect(root.querySelector('[role="alertdialog"]')).toBeNull();
    expect(field.value).toBe('   ');
    expect(document.activeElement).toBe(field);

    click(root, 'Cancel');
    await settled(fixture);
    click(root, 'Discard changes');
    await settled(fixture);
    expect(root.querySelector('app-post-editor')).toBeNull();
    expect(root.querySelector('.post-body')?.textContent).toContain('Hi');
    expect(api.patch).not.toHaveBeenCalled();
  });

  it('closes an unchanged edit at once', async () => {
    const post = shortPost('p1', { media: [image('m1', 'A cat')] });
    const { fixture, root } = await render(PostCard, { post });
    click(root, 'Edit post');
    await settled(fixture);
    click(root, 'Cancel');
    await settled(fixture);
    expect(root.querySelector('app-post-editor')).toBeNull();
  });

  it('keeps an image that never had alt text, but not one whose alt text was cleared', () => {
    setup({ settings: { media: { requireAltText: true } } });
    const fixture = TestBed.createComponent(MediaAttach);
    fixture.detectChanges();
    const attach = fixture.componentInstance;
    attach.buffer().load([image('old', null), image('described', 'A tree')]);
    expect(attach.ready()).toBe(true);
    expect(attach.buffer().ids()).toEqual(['old', 'described']);

    attach.setAltText(attach.items()[1], '  ');
    expect(attach.ready()).toBe(false);
  });

  it('changes who can reply or quote; a reply sets only quotes', async () => {
    const post = shortPost('p1', { replyPolicy: 'anyone', quotePolicy: 'followers' });
    const { fixture, root } = await render(PostCard, { post });
    const changed = vi.fn();
    fixture.componentInstance.changed.subscribe(changed);
    click(root, 'Who can reply or quote');
    await settled(fixture);

    const dialog = root.querySelector('[role="dialog"]')!;
    const replies = dialog.querySelector<HTMLSelectElement>('#settings-replies')!;
    const quotes = dialog.querySelector<HTMLSelectElement>('#settings-quotes')!;
    expect(replies.value).toBe('anyone');
    expect(quotes.value).toBe('followers');
    replies.value = 'nobody';
    replies.dispatchEvent(new Event('change'));
    const saved = { ...post, replyPolicy: 'nobody' as const };
    api.patch.mockResolvedValue(saved);
    click(root, 'Save');
    await settled(fixture);
    expect(api.patch).toHaveBeenCalledWith('/posts/p1', {
      quotes: 'followers',
      replies: 'nobody',
      expectedUpdatedAt: post.updatedAt,
    });
    expect(changed).toHaveBeenCalledWith({ ...saved, repostedBy: null, repostedAt: null });
    expect(root.querySelector('[role="dialog"]')).toBeNull();

    const reply = shortPost('r1', { replyToId: 'p1', replyPolicy: 'nobody' });
    const second = await render(PostCard, { post: reply });
    click(second.root, 'Who can reply or quote');
    await settled(second.fixture);
    expect(second.root.querySelector('#settings-replies')).toBeNull();
    expect(second.root.textContent).toContain('set by the conversation’s first post');
    api.patch.mockResolvedValue(reply);
    click(second.root, 'Save');
    await settled(second.fixture);
    expect(api.patch).toHaveBeenLastCalledWith('/posts/r1', {
      quotes: 'anyone',
      expectedUpdatedAt: reply.updatedAt,
    });

    // Escape closes it without saving.
    click(second.root, 'Who can reply or quote');
    await settled(second.fixture);
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
    await settled(second.fixture);
    expect(second.root.querySelector('[role="dialog"]')).toBeNull();
    expect(api.patch).toHaveBeenCalledTimes(2);
  });

  it('opens the edit history from "Edited", for readers too', async () => {
    const versions: PostVersion[] = [
      {
        number: 2,
        title: '',
        actor: null,
        createdAt: '2026-12-10T10:00:00Z',
        published: true,
        body: 'Hello again',
        imageCount: 0,
      },
      {
        number: 1,
        title: '',
        actor: null,
        createdAt: '2026-12-10T09:00:00Z',
        published: true,
        body: 'Hello there',
        imageCount: 2,
      },
    ];
    api.get.mockResolvedValue({ items: versions });
    const post = shortPost('p1', { canEdit: false, editedAt: '2026-12-10T10:00:00Z' });
    const { fixture, root } = await render(PostCard, { post });
    const edited = root.querySelector<HTMLButtonElement>('button.post-edited')!;
    expect(edited.textContent?.trim()).toBe('· Edited');
    edited.click();
    await settled(fixture);

    expect(api.get).toHaveBeenCalledWith('/posts/p1/revisions');
    const dialog = root.querySelector('[role="dialog"]')!;
    expect(dialog.textContent).toContain('Edit history');
    const items = [...dialog.querySelectorAll('li')].map((li) => li.textContent);
    expect(items[0]).toContain('Current version');
    expect(items[0]).toContain('Hello again');
    expect(items[1]).toContain('Version 1');
    expect(items[1]).toContain('Hello there');
    expect(items[1]).toContain('2 images');
    expect(dialog.textContent).not.toContain(' by ');

    dialog.querySelector<HTMLButtonElement>('[aria-label="Close"]')!.click();
    await settled(fixture);
    expect(root.querySelector('[role="dialog"]')).toBeNull();
  });

  it('says when an edit happened before history was kept; articles keep a plain label', async () => {
    api.get.mockResolvedValue({ items: [] });
    const { fixture, root } = await render(PostCard, {
      post: shortPost('p1', { editedAt: '2026-12-01T10:00:00Z' }),
    });
    root.querySelector<HTMLButtonElement>('button.post-edited')!.click();
    await settled(fixture);
    expect(root.textContent).toContain('Earlier versions of this post weren’t kept.');

    const article = await render(PostCard, {
      post: testPost('a1', { editedAt: '2026-12-01T10:00:00Z' }),
    });
    expect(article.root.querySelector('button.post-edited')).toBeNull();
    expect(article.root.querySelector('span.post-edited')?.textContent).toContain('Edited');
  });

  it('labels a scheduled draft and says why a schedule failed', async () => {
    const { root } = await render(PostCard, {
      post: testPost('a1', {
        status: 'draft',
        publishAt: '2026-12-24T09:00:00Z',
        scheduleProblem: null,
      }),
    });
    expect(root.querySelector('.draft-label')?.textContent).toContain('Scheduled for Dec 24');

    const failed = await render(PostCard, {
      post: testPost('a2', {
        status: 'draft',
        publishAt: null,
        scheduleProblem: 'It wasn’t published at its scheduled time: moderators hid it.',
      }),
    });
    expect(failed.root.querySelector('.draft-label')?.textContent?.trim()).toBe('Draft');
    expect(failed.root.querySelector('.schedule-problem')?.textContent).toContain(
      'moderators hid it'
    );
  });
});
