import { Type, computed, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { HttpTestingController } from '@angular/common/http/testing';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { Preferences } from '@jagveerllc/platform/preferences';
import { DESCRIBE_IMAGES } from '@/core/preferences';
import { Session } from '@/core/session';
import {
  deferred,
  personalWorkspace,
  providePageTesting,
  settle,
  teamWorkspace,
  testProfile,
  refusal,
} from '@/features/testing';
import type { DataExport, Me, Workspace } from '@/api/types';
import { ChannelPage } from './channel.page';
import { ConversationSettingsPage } from './conversations.page';
import { EXPORT_POLL_MS, ExportsPanel } from './exports-panel';
import { FeedSettingsPage } from './feed.page';
import { LifecycleService } from './lifecycle.service';

function exportOf(overrides: Partial<DataExport> = {}): DataExport {
  return {
    id: 'e1',
    kind: 'account',
    workspaceId: null,
    workspaceSlug: null,
    state: 'ready',
    createdAt: '2026-11-18T10:00:00Z',
    readyAt: '2026-11-18T10:01:00Z',
    expiresAt: '2026-11-25T10:01:00Z',
    byteLength: 2048,
    downloadUrl: '/api/me/exports/e1/download',
    ...overrides,
  };
}

describe('settings', () => {
  let lifecycle: Record<keyof LifecycleService, ReturnType<typeof vi.fn>>;
  let me: ReturnType<typeof signal<Me | null>>;
  let session: {
    me: typeof me;
    profile: unknown;
    init: ReturnType<typeof vi.fn>;
    refresh: ReturnType<typeof vi.fn>;
  };

  function setup(options: { workspaces?: Workspace[]; current?: string } = {}) {
    lifecycle = {
      exports: vi.fn().mockResolvedValue([]),
      exportAccount: vi.fn(),
      exportTeam: vi.fn(),
      download: vi.fn().mockResolvedValue(undefined),
    };
    me = signal<Me | null>({
      profile: testProfile(),
      workspaces: [personalWorkspace, teamWorkspace],
      followingCount: 1,
    });
    session = {
      me,
      profile: computed(() => me()?.profile ?? null),
      init: vi.fn().mockResolvedValue(undefined),
      refresh: vi.fn().mockResolvedValue(undefined),
    };
    TestBed.configureTestingModule({
      providers: [
        ...providePageTesting({
          workspaces: options.workspaces,
          current: options.current,
          config: {
            account: {
              account: 'https://account.example.org/me',
              manageWorkspace: 'https://account.example.org/manage',
            },
          },
        }).providers,
        { provide: LifecycleService, useValue: lifecycle },
        { provide: Session, useValue: session },
      ],
    });
  }

  async function render<T>(component: Type<T>, inputs: Record<string, unknown> = {}) {
    const fixture = TestBed.createComponent(component);
    for (const [name, value] of Object.entries(inputs)) fixture.componentRef.setInput(name, value);
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    await settle();
    return { fixture, root: fixture.nativeElement as HTMLElement };
  }

  const button = (root: HTMLElement, id: string) =>
    root.querySelector<HTMLButtonElement>(`[data-testid="${id}"]`)!;

  afterEach(() => {
    vi.useRealTimers();
    localStorage.clear();
  });

  it('says where blocks are, which count in every app', async () => {
    setup();
    const { root } = await render(FeedSettingsPage);
    const link = root.querySelector('[aria-labelledby="mute-title"] p a');
    expect(link?.textContent).toBe('your profile in your account');
    expect(link?.getAttribute('href')).toMatch(/^https:\/\/account\.example\.org\/me/);
  });

  it('keeps what the feeds show and how somebody posts for their account', async () => {
    setup();
    const { root } = await render(FeedSettingsPage);
    const http = TestBed.inject(HttpTestingController);
    const authors = root.querySelector<HTMLSelectElement>('[data-testid="setting-feed.authors"]')!;
    expect(authors.labels?.[0].textContent).toBe('Posts by');
    authors.value = '1';
    authors.dispatchEvent(new Event('change'));
    await settle();
    expect(http.expectOne('/api/settings/feed.authors').request.body).toEqual({ value: 'humans' });
    root.querySelector<HTMLInputElement>('[data-testid="setting-images.describe"]')!.click();
    await settle();
    expect(TestBed.inject(Preferences).value(DESCRIBE_IMAGES)()).toBe(true);
  });

  describe('exports', () => {
    const second = { ...teamWorkspace, id: 'second', slug: 'other' };

    it('keeps busy and failed requests with their team, even when they finish late', async () => {
      setup();
      const first = deferred<DataExport>();
      const next = deferred<DataExport>();
      lifecycle['exportTeam'].mockReturnValueOnce(first.promise).mockReturnValueOnce(next.promise);
      const { fixture, root } = await render(ExportsPanel, { team: teamWorkspace });
      const request = button(root, 'request-export');
      request.click();
      fixture.detectChanges();
      expect(request.disabled).toBe(true);
      fixture.componentRef.setInput('team', second);
      fixture.detectChanges();
      await settle();
      fixture.detectChanges();
      expect(request.disabled).toBe(false);
      request.click();
      first.reject(refusal('First export failed'));
      await settle();
      fixture.detectChanges();
      expect(request.disabled).toBe(true);
      expect(root.querySelector('[role="alert"]')).toBeNull();
      next.reject(refusal('Other export failed'));
      await settle();
      fixture.detectChanges();
      expect(root.textContent).toContain('Other export failed');
      expect(request.disabled).toBe(false);
    });

    it('applies a pending export account-wide without listing it for another team', async () => {
      setup();
      const first = deferred<DataExport>();
      const stale = deferred<DataExport[]>();
      lifecycle['exportTeam'].mockReturnValueOnce(first.promise);
      lifecycle['exports'].mockResolvedValueOnce([]).mockReturnValueOnce(stale.promise);
      const { fixture, root } = await render(ExportsPanel, { team: teamWorkspace });
      const request = button(root, 'request-export');
      request.click();
      fixture.componentRef.setInput('team', second);
      fixture.detectChanges();
      first.resolve(exportOf({ kind: 'team', workspaceId: teamWorkspace.id, state: 'pending' }));
      await settle();
      stale.resolve([]);
      await settle();
      fixture.detectChanges();
      expect(request.disabled).toBe(true);
      expect(request.textContent).toContain('Preparing');
      expect(root.querySelector('li')).toBeNull();
    });

    it('waits for a slow poll before checking again', async () => {
      vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] });
      setup();
      const poll = deferred<DataExport[]>();
      lifecycle['exports']
        .mockResolvedValueOnce([exportOf({ state: 'pending', downloadUrl: null })])
        .mockReturnValueOnce(poll.promise);
      const { fixture, root } = await render(ExportsPanel);
      vi.advanceTimersByTime(EXPORT_POLL_MS * 2);
      expect(lifecycle['exports']).toHaveBeenCalledTimes(2);
      poll.resolve([exportOf()]);
      await settle();
      fixture.detectChanges();
      expect(button(root, 'request-export').disabled).toBe(false);
      expect(root.textContent).toContain('Ready, 2 KB');
    });

    it('ignores a late list failure or download error from the previous team', async () => {
      setup();
      const list = deferred<DataExport[]>();
      const download = deferred<void>();
      lifecycle['exports']
        .mockResolvedValueOnce([exportOf({ kind: 'team', workspaceId: teamWorkspace.id })])
        .mockReturnValueOnce(list.promise);
      lifecycle['download'].mockReturnValueOnce(download.promise);
      const { fixture, root } = await render(ExportsPanel, { team: teamWorkspace });
      root.querySelector<HTMLButtonElement>('li button')!.click();
      void fixture.componentInstance.load();
      fixture.componentRef.setInput('team', second);
      fixture.detectChanges();
      list.reject(refusal('List failed'));
      download.reject(refusal('Download failed'));
      await settle();
      fixture.detectChanges();
      expect(root.querySelector('[role="alert"]')).toBeNull();
      expect(lifecycle['exports']).toHaveBeenCalledTimes(3);
    });

    it('lists the account exports, downloads a ready one and waits while one is pending', async () => {
      setup();
      const team = exportOf({
        id: 'e2',
        kind: 'team',
        workspaceId: teamWorkspace.id,
        workspaceSlug: 'studio',
      });
      lifecycle['exports'].mockResolvedValue([exportOf(), team]);
      const { fixture, root } = await render(ExportsPanel);
      expect(root.querySelectorAll('li').length).toBe(1);
      expect(root.textContent).toContain('Ready, 2 KB');
      root.querySelector<HTMLButtonElement>('li button')!.click();
      await settle();
      expect(lifecycle['download']).toHaveBeenCalledWith(exportOf());

      lifecycle['exportAccount'].mockResolvedValue(
        exportOf({ id: 'e3', state: 'pending', downloadUrl: null })
      );
      button(root, 'request-export').click();
      await settle();
      fixture.detectChanges();
      expect(lifecycle['exportAccount']).toHaveBeenCalled();
      expect(button(root, 'request-export').disabled).toBe(true);
      expect(button(root, 'request-export').textContent).toContain('Preparing');
    });

    it("a team's panel shows that team's exports and asks for one of the team", async () => {
      setup();
      lifecycle['exports'].mockResolvedValue([
        exportOf(),
        exportOf({ id: 'e2', kind: 'team', workspaceId: teamWorkspace.id }),
      ]);
      lifecycle['exportTeam'].mockResolvedValue(
        exportOf({ id: 'e3', kind: 'team', workspaceId: teamWorkspace.id, state: 'pending' })
      );
      const { root } = await render(ExportsPanel, { team: teamWorkspace });
      expect(root.textContent).toContain('A ZIP of the team');
      expect(root.querySelectorAll('li').length).toBe(1);
      button(root, 'request-export').click();
      await settle();
      expect(lifecycle['exportTeam']).toHaveBeenCalledWith('studio');
    });
  });

  describe('who writes in a team’s conversations', () => {
    it('lets a manager open replies to Viewers, and shows what is stored when saving fails', async () => {
      setup({ current: 'studio' });
      const { root, fixture } = await render(ConversationSettingsPage);
      const http = TestBed.inject(HttpTestingController);
      const box = root.querySelector<HTMLInputElement>('input[type="checkbox"]')!;
      expect(box.labels?.[0].textContent?.trim()).toBe('Viewers can reply');
      expect(box.checked).toBe(false);
      box.click();
      const saved = http.expectOne({ method: 'PATCH', url: '/api/workspaces/studio' });
      expect(saved.request.body).toEqual({ viewersCanReply: true });
      saved.flush({ ...teamWorkspace, viewersCanReply: true });
      await settle();
      fixture.detectChanges();
      expect(fixture.componentInstance.workspaces.current()?.viewersCanReply).toBe(true);
      expect(box.checked).toBe(true);

      box.click();
      http
        .expectOne({ method: 'PATCH', url: '/api/workspaces/studio' })
        .flush({ detail: 'Not now.' }, { status: 503, statusText: 'Unavailable' });
      await settle();
      fixture.detectChanges();
      expect(box.checked).toBe(true);
      expect(root.querySelector('[role="alert"]')?.textContent).toContain('Not now.');
    });
  });

  it('connects a team to a channel, and leaves out its own conversations until somebody asks for them', async () => {
    setup({ current: 'studio' });
    const { root, fixture } = await render(ChannelPage);
    TestBed.inject(HttpTestingController)
      .expectOne('/api/workspaces/studio/channel')
      .flush(null, { status: 204, statusText: 'No Content' });
    fixture.detectChanges();
    const events = root.querySelectorAll<HTMLInputElement>('[data-testid^="channel-event-"]');
    expect([...events].map((e) => [e.dataset['testid'], e.checked])).toEqual([
      ['channel-event-post.mention', true],
      ['channel-event-post.reply', true],
      ['channel-event-post.waiting', true],
      ['channel-event-conversation.started', false],
    ]);
  });

  describe('the service', () => {
    it('downloads a ready export as a file with the name the server gives', async () => {
      TestBed.configureTestingModule({ providers: [...providePageTesting().providers] });
      const service = TestBed.inject(LifecycleService);
      const http = TestBed.inject(HttpTestingController);
      vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:export');
      const saved = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockReturnValue();
      const done = service.download(exportOf());
      const request = http.expectOne('/api/me/exports/e1/download');
      expect(request.request.responseType).toBe('blob');
      request.flush(new Blob(['zip']), {
        headers: {
          'Content-Disposition': 'attachment; filename="caxadia-account-alice-20261118.zip"',
        },
      });
      await done;
      expect(saved.mock.contexts[0]).toMatchObject({
        href: 'blob:export',
        download: 'caxadia-account-alice-20261118.zip',
      });
      saved.mockRestore();
      http.verify();
    });
  });
});
