import { Type, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import { WorkspaceService } from '@/core/workspaces';
import {
  personalWorkspace,
  providePageTesting,
  teamWorkspace,
  testPost,
  testProfile,
  testSession,
} from '@/features/testing';
import type { Post } from '@/api/types';
import { Composer } from './composer';
import { PostCard } from './post-card';
import { QuoteEmbed } from './quote-embed';

const bob = testProfile({ id: 'bob', handle: 'bob', name: 'Bob' });
const shortPost = (id: string, overrides: Partial<Post> = {}) =>
  testPost(id, { kind: 'post', title: null, author: bob, canEdit: false, ...overrides });

describe('quotes, reposts and mentions in post components', () => {
  const api = { get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() };
  beforeEach(() => {
    for (const fn of Object.values(api)) fn.mockReset();
    TestBed.configureTestingModule({
      providers: [
        ...providePageTesting().providers,
        { provide: Api, useValue: api },
        { provide: Session, useValue: testSession() },
      ],
    });
  });

  function render<T>(component: Type<T>, inputs: Record<string, unknown>) {
    const fixture = TestBed.createComponent(component);
    for (const [name, value] of Object.entries(inputs)) fixture.componentRef.setInput(name, value);
    fixture.detectChanges();
    return { fixture, root: fixture.nativeElement as HTMLElement };
  }

  const quoteButton = (root: HTMLElement) =>
    root.querySelector<HTMLButtonElement>('button[aria-label^="Quote"]')!;
  const publishQuote = (fixture: ComponentFixture<unknown>, quote: Post) =>
    fixture.debugElement.query(By.directive(Composer)).componentInstance.published.emit(quote);

  it('shows an unavailable quote without any of its content', () => {
    const { root } = render(QuoteEmbed, { quote: { id: 'secret', post: null } });
    expect(root.textContent?.trim()).toBe('This post is unavailable.');
    expect(root.querySelector('a')).toBeNull();
  });

  it('embeds a readable quoted post with a link to it', () => {
    const quoted = shortPost('quoted', { body: 'The original thought', audience: 'team' });
    const { root } = render(QuoteEmbed, { quote: { id: quoted.id, post: quoted } });
    expect(root.querySelector('a')?.getAttribute('href')).toBe('/posts/quoted');
    expect(root.textContent).toContain('The original thought');
    expect(root.textContent).toContain('Team only');
  });

  it('marks a post edited after publication, and only then', () => {
    const edited = render(PostCard, {
      post: shortPost('e', { editedAt: '2026-11-07T09:30:00Z' }),
    }).root.querySelector('.post-edited');
    expect(edited?.textContent?.trim()).toBe('· Edited');
    expect(edited?.getAttribute('title')).toMatch(/^Edited Nov 7, 2026/);
    expect(
      render(PostCard, { post: shortPost('n') }).root.querySelector('.post-edited')
    ).toBeNull();
  });

  it('says what a person decided about an agent’s post', () => {
    const text = (overrides: Partial<Post>) =>
      render(PostCard, { post: shortPost('p', overrides) }).root.textContent;
    expect(text({ status: 'waiting' })).toContain('Waiting for approval');
    const declined = text({ status: 'declined', declineReason: 'Not about our work' });
    expect(declined).toMatch(/Declined\s*Not about our work/);
    expect(text({ approved: true })).toContain('Checked by a person');
    expect(text({})).not.toMatch(/Waiting|Declined|Checked/);
  });

  it('pins and unpins a published post its editor may change, and labels it only where asked', async () => {
    const own = shortPost('own', { canEdit: true });
    const { fixture, root } = render(PostCard, { post: own });
    const changed = vi.fn();
    fixture.componentInstance.changed.subscribe(changed);
    const pin = () =>
      [...root.querySelectorAll<HTMLButtonElement>('.menu-panel button')].find((b) =>
        /pin/i.test(b.textContent ?? '')
      );
    expect(pin()?.textContent?.trim()).toBe('Pin to profile');
    api.put.mockResolvedValue({ ...own, pinned: true });
    pin()!.click();
    await fixture.whenStable();
    expect(api.put).toHaveBeenCalledWith('/posts/own/pin');
    expect(changed).toHaveBeenLastCalledWith(expect.objectContaining({ id: 'own', pinned: true }));

    fixture.componentRef.setInput('post', { ...own, pinned: true });
    fixture.detectChanges();
    expect(pin()?.textContent?.trim()).toBe('Unpin from profile');
    expect(root.querySelector('.pinned-label')).toBeNull();
    fixture.componentRef.setInput('showPinned', true);
    fixture.detectChanges();
    expect(root.querySelector('.pinned-label')?.textContent?.trim()).toBe('Pinned');
    api.delete.mockResolvedValue({ ...own, pinned: false });
    pin()!.click();
    await fixture.whenStable();
    expect(api.delete).toHaveBeenCalledWith('/posts/own/pin');

    // Drafts, other people's posts and hidden posts offer no pin.
    for (const other of [
      shortPost('draft', { canEdit: true, status: 'draft' }),
      shortPost('theirs'),
      shortPost('hidden', { canEdit: true, hidden: true }),
    ]) {
      const card = render(PostCard, { post: other }).root;
      expect(card.textContent).not.toContain('Pin to profile');
    }
  });

  it('names the agent behind a team post, or says only that an agent wrote it', () => {
    const team = testProfile({
      id: 'team',
      handle: 'research',
      name: 'Research',
      kind: 'team',
    });
    const scout = testProfile({
      id: 'scout',
      handle: 'scout',
      name: 'Scout',
      kind: 'agent',
    });
    const named = render(PostCard, {
      post: shortPost('t', { author: team, viaAgent: { agent: scout } }),
    }).root.querySelector('.via-agent');
    expect(named?.querySelector('a')?.getAttribute('href')).toBe('/u/scout');
    expect(named?.textContent?.replace(/\s+/g, ' ').trim()).toBe('Via Scout Agent');
    const unnamed = render(PostCard, {
      post: shortPost('u', { author: team, viaAgent: { agent: null } }),
    }).root.querySelector('.via-agent');
    expect(unnamed?.querySelector('a')).toBeNull();
    expect(unnamed?.textContent?.trim()).toBe('Via an agent');
    expect(render(PostCard, { post: shortPost('h') }).root.querySelector('.via-agent')).toBeNull();
  });

  it('marks a repost entry and keeps the header after a reaction refreshes the post', async () => {
    const carol = testProfile({ id: 'carol', handle: 'carol', name: 'Carol' });
    const entry = shortPost('p', { repostedBy: carol, repostedAt: '2026-11-07T09:00:00Z' });
    const { fixture, root } = render(PostCard, { post: entry });
    expect(root.querySelector('.repost-header')?.textContent).toContain('Carol');
    expect(root.querySelector('.repost-header a')?.getAttribute('href')).toBe('/u/carol');
    const changed = vi.fn();
    fixture.componentInstance.changed.subscribe(changed);
    api.put.mockResolvedValue(undefined);
    api.get.mockResolvedValue({ post: shortPost('p', { liked: true, likeCount: 1 }) });
    await fixture.componentInstance.toggle('like');
    expect(changed.mock.calls[0][0]).toMatchObject({ liked: true, repostedBy: carol });
  });

  it('links mentions and renders quotes inside the card', () => {
    const quoted = shortPost('original', { body: 'Original' });
    const post = shortPost('q', {
      body: 'Agree with @bob and @nobody',
      mentions: ['bob'],
      quote: { id: quoted.id, post: quoted },
      quoteCount: 2,
    });
    const { root } = render(PostCard, { post });
    const links = Array.from(root.querySelectorAll('.post-body a')).map((a) => a.textContent);
    expect(links).toEqual(['@bob']);
    expect(root.querySelector('.quote-embed')?.textContent).toContain('Original');
    expect(root.querySelector('[aria-label="Quote, 2 quotes"]')).not.toBeNull();
  });

  it('opens a quote composer and reports the published quote', async () => {
    const original = shortPost('original');
    const { fixture, root } = render(PostCard, { post: original });
    const quoted = vi.fn();
    const changed = vi.fn();
    fixture.componentInstance.quoted.subscribe(quoted);
    fixture.componentInstance.changed.subscribe(changed);
    quoteButton(root).click();
    fixture.detectChanges();
    expect(root.querySelector('.quote-composer .quote-embed')).not.toBeNull();
    const created = shortPost('created', { author: testProfile() });
    publishQuote(fixture, created);
    fixture.detectChanges();
    expect(quoted).toHaveBeenCalledWith(created);
    expect(changed.mock.calls[0][0]).toMatchObject({ id: 'original', quoteCount: 1 });
    expect(root.querySelector('.quote-composer')).toBeNull();
    expect(root.querySelector('a[href="/posts/created"]')?.textContent).toBe('View it');
  });

  it('gives the focus back to the Quote button when the quote composer closes', async () => {
    const { fixture, root } = render(PostCard, { post: shortPost('original') });
    document.body.appendChild(root);
    for (const close of [
      () => publishQuote(fixture, shortPost('created', { author: testProfile() })),
      () => root.querySelector<HTMLButtonElement>('.quote-composer .btn-ghost')!.click(),
    ]) {
      quoteButton(root).click();
      fixture.detectChanges();
      close();
      fixture.detectChanges();
      await new Promise((resolve) => setTimeout(resolve));
      expect(root.querySelector('.quote-composer')).toBeNull();
      expect(document.activeElement).toBe(quoteButton(root));
      (document.activeElement as HTMLElement).blur();
    }
    root.remove();
  });

  it('publishes a quote as the current workspace, and one of team-only content for that team', async () => {
    TestBed.inject(WorkspaceService).select(personalWorkspace.slug);
    api.post.mockResolvedValue(shortPost('created'));
    const { fixture } = render(Composer, { quoteOf: shortPost('public') });
    fixture.componentInstance.draft().body = 'My take';
    await fixture.componentInstance.publish();
    expect(api.post.mock.calls[0][1]).toMatchObject({
      authorId: 'alice',
      audience: 'instance',
      quoteOfId: 'public',
      replyToId: null,
    });

    const team = TestBed.createComponent(Composer);
    team.componentRef.setInput(
      'quoteOf',
      shortPost('internal', { audience: 'team', workspaceId: teamWorkspace.id })
    );
    team.componentInstance.draft().body = 'Internal take';
    team.detectChanges();
    await team.whenStable();
    const root = team.nativeElement as HTMLElement;
    expect(root.querySelector('[name="audience"]')).toBeNull();
    expect(root.textContent).toContain('Only Design studio can see it');
    await team.componentInstance.publish();
    expect(api.post.mock.calls[1][1]).toMatchObject({
      authorId: 'alice',
      audience: 'team',
      teamId: teamWorkspace.id,
      quoteOfId: 'internal',
    });
  });

  it('refuses to quote team-only content of a team the person is not in', async () => {
    const { fixture } = render(Composer, {
      quoteOf: shortPost('theirs', { audience: 'team', workspaceId: 'someone-elses-team' }),
    });
    fixture.componentInstance.draft().body = 'Leak?';
    await fixture.componentInstance.publish();
    expect(api.post).not.toHaveBeenCalled();
  });
});
