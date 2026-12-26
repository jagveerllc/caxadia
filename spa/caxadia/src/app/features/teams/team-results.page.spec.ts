import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { Api } from '@/core/api';
import {
  providePageTesting,
  refusal,
  settle,
  teamWorkspace,
  testPost,
  testProfile,
} from '@/features/testing';
import type { TeamResults, Workspace } from '@/api/types';
import { TeamResultsPage } from './team-results.page';

const bot = testProfile({ id: 'bot', kind: 'agent', handle: 'bot', name: 'Research bot' });
const results: TeamResults = {
  totals: { posts: 2, reads: 1240, likes: 1, reposts: 0, replies: 3, quotes: 0 },
  items: [
    testPost('p1', {
      kind: 'post',
      title: null,
      body: `${'word '.repeat(40)}`,
      author: bot,
      publishedAt: '2026-12-10T08:00:00Z',
      readCount: 1,
      replyCount: 3,
    }),
    testPost('a1', { title: 'What we found', readCount: 1239, likeCount: 1 }),
  ],
  nextCursor: null,
};

describe('TeamResultsPage', () => {
  const get = vi.fn();
  const text = (element: Element | null | undefined) =>
    element?.textContent?.replace(/\s+/g, ' ').trim();

  beforeEach(() => get.mockReset().mockResolvedValue(results));

  async function open(url: string, team: Workspace = teamWorkspace) {
    TestBed.configureTestingModule({
      providers: [
        ...providePageTesting({ workspaces: [team] }).providers,
        provideRouter([{ path: 'results', component: TeamResultsPage }]),
        { provide: Api, useValue: { get } },
      ],
    });
    const harness = await RouterTestingHarness.create(url);
    await settle();
    harness.detectChanges();
    return harness.routeNativeElement!;
  }

  it('shows all of it together and then each post', async () => {
    const root = await open('/results');
    expect(get).toHaveBeenCalledWith('/workspaces/studio/results', {
      days: '30',
      cursor: undefined,
    });
    expect(text(root.querySelector('.result-totals'))).toBe(
      '2 posts1,240 reads1 like0 reposts3 replies0 quotes'
    );
    const [post, article] = root.querySelectorAll('li');
    expect(post!.querySelector('a')?.getAttribute('href')).toBe('/posts/p1');
    expect(text(post!.querySelector('a'))).toHaveLength(140);
    expect(text(post)).toContain('Research bot');
    expect(text(post!.querySelector('app-post-counts'))).toBe('1 read3 replies');
    expect(article!.querySelector('a')?.getAttribute('href')).toBe('/articles/a1');
    expect(text(article!.querySelector('app-post-counts'))).toBe('1,239 reads1 like');
  });

  it('keeps the period in the address, and knows only its own', async () => {
    const root = await open('/results?days=7');
    expect(get).toHaveBeenLastCalledWith('/workspaces/studio/results', {
      days: '7',
      cursor: undefined,
    });
    const select = root.querySelector('select')!;
    select.value = '90';
    select.dispatchEvent(new Event('change'));
    await vi.waitFor(() =>
      expect(get).toHaveBeenLastCalledWith('/workspaces/studio/results', {
        days: '90',
        cursor: undefined,
      })
    );
    TestBed.resetTestingModule();
    await open('/results?days=1000');
    expect(get).toHaveBeenLastCalledWith('/workspaces/studio/results', {
      days: '30',
      cursor: undefined,
    });
  });

  it('says when there is nothing, when it failed, and who may see it', async () => {
    get.mockResolvedValueOnce({
      totals: { ...results.totals!, posts: 0 },
      items: [],
      nextCursor: null,
    });
    expect(text(await open('/results'))).toContain('Nothing was published in the last 30 days');
    TestBed.resetTestingModule();
    get.mockRejectedValueOnce(refusal('Try later.', 503));
    expect(text((await open('/results')).querySelector('[role=alert]'))).toContain('Try later.');
    TestBed.resetTestingModule();
    get.mockClear();
    const viewer = { ...teamWorkspace, role: 'Viewer' as const, canPublish: false };
    expect(text(await open('/results', viewer))).toContain(
      'Only those who can publish as the team'
    );
    expect(get).not.toHaveBeenCalled();
  });
});
