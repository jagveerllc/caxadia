import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Data, ParamMap, Router } from '@angular/router';
import { Subject } from 'rxjs';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { ConfirmService, UnsavedChanges } from '@jagveerllc/platform/ui';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import { WorkspaceService } from '@/core/workspaces';
import {
  deferred,
  personalWorkspace as personal,
  providePageTesting,
  settle,
  teamWorkspace as team,
  testPost,
  testProfile,
  testSession,
  refusal,
} from '@/features/testing';
import type { Feed, Me, Post } from '@/api/types';
import { ArticleEditorPage } from './articles/articles.page';
import { FeedPage } from './feed/feed.page';
import { ThreadPage } from './thread/thread.page';

const alice = testProfile();
const post = testPost;

describe('page navigation and request state', () => {
  let api: {
    get: ReturnType<typeof vi.fn>;
    post: ReturnType<typeof vi.fn>;
    patch: ReturnType<typeof vi.fn>;
    put: ReturnType<typeof vi.fn>;
    delete: ReturnType<typeof vi.fn>;
  };
  let route: {
    paramMap: Subject<ParamMap>;
    queryParamMap: Subject<ParamMap>;
    data: Subject<Data>;
    snapshot: object;
  };
  let workspaces: WorkspaceService;
  let router: Router;
  beforeEach(() => {
    api = {
      get: vi.fn().mockResolvedValue({ items: [], nextCursor: null }),
      post: vi.fn().mockResolvedValue(undefined),
      patch: vi.fn(),
      put: vi.fn().mockResolvedValue(undefined),
      delete: vi.fn().mockResolvedValue(undefined),
    };
    route = {
      paramMap: new Subject(),
      queryParamMap: new Subject(),
      data: new Subject(),
      snapshot: {},
    };
    const me = signal<Me | null>({
      profile: alice,
      workspaces: [personal, team],
      followingCount: 1,
    });
    TestBed.configureTestingModule({
      providers: [
        ...providePageTesting().providers,
        { provide: Api, useValue: api },
        { provide: ActivatedRoute, useValue: route },
        { provide: Session, useValue: testSession(me) },
      ],
    });
    workspaces = TestBed.inject(WorkspaceService);
    router = TestBed.inject(Router);
    vi.spyOn(router, 'navigate').mockResolvedValue(true);
  });

  it('renders Home without redundant Following/Discover tabs', () => {
    const fixture = TestBed.createComponent(FeedPage);
    fixture.componentInstance.loading.set(false);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('h1')?.textContent).toBe('Home');
    expect(page.querySelector('.feed-tabs')).toBeNull();
    // Only the switch between people's and agents' posts.
    expect(page.querySelector('.authors-filter')?.textContent).toMatch(
      /Everyone\s+People\s+Agents/
    );
    expect(page.querySelector('a[href="/explore"]')).not.toBeNull();
  });

  it('keeps an unbookmarked post on the Bookmarks page until it loads again, to undo a slip', () => {
    const page = TestBed.runInInjectionContext(() => new FeedPage());
    page.mode.set('bookmarks');
    page.items.set([post('saved', { bookmarked: true }), post('other', { bookmarked: true })]);
    page.update('saved', post('saved', { bookmarked: false }));
    expect(page.items().map((item) => item.bookmarked)).toEqual([false, true]);
    page.update('saved', null);
    expect(page.items().map((item) => item.id)).toEqual(['other']);
  });

  it('keeps the current article and its author when an older load finishes late', async () => {
    const old = deferred<{ post: Post }>();
    api.get.mockImplementation((path: string) =>
      path === '/posts/old' ? old.promise : Promise.resolve({ post: post('new') })
    );
    const page = TestBed.runInInjectionContext(() => new ArticleEditorPage());
    const openingOld = page.load('old');
    await settle();
    await page.load('new');
    old.resolve({
      post: post('old', { workspaceId: team.id, author: { ...alice, id: team.externalId } }),
    });
    await openingOld;
    expect(page.id()).toBe('new');
    expect(page.title).toBe('Title new');
    expect(page.workspace()?.id).toBe(personal.id);
    expect(workspaces.current()?.id).toBe(personal.id);
  });

  it('clears previous article content after a failed load and when starting a new article', async () => {
    const page = TestBed.runInInjectionContext(() => new ArticleEditorPage());
    api.get
      .mockResolvedValueOnce({ post: post('first') })
      .mockRejectedValueOnce(new Error('Not found'));
    await page.load('first');
    await page.load('missing');
    expect(page.title).toBe('');
    expect(page.body).toBe('');
    expect(page.ready()).toBe(false);
    expect(page.canSave()).toBe(false);
    await page.load(null);
    expect(page.error()).toBe('');
    expect(page.id()).toBeNull();
    expect(page.published()).toBe(false);
    expect(page.ready()).toBe(true);
  });

  it('disables editor fields while saving and ignores save completion after navigation', async () => {
    const pending = deferred<Post>();
    api.post.mockReturnValue(pending.promise);
    const fixture = TestBed.createComponent(ArticleEditorPage);
    const page = fixture.componentInstance;
    await page.load(null);
    page.title = 'New article';
    page.body = 'Text being saved';
    const saving = page.save(true);
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector<HTMLInputElement>('#article-title')?.disabled).toBe(true);
    expect(element.querySelector<HTMLTextAreaElement>('#article-body')?.disabled).toBe(true);
    expect(element.querySelector<HTMLSelectElement>('#article-audience')?.disabled).toBe(true);
    await page.load(null);
    pending.resolve(post('saved'));
    await saving;
    expect(router.navigate).not.toHaveBeenCalled();
    expect(page.id()).toBeNull();
    expect(page.body).toBe('');
  });

  it('ignores an old reaction response and replies belonging to another thread', async () => {
    const old = deferred<{ post: Post }>();
    api.get.mockImplementation((path: string) =>
      path === '/posts/old' ? old.promise : Promise.resolve({ post: post('new'), replies: [] })
    );
    const page = TestBed.runInInjectionContext(() => new ThreadPage());
    page.post.set(post('old'));
    page.reportOpen.set(true);
    const liking = page.toggle('like');
    await settle();
    await page.load('new');
    old.resolve({ post: post('old', { liked: true }) });
    await liking;
    page.addReply(post('late-reply', { replyToId: 'old' }));
    expect(page.post()?.id).toBe('new');
    expect(page.replies()).toEqual([]);
    // The report dialog (and the text typed into it) closes with the old thread.
    expect(page.reportOpen()).toBe(false);
  });

  it('counts a reply once and decreases the thread count when it is removed', () => {
    const page = TestBed.runInInjectionContext(() => new ThreadPage());
    page.post.set(post('thread'));
    const reply = post('reply', { replyToId: 'thread', kind: 'post' });
    page.addReply(reply);
    page.addReply(reply);
    expect(page.post()?.replyCount).toBe(1);
    page.updateReply(reply.id, null);
    page.updateReply(reply.id, null);
    expect(page.post()?.replyCount).toBe(0);
    expect(page.replies()).toEqual([]);
  });
});

describe('article editor: unsaved changes', () => {
  let api: { get: ReturnType<typeof vi.fn>; post: ReturnType<typeof vi.fn> };
  beforeEach(() => {
    api = { get: vi.fn(), post: vi.fn() };
    TestBed.configureTestingModule({
      providers: [
        ...providePageTesting().providers,
        { provide: Api, useValue: api },
        {
          provide: ActivatedRoute,
          useValue: { paramMap: new Subject<ParamMap>(), snapshot: {} },
        },
        {
          provide: Session,
          useValue: testSession({
            profile: alice,
            workspaces: [personal, team],
            followingCount: 1,
          }),
        },
      ],
    });
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  });

  it('leaves at once without changes, and asks before discarding changes', async () => {
    const unsaved = TestBed.inject(UnsavedChanges);
    const ask = vi.spyOn(TestBed.inject(ConfirmService), 'ask').mockResolvedValue(false);
    const page = TestBed.createComponent(ArticleEditorPage).componentInstance;
    await page.load(null);
    expect(await unsaved.confirmLeave()).toBe(true);
    expect(ask).not.toHaveBeenCalled();

    page.title = 'A draft';
    expect(await unsaved.confirmLeave()).toBe(false);
    expect(ask.mock.calls[0][0].message).toContain('changes you haven’t saved');
  });

  it('lets the editor go to the published article without asking', async () => {
    api.post.mockResolvedValue(post('saved'));
    const page = TestBed.createComponent(ArticleEditorPage).componentInstance;
    await page.load(null);
    page.title = 'New article';
    page.body = 'Text';
    await page.save(true);
    expect(TestBed.inject(Router).navigate).toHaveBeenCalledWith(['/articles', 'saved']);
    expect(TestBed.inject(UnsavedChanges).any()).toBe(false);
  });

  it('publishes a new article as the current workspace, and an edited one as its own', async () => {
    const workspaces = TestBed.inject(WorkspaceService);
    workspaces.select(team.slug);
    api.post.mockResolvedValue(post('saved'));
    const page = TestBed.createComponent(ArticleEditorPage).componentInstance;
    await page.load(null);
    page.title = 'Team article';
    page.body = 'Text';
    await page.save(false);
    expect(api.post.mock.calls[0][1]).toMatchObject({ authorId: team.externalId, kind: 'article' });

    api.get.mockResolvedValue({ post: post('personal-article') });
    await page.load('personal-article');
    expect(page.workspace()?.id).toBe(personal.id);
    expect(workspaces.current()?.id).toBe(personal.id);
  });
});
