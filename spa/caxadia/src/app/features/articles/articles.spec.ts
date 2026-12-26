import { Type, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { ActivatedRoute, ParamMap, Router, convertToParamMap } from '@angular/router';
import { HttpErrorResponse } from '@angular/common/http';
import { Subject } from 'rxjs';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { DeviceDrafts } from '@jagveerllc/platform/auth';
import { ShareButton } from '@jagveerllc/platform/ui';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import { WorkspaceService } from '@/core/workspaces';
import {
  type TestConfig,
  deferred,
  personalWorkspace,
  providePageTesting,
  settle,
  teamWorkspace,
  testPost,
  testProfile,
  testSession,
} from '@/features/testing';
import type { ArticleRevisionDetail, Me, Post } from '@/api/types';
import { PostCard } from '../posts/post-card';
import { ArticleReader } from './article-reader';
import { ArticleBySlugPage } from './article-by-slug.page';
import { ArticleEditorPage, ArticlesPage } from './articles.page';

const alice = testProfile();

function setup(config: TestConfig = {}, signedIn = true) {
  const api = { get: vi.fn(), post: vi.fn(), patch: vi.fn(), put: vi.fn(), delete: vi.fn() };
  const params = new Subject<ParamMap>();
  TestBed.configureTestingModule({
    providers: [
      ...providePageTesting({ config, signedIn }).providers,
      { provide: Api, useValue: api },
      { provide: ActivatedRoute, useValue: { paramMap: params, snapshot: {} } },
      { provide: Session, useValue: testSession(signedIn ? undefined : null) },
    ],
  });
  const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  return { api, params, navigate };
}

function render<T>(component: Type<T>, inputs: Record<string, unknown> = {}) {
  const fixture = TestBed.createComponent(component);
  for (const [name, value] of Object.entries(inputs)) fixture.componentRef.setInput(name, value);
  fixture.detectChanges();
  return { fixture, root: fixture.nativeElement as HTMLElement };
}

describe('article reader', () => {
  it("shows the server's HTML, and Angular's sanitizer still removes anything active", () => {
    setup();
    const article = testPost('a1', {
      body: 'Raw markdown, never shown as HTML',
      html: '<h1>Heading</h1><p>Text <a href="https://example.org" rel="nofollow ugc noopener noreferrer">link</a></p><script>window.hacked = true</script><img src=x onerror="window.hacked = true">',
    });
    const { root } = render(ArticleReader, { post: article });
    const prose = root.querySelector('.article-html')!;
    expect(prose.querySelector('h1')?.textContent).toBe('Heading');
    expect(prose.querySelector('a')?.getAttribute('rel')).toBe('nofollow ugc noopener noreferrer');
    expect(prose.querySelector('script')).toBeNull();
    expect(prose.querySelector('[onerror]')).toBeNull();
    expect(root.textContent).not.toContain('Raw markdown');
  });

  it('opens a mention the server linked in the app, and leaves other links alone', () => {
    setup();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    const { root } = render(ArticleReader, {
      post: testPost('a1', {
        html: '<p>Thanks <a class="mention" href="/u/bob-the-2nd">@bob-the-2nd</a> and <a href="https://example.org" rel="nofollow ugc noopener noreferrer">a site</a></p>',
        mentions: ['bob-the-2nd'],
      }),
    });
    const mention = root.querySelector<HTMLAnchorElement>('.article-html a.mention')!;
    expect(mention.getAttribute('href')).toBe('/u/bob-the-2nd');
    const click = new MouseEvent('click', { bubbles: true, cancelable: true, button: 0 });
    mention.dispatchEvent(click);
    expect(click.defaultPrevented).toBe(true);
    expect(navigate).toHaveBeenCalledWith('/u/bob-the-2nd');

    const external = new MouseEvent('click', { bubbles: true, cancelable: true, button: 0 });
    root.querySelector<HTMLAnchorElement>('.article-html a:not(.mention)')!.dispatchEvent(external);
    expect(external.defaultPrevented).toBe(false);
    const newTab = new MouseEvent('click', { bubbles: true, cancelable: true, ctrlKey: true });
    mention.dispatchEvent(newTab);
    expect(newTab.defaultPrevented).toBe(false);
    expect(navigate).toHaveBeenCalledTimes(1);
  });

  it('offers to tell you of the next one, below somebody else’s published article', () => {
    const offered = (changes: Partial<Post>, signedIn = true) => {
      TestBed.resetTestingModule();
      setup({}, signedIn);
      const { root } = render(ArticleReader, { post: testPost('a1', changes) });
      return root.querySelector('app-article-notices')?.textContent?.trim();
    };
    const author = testProfile({ id: 'ws_bob', handle: 'bob', name: 'Bob' });
    expect(offered({ author })).toBe('Notify me of new articles');
    expect(offered({ author: { ...author, subscribed: true } })).toBe('Stop article notifications');
    expect(offered({ author }, false)).toBeUndefined();
    expect(offered({ author, status: 'draft' })).toBeUndefined();
    expect(offered({ author: alice })).toBeUndefined();
  });

  it('falls back to plain text when there is no rendered body', () => {
    setup();
    const { root } = render(ArticleReader, {
      post: testPost('a1', { body: '<b>not html</b>', html: null }),
    });
    expect(root.querySelector('.article-plain')?.textContent).toBe('<b>not html</b>');
    expect(root.querySelector('b')).toBeNull();
  });

  it('shows the first attachment as the cover', () => {
    setup();
    const media = [
      {
        id: 'm1',
        url: '/api/media/m1/content',
        altText: 'A harbour',
        width: 800,
        height: 400,
        contentType: 'image/jpeg',
      },
      {
        id: 'm2',
        url: '/api/media/m2/content',
        altText: null,
        width: 10,
        height: 10,
        contentType: 'image/png',
      },
    ];
    const { root } = render(ArticleReader, { post: testPost('a1', { html: '<p>x</p>', media }) });
    const images = root.querySelectorAll('.article-cover img');
    expect(images).toHaveLength(1);
    expect(images[0].getAttribute('src')).toBe('/api/media/m1/content');
    expect(images[0].getAttribute('alt')).toBe('A harbour');
  });

  describe('sharing', () => {
    const readUrl = 'https://social.example.org/read/alice/title-a1';

    it('is for published articles: the page for anyone where there is one, else the one in the app', () => {
      const shared = (visibility: 'public' | 'private', post: Parameters<typeof testPost>[1]) => {
        TestBed.resetTestingModule();
        setup({ settings: { visibility } });
        return render(ArticleReader, {
          post: testPost('a1', { readUrl, html: '', ...post }),
        })
          .fixture.debugElement.query(By.directive(ShareButton))
          ?.componentInstance.url();
      };
      const inTheApp = `${location.origin}/articles/a1`;
      expect(shared('public', {})).toBe(readUrl);
      expect(shared('public', { audience: 'team', readUrl: null })).toBe(inTheApp);
      expect(shared('private', {})).toBe(inTheApp);
      expect(shared('public', { status: 'draft' })).toBeUndefined();
    });
  });
});

describe('article card', () => {
  it('shows the title, the excerpt and the cover image', () => {
    setup();
    const media = [
      {
        id: 'm1',
        url: '/api/media/m1/content',
        altText: 'Cover',
        width: 2,
        height: 1,
        contentType: 'image/png',
      },
    ];
    const { root } = render(PostCard, {
      post: testPost('a1', { body: '# Markdown body', excerpt: 'Markdown body', media }),
    });
    expect(root.querySelector('.article-preview h2')?.textContent).toBe('Title a1');
    expect(root.querySelector('.article-preview p')?.textContent).toBe('Markdown body');
    expect(root.querySelector('.article-card-cover')?.getAttribute('alt')).toBe('Cover');
  });
});

describe('article by slug', () => {
  it('opens the article the reader URL names', async () => {
    const { api, params, navigate } = setup();
    api.get.mockResolvedValue({ post: testPost('found'), replies: [] });
    render(ArticleBySlugPage);
    params.next(convertToParamMap({ handle: 'alice', slug: 'hello-world' }));
    await settle();
    expect(api.get).toHaveBeenCalledWith('/articles/by-slug/alice/hello-world');
    expect(navigate).toHaveBeenCalledWith(['/articles', 'found'], { replaceUrl: true });
  });

  it('says not found for anything this account cannot read', async () => {
    const { api, params, navigate } = setup();
    api.get.mockRejectedValue(
      new HttpErrorResponse({
        status: 404,
        error: { detail: 'Content was not found or is not available to you.' },
      })
    );
    const { fixture, root } = render(ArticleBySlugPage);
    params.next(convertToParamMap({ handle: 'alice', slug: 'secret' }));
    await settle();
    fixture.detectChanges();
    expect(navigate).not.toHaveBeenCalled();
    expect(root.textContent).toContain('Article not found');
    expect(root.textContent).toContain('Content was not found or is not available to you.');
  });
});

describe('article editor: preview and history', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  async function editor(api: ReturnType<typeof setup>['api'], id: string | null) {
    const fixture = TestBed.createComponent(ArticleEditorPage);
    const page = fixture.componentInstance;
    await page.load(id);
    fixture.detectChanges();
    return { fixture, page, root: fixture.nativeElement as HTMLElement };
  }

  it.each([null, 'a1'])(
    'does not fetch private data for a signed-out editor visit (%s)',
    async (id) => {
      const { api } = setup({ settings: { visibility: 'public' } }, false);
      const load = vi.spyOn(TestBed.inject(WorkspaceService), 'ensureLoaded');
      const { root } = await editor(api, id);
      expect(load).not.toHaveBeenCalled();
      expect(api.get).not.toHaveBeenCalled();
      expect(root.textContent).toContain('Sign in to write.');
      expect(root.querySelector('.banner.error')).toBeNull();
    }
  );

  it("previews with the server's renderer after a pause, and ignores stale answers", async () => {
    const { api } = setup();
    const { fixture, page, root } = await editor(api, null);
    page.title = 'Draft';
    page.body = 'First';
    const first = deferred<{ html: string }>();
    api.post.mockReturnValueOnce(first.promise).mockResolvedValueOnce({ html: '<p>Second</p>' });
    page.setView('split');
    await vi.advanceTimersByTimeAsync(0);
    expect(api.post).toHaveBeenCalledWith('/articles/preview', { title: 'Draft', body: 'First' });

    // Typing again: one call after the pause, and the first (slower) answer is dropped.
    page.body = 'Second';
    page.changed();
    page.changed();
    await vi.advanceTimersByTimeAsync(399);
    expect(api.post).toHaveBeenCalledTimes(1);
    await vi.advanceTimersByTimeAsync(1);
    expect(api.post).toHaveBeenCalledTimes(2);
    first.resolve({ html: '<p>First</p>' });
    await vi.advanceTimersByTimeAsync(0);
    expect(page.previewHtml()).toBe('<p>Second</p>');
    fixture.detectChanges();
    expect(root.querySelector('.article-preview-pane .article-html')?.innerHTML).toBe(
      '<p>Second</p>'
    );
    expect(root.querySelector('#article-body')).not.toBeNull();

    // An unchanged body isn't rendered again; the preview alone hides the editor.
    page.setView('preview');
    await vi.advanceTimersByTimeAsync(0);
    expect(api.post).toHaveBeenCalledTimes(2);
    fixture.detectChanges();
    expect(root.querySelector('#article-body')).toBeNull();
  });

  it('shows a preview failure where it happened', async () => {
    const { api } = setup();
    const { page } = await editor(api, null);
    page.body = 'x';
    api.post.mockRejectedValue(
      new HttpErrorResponse({
        status: 400,
        error: { detail: 'Body must be at most 50000 characters.' },
      })
    );
    page.setView('preview');
    await vi.advanceTimersByTimeAsync(0);
    expect(page.previewError()).toBe('Body must be at most 50000 characters.');
  });

  it('ignores a late preview after reverting to the already rendered body', async () => {
    const { api } = setup();
    const { page } = await editor(api, null);
    const pending = deferred<{ html: string }>();
    api.post.mockResolvedValueOnce({ html: '<p>Saved</p>' }).mockReturnValueOnce(pending.promise);
    page.body = 'Saved';
    page.setView('split');
    await vi.advanceTimersByTimeAsync(0);
    page.body = 'Edit';
    page.changed();
    await vi.advanceTimersByTimeAsync(400);
    page.body = 'Saved';
    page.changed();
    await vi.advanceTimersByTimeAsync(400);
    pending.resolve({ html: '<p>Edit</p>' });
    await vi.advanceTimersByTimeAsync(0);
    expect(api.post).toHaveBeenCalledTimes(2);
    expect(page.previewHtml()).toBe('<p>Saved</p>');
  });

  it('keeps the last version chosen for restoration when requests finish out of order', async () => {
    const { api } = setup();
    api.get.mockResolvedValueOnce({ post: testPost('a1') });
    const { page } = await editor(api, 'a1');
    const pending = deferred<{ number: number }>();
    api.get.mockReturnValueOnce(pending.promise).mockResolvedValueOnce({ number: 2 });
    const earlier = page.showRevision(1);
    await page.showRevision(2);
    page.confirmingRestore.set(true);
    pending.resolve({ number: 1 });
    await earlier;
    expect(page.selected()?.number).toBe(2);
  });

  it('lists revisions, shows one and restores it into the article', async () => {
    const { api } = setup();
    api.get.mockResolvedValueOnce({ post: testPost('a1', { title: 'Now', body: 'Current text' }) });
    const { fixture, page, root } = await editor(api, 'a1');
    const items = [
      { number: 2, title: 'Now', actor: alice, createdAt: '2026-11-18T12:00:00Z', published: true },
      {
        number: 1,
        title: 'Then',
        actor: null,
        createdAt: '2026-11-17T12:00:00Z',
        published: false,
      },
    ];
    const old: ArticleRevisionDetail = { ...items[1], body: 'Old text', html: '<p>Old text</p>' };
    api.get
      .mockResolvedValueOnce({ items })
      .mockResolvedValueOnce(old)
      .mockResolvedValueOnce({ items });

    await page.toggleHistory();
    fixture.detectChanges();
    expect(api.get).toHaveBeenLastCalledWith('/posts/a1/revisions');
    const entries = root.querySelectorAll('.revision-list button');
    expect(entries).toHaveLength(2);
    expect(entries[0].textContent).toContain('Published');
    expect(entries[1].textContent).toContain('Someone');

    await page.showRevision(1);
    fixture.detectChanges();
    expect(root.querySelector('.revision-view .article-html')?.innerHTML).toBe('<p>Old text</p>');

    page.body = 'Unsaved edit';
    page.confirmingRestore.set(true);
    fixture.detectChanges();
    expect(root.textContent).toContain('Restore version 1?');
    expect(page.restoreMessage()).toContain("replace the published article's at once");
    expect(page.restoreMessage()).toContain('unsaved changes are discarded');

    api.post.mockResolvedValueOnce(testPost('a1', { title: 'Then', body: 'Old text' }));
    await page.restore();
    expect(api.post).toHaveBeenCalledWith(
      '/posts/a1/revisions/1/restore?expectedUpdatedAt=' +
        encodeURIComponent(testPost('a1').updatedAt)
    );
    expect([page.title, page.body]).toEqual(['Then', 'Old text']);
    expect(page.dirty()).toBe(false);
    expect(page.message()).toBe('Version 1 restored and published.');
    expect(page.selected()).toBeNull();
    expect(api.get).toHaveBeenLastCalledWith('/posts/a1/revisions');
  });

  it('keeps the content and says why when a restore is refused', async () => {
    const { api } = setup();
    api.get.mockResolvedValueOnce({ post: testPost('a1', { body: 'Current text' }) });
    const { page } = await editor(api, 'a1');
    page.selected.set({
      number: 1,
      title: 'Then',
      actor: null,
      createdAt: '',
      published: false,
      body: 'Old',
      html: '',
    });
    api.post.mockRejectedValueOnce(
      new HttpErrorResponse({
        status: 402,
        error: {
          type: 'feature-not-included',
          detail: "Publishing articles isn't included in this workspace's plan.",
        },
      })
    );
    await page.restore();
    expect(page.body).toBe('Current text');
    expect(page.error()).toBe("Publishing articles isn't included in this workspace's plan.");
    expect(page.busy()).toBe(false);
  });

  it('offers history only for a saved article', async () => {
    const { api } = setup();
    const { root } = await editor(api, null);
    expect(root.querySelector('.history-toggle')).toBeNull();
  });
});

describe('article editor: schedules and unsaved work', () => {
  const now = new Date('2026-12-10T12:00:00Z');
  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] });
    vi.setSystemTime(now);
    localStorage.clear();
  });
  afterEach(() => {
    vi.useRealTimers();
    localStorage.clear();
  });

  async function editor(api: ReturnType<typeof setup>['api'], id: string | null) {
    const fixture = TestBed.createComponent(ArticleEditorPage);
    const page = fixture.componentInstance;
    await page.load(id);
    fixture.detectChanges();
    return { fixture, page, root: fixture.nativeElement as HTMLElement };
  }
  const draft = (overrides: Partial<Post> = {}) =>
    testPost('a1', { status: 'draft', title: 'Saved title', body: 'Saved body', ...overrides });
  /** What this device keeps of an article that wasn't saved. */
  const kept = (name = 'article.a1') =>
    TestBed.inject(DeviceDrafts).read<{ title: string; body: string; audience: string }>(name);

  it.each([true, false])(
    'shows a live article when cancellation loses the race (conflict %s)',
    async (conflict) => {
      const { api } = setup();
      api.get.mockResolvedValueOnce({ post: draft({ publishAt: '2026-12-24T09:00:00Z' }) });
      const { fixture, page, root } = await editor(api, 'a1');
      page.body = 'Local changes';
      const live = draft({
        status: 'published',
        publishedAt: now.toISOString(),
        updatedAt: now.toISOString(),
      });
      if (conflict) {
        api.patch.mockRejectedValueOnce(new HttpErrorResponse({ status: 409 }));
        api.get.mockResolvedValueOnce({ post: live });
      } else api.patch.mockResolvedValueOnce(live);
      await page.unschedule();
      fixture.detectChanges();
      expect(page.published()).toBe(true);
      expect(page.body).toBe('Local changes');
      expect(page.dirty()).toBe(true);
      expect(root.textContent).toContain('already published');
      expect(root.textContent).not.toContain('Save draft');
      expect(page.publishAt()).toBeNull();
      await page.save(false);
      expect(page.pendingSave()?.unpublish).toBe(true);
      expect(api.patch).toHaveBeenCalledOnce();
      api.patch.mockResolvedValueOnce(draft({ publishedAt: now.toISOString() }));
      await page.confirmSave();
      expect(api.patch).toHaveBeenLastCalledWith(
        '/posts/a1',
        expect.objectContaining({ status: 'draft', expectedUpdatedAt: live.updatedAt })
      );
      expect(page.audienceLocked()).toBe(true);
    }
  );

  it('allows changing a new team draft and confirms widening before saving', async () => {
    const { api } = setup();
    const teamDraft = draft({ workspaceId: teamWorkspace.id, audience: 'team' });
    api.get.mockResolvedValueOnce({ post: teamDraft });
    const { fixture, page, root } = await editor(api, 'a1');
    expect(root.querySelector<HTMLSelectElement>('#article-audience')!.disabled).toBe(false);
    expect(page.audience).toBe('team');
    page.audience = 'instance';
    await page.save(false);
    fixture.detectChanges();
    expect(root.textContent).toContain('Change the draft audience?');
    expect(root.textContent).toContain('without publishing it');
    expect(root.querySelector('[data-testid="confirm"]')?.textContent?.trim()).toBe('Save draft');
    expect(api.patch).not.toHaveBeenCalled();
    api.patch.mockResolvedValueOnce({ ...teamDraft, audience: 'instance' });
    await page.confirmSave();
    expect(api.patch).toHaveBeenCalledWith(
      '/posts/a1',
      expect.objectContaining({ audience: 'instance' })
    );
  });

  it('names immediate network publication, supports cancelling and warns about signed-out readers', async () => {
    const { api } = setup({ settings: { visibility: 'public' } });
    const team = draft({ workspaceId: teamWorkspace.id, audience: 'team' });
    api.get.mockResolvedValueOnce({ post: team });
    const { page, fixture, root } = await editor(api, 'a1');
    page.audience = 'instance';
    await page.save(true);
    fixture.detectChanges();
    const dialog = root.querySelector('[role="alertdialog"]')!;
    expect(dialog.textContent).toContain('people who are signed out');
    expect(dialog.querySelector('[data-testid="confirm"]')?.textContent?.trim()).toBe(
      'Publish publicly'
    );
    dialog.querySelector<HTMLButtonElement>('[autofocus]')!.click();
    expect(page.pendingSave()).toBeNull();
    expect(api.patch).not.toHaveBeenCalled();
    await page.save(true);
    api.patch.mockResolvedValueOnce({ ...team, status: 'published', audience: 'instance' });
    await page.confirmSave();
    expect(api.patch).toHaveBeenCalledWith(
      '/posts/a1',
      expect.objectContaining({ status: 'published', audience: 'instance' })
    );
  });

  it.each([true, false])(
    'warns about the actual release time when widening a team draft (reschedule %s)',
    async (reschedule) => {
      const { api } = setup();
      const current = new Date('2026-12-23T08:00').toISOString();
      const team = draft({ workspaceId: teamWorkspace.id, audience: 'team', publishAt: current });
      api.get.mockResolvedValueOnce({ post: team });
      const { page, fixture, root } = await editor(api, 'a1');
      page.audience = 'instance';
      const when = new Date(reschedule ? '2026-12-24T09:30' : current);
      if (reschedule) await page.schedule(when.toISOString());
      else await page.save(false);
      fixture.detectChanges();
      const dialog = root.querySelector('[role="alertdialog"]')!;
      expect(dialog.textContent).toContain('entire network');
      expect(dialog.textContent).toContain(
        when.toLocaleDateString(undefined, { dateStyle: 'long' })
      );
      const time = when.toLocaleTimeString(undefined, { timeStyle: 'short' });
      expect(dialog.textContent).toContain(time);
      expect(dialog.querySelector('[data-testid="confirm"]')?.textContent?.trim()).toBe(
        reschedule ? 'Schedule for ' + time : 'Save and keep schedule'
      );
      expect(api.patch).not.toHaveBeenCalled();
      api.patch.mockResolvedValueOnce({
        ...team,
        audience: 'instance',
        publishAt: when.toISOString(),
      });
      await page.confirmSave();
      const patch = api.patch.mock.calls[0][1];
      expect(patch).toMatchObject({ status: 'draft', audience: 'instance' });
      expect(patch.publishAt).toBe(reschedule ? when.toISOString() : undefined);
      expect(patch.unschedule).toBeUndefined();
    }
  );

  it('saves an agent’s article without taking it out of the approvals', async () => {
    const { api } = setup();
    const waiting = draft({ status: 'waiting' });
    api.get.mockResolvedValueOnce({ post: waiting });
    const { page, root } = await editor(api, 'a1');
    expect(root.querySelector('.editor-actions button')?.textContent?.trim()).toBe('Save');
    page.body = 'Shorter';
    api.patch.mockResolvedValue({ ...waiting, body: 'Shorter' });
    await page.save(false);
    expect(api.patch.mock.lastCall![1].status).toBeUndefined();
    expect(page.message()).toBe('Saved. It still waits for approval.');
  });

  it('saves the draft with the time it should publish, and shows it', async () => {
    const { api } = setup();
    api.get.mockResolvedValueOnce({ post: draft() });
    const { fixture, page, root } = await editor(api, 'a1');
    const toggle = [...root.querySelectorAll<HTMLButtonElement>('.editor-actions button')].find(
      (button) => button.textContent?.trim() === 'Schedule'
    )!;
    toggle.click();
    fixture.detectChanges();
    await settle();
    const input = root.querySelector<HTMLInputElement>('#publish-at')!;
    expect(input.type).toBe('datetime-local');
    // The first suggestion is tomorrow at 9, local time.
    expect(input.value).toMatch(/T09:00$/);

    const choose = async (time: string) => {
      input.value = time;
      input.dispatchEvent(new Event('input'));
      root.querySelector<HTMLButtonElement>('app-schedule-dialog [type=submit]')!.click();
      await settle();
      fixture.detectChanges();
    };
    await choose('2026-12-01T09:00');
    expect(root.querySelector('app-schedule-dialog [role=alert]')?.textContent).toBe(
      'Choose a time in the future.'
    );
    expect(api.patch).not.toHaveBeenCalled();

    const publishAt = new Date('2026-12-24T09:30').toISOString();
    api.patch.mockResolvedValue(draft({ publishAt }));
    await choose('2026-12-24T09:30');
    expect(api.patch).toHaveBeenCalledWith('/posts/a1', {
      body: 'Saved body',
      title: 'Saved title',
      audience: 'instance',
      status: 'draft',
      expectedUpdatedAt: draft().updatedAt,
      publishAt,
    });
    fixture.detectChanges();
    expect(page.publishAt()).toBe(publishAt);
    expect(root.querySelector('.schedule-banner')?.textContent).toContain(
      'Scheduled to publish Dec 24, 2026'
    );
    expect(root.querySelector('app-schedule-dialog')).toBeNull();
    expect(page.message()).toContain('Saved and scheduled for');
  });

  it('cancels a schedule and shows why an earlier one failed', async () => {
    const { api } = setup();
    api.get.mockResolvedValueOnce({
      post: draft({
        publishAt: '2026-12-24T09:00:00Z',
        scheduleProblem: null,
      }),
    });
    const { fixture, page, root } = await editor(api, 'a1');
    expect(root.querySelector('.schedule-banner')).not.toBeNull();
    api.patch.mockResolvedValue(draft({ publishAt: null }));
    root.querySelector<HTMLButtonElement>('.schedule-banner button')!.click();
    await settle();
    fixture.detectChanges();
    expect(api.patch).toHaveBeenCalledWith('/posts/a1', {
      unschedule: true,
      expectedUpdatedAt: draft().updatedAt,
    });
    expect(root.querySelector('.schedule-banner')).toBeNull();
    expect(page.message()).toBe('Schedule cancelled. The article stays a draft.');

    api.get.mockResolvedValueOnce({
      post: draft({ scheduleProblem: 'It wasn’t published at its scheduled time: no plan.' }),
    });
    await page.load('a1');
    fixture.detectChanges();
    expect(root.textContent).toContain('It wasn’t published at its scheduled time: no plan.');
  });

  it('offers no schedule for a published article', async () => {
    const { api } = setup();
    api.get.mockResolvedValueOnce({ post: testPost('a1') });
    const { root } = await editor(api, 'a1');
    const labels = [...root.querySelectorAll('.editor-actions button')].map((b) =>
      b.textContent?.trim()
    );
    expect(labels).not.toContain('Schedule');
  });

  it('asks before the tab closes with unsaved changes, and keeps a copy', async () => {
    const { api } = setup();
    api.get.mockResolvedValueOnce({ post: draft() });
    const { page } = await editor(api, 'a1');
    const clean = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(clean);
    expect(clean.defaultPrevented).toBe(false);

    page.body = 'Saved body, and more';
    page.changed();
    await vi.advanceTimersByTimeAsync(1000);
    expect(kept()?.value).toMatchObject({ title: 'Saved title', body: 'Saved body, and more' });

    page.body = 'Even more';
    const dirty = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(dirty);
    expect(dirty.defaultPrevented).toBe(true);
    // Kept as the page goes, not after the pause.
    window.dispatchEvent(new Event('pagehide'));
    expect(kept()?.value.body).toBe('Even more');

    // Saving forgets it.
    api.patch.mockResolvedValue(draft({ body: 'Even more' }));
    await page.save(false);
    expect(kept()).toBeNull();
  });

  it('offers a kept copy on reopen: restore or discard', async () => {
    const { api } = setup();
    const copy = { title: 'Saved title', body: 'Unsaved words', audience: 'instance' };
    const drafts = TestBed.inject(DeviceDrafts);
    drafts.write('article.a1', copy);
    api.get.mockResolvedValueOnce({ post: draft() });
    const { fixture, page, root } = await editor(api, 'a1');
    expect(root.querySelector('.recovery-banner')?.textContent).toContain('weren’t saved');
    expect(page.body).toBe('Saved body');
    [...root.querySelectorAll<HTMLButtonElement>('.recovery-banner button')]
      .find((b) => b.textContent?.trim() === 'Restore them')!
      .click();
    fixture.detectChanges();
    expect(page.body).toBe('Unsaved words');
    expect(page.dirty()).toBe(true);
    expect(root.querySelector('.recovery-banner')).toBeNull();

    // Opened again without the changes, and discarded: the copy goes.
    page.body = 'Saved body';
    drafts.write('article.a1', copy);
    api.get.mockResolvedValueOnce({ post: draft() });
    await page.load('a1');
    fixture.detectChanges();
    page.discardRecovery();
    expect(page.recovery()).toBeNull();
    expect(page.body).toBe('Saved body');
    expect(kept()).toBeNull();
  });

  it('drops a copy that matches the saved article', async () => {
    const { api } = setup();
    TestBed.inject(DeviceDrafts).write('article.a1', {
      title: 'Saved title',
      body: 'Saved body',
      audience: 'instance',
    });
    api.get.mockResolvedValueOnce({ post: draft() });
    const { page } = await editor(api, 'a1');
    expect(page.recovery()).toBeNull();
    expect(kept()).toBeNull();
  });

  it('closes the editor and forgets its copy, but no other, when access to the team is lost', async () => {
    const { api } = setup();
    const workspaces = TestBed.inject(WorkspaceService);
    workspaces.select(teamWorkspace.slug);
    const { fixture, page } = await editor(api, null);
    page.body = 'Team only';
    page.changed();
    await vi.advanceTimersByTimeAsync(1000);
    expect(kept('article.new.team')?.value.body).toBe('Team only');
    TestBed.inject(DeviceDrafts).write('article.a1', { title: 'Personal', body: 'Draft' });
    workspaces.setWorkspaces([
      personalWorkspace,
      { ...teamWorkspace, role: 'Viewer', canPublish: false },
    ]);
    fixture.detectChanges();
    expect(page.ready()).toBe(false);
    expect(page.body).toBe('');
    expect(page.error()).toContain('Editing access changed');
    expect(kept('article.new.team')).toBeNull();
    expect(kept()?.value.title).toBe('Personal');
  });

  it('forgets the copy when the person leaves without saving', async () => {
    const { api } = setup();
    api.get.mockResolvedValueOnce({ post: draft() });
    const { fixture, page } = await editor(api, 'a1');
    page.body = 'Changed';
    page.changed();
    await vi.advanceTimersByTimeAsync(1000);
    expect(kept()).not.toBeNull();
    fixture.destroy();
    expect(kept()).toBeNull();
  });

  const picture = (id: string) => ({
    ...{ id, url: `/api/media/${id}/content`, altText: 'A harbour' },
    ...{ width: 800, height: 400, contentType: 'image/jpeg' },
  });

  it('sends the images only when they changed, the cover first', async () => {
    const { api } = setup();
    const media = [picture('m1'), picture('m2')];
    api.get.mockResolvedValueOnce({ post: draft({ media }) });
    const { fixture, page, root } = await editor(api, 'a1');
    const previews = () =>
      [...root.querySelectorAll('.attachment-preview')].map((image) => image.getAttribute('src'));
    expect(previews()).toEqual(['/api/media/m1/content', '/api/media/m2/content']);
    expect(page.dirty()).toBe(false);
    page.body = 'Changed';
    api.patch.mockResolvedValue(draft({ body: 'Changed', media }));
    await page.save(false);
    expect(api.patch.mock.lastCall![1]).not.toHaveProperty('mediaIds');
    fixture.detectChanges();
    root.querySelector<HTMLButtonElement>('[aria-label="Remove image 1"]')!.click();
    fixture.detectChanges();
    expect(page.dirty()).toBe(true);
    // The text is as it was saved, so this browser keeps no copy of it.
    page.changed();
    await vi.advanceTimersByTimeAsync(1000);
    expect(kept()).toBeNull();
    api.patch.mockResolvedValue(draft({ body: 'Changed', media: [media[1]] }));
    await page.save(false);
    expect(api.patch.mock.lastCall![1]).toMatchObject({ mediaIds: ['m2'] });
    expect(page.dirty()).toBe(false);
  });

  it('keeps images that weren’t saved when somebody else changed the article', async () => {
    const { api } = setup();
    api.get.mockResolvedValueOnce({ post: draft({ media: [picture('m1'), picture('m2')] }) });
    const { fixture, page, root } = await editor(api, 'a1');
    root.querySelector<HTMLButtonElement>('[aria-label="Remove image 2"]')!.click();
    api.patch.mockRejectedValueOnce(new HttpErrorResponse({ status: 409 }));
    api.get.mockResolvedValueOnce({
      post: draft({ body: 'Theirs', media: [picture('m1'), picture('m2')] }),
    });
    await page.save(false);
    fixture.detectChanges();
    expect(page.body).toBe('Theirs');
    expect(root.querySelectorAll('.attachment-preview')).toHaveLength(1);
    expect(page.dirty()).toBe(true);
  });
});

describe('the list of articles', () => {
  it('folds one that contains a muted word', async () => {
    const { api } = setup();
    api.get.mockResolvedValue({
      items: [testPost('a1'), testPost('a2', { mutedWords: ['spoilers'] })],
      nextCursor: null,
    });
    const { fixture, root } = render(ArticlesPage);
    await settle();
    fixture.detectChanges();
    expect(root.querySelectorAll('.muted-content[hidden] app-post-card')).toHaveLength(1);
    expect(root.textContent).toContain('“spoilers”');
  });
});
