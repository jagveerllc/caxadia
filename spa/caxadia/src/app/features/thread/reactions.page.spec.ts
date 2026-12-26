import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap } from '@angular/router';
import { of } from 'rxjs';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import { providePageTesting, settle, testPost, testProfile, testSession } from '@/features/testing';
import { PostCounts } from './post-counts';
import { ReactionsPage, type ReactionList } from './reactions.page';

const bob = testProfile({ id: 'bob', name: 'Bob', bio: 'Reads a lot' });

describe('who reacted to a post', () => {
  const api = { get: vi.fn(), put: vi.fn() };
  const route = {
    paramMap: of(convertToParamMap({ id: 'p1' })),
    snapshot: { data: { list: 'likes' as ReactionList } },
  };
  beforeEach(() => {
    api.get.mockReset();
    TestBed.configureTestingModule({
      providers: [
        ...providePageTesting().providers,
        { provide: Api, useValue: api },
        { provide: Session, useValue: testSession() },
        { provide: ActivatedRoute, useValue: route },
      ],
    });
  });

  async function open(list: ReactionList): Promise<HTMLElement> {
    route.snapshot.data.list = list;
    const fixture = TestBed.createComponent(ReactionsPage);
    await settle();
    fixture.detectChanges();
    return fixture.nativeElement as HTMLElement;
  }

  it('lists the people who liked it, with Follow, and a tab for each list', async () => {
    api.get.mockResolvedValue({ items: [bob], nextCursor: null });
    const root = await open('likes');
    expect(api.get).toHaveBeenCalledWith('/posts/p1/likes', {});
    expect(root.querySelector('h1')?.textContent).toBe('Likes');
    expect(root.querySelector('.profile-row')?.textContent).toContain('Reads a lot');
    expect(root.querySelector('.profile-row-action button')?.textContent).toMatch(/Follow\s+Bob/);
    expect([...root.querySelectorAll('.feed-tabs a')].map((a) => a.getAttribute('href'))).toEqual([
      '/posts/p1/likes',
      '/posts/p1/reposts',
      '/posts/p1/quotes',
    ]);
    expect(root.querySelector('.feed-tabs [aria-current="page"]')?.textContent).toBe('Likes');
  });

  it('shows the posts that quote it', async () => {
    api.get.mockResolvedValue({
      items: [testPost('q1', { kind: 'post', body: 'Well said' })],
      nextCursor: null,
    });
    const root = await open('quotes');
    expect(api.get).toHaveBeenCalledWith('/feed', { quoteOf: 'p1' });
    expect(root.querySelector('app-post-card')?.textContent).toContain('Well said');
  });

  it('lists who is coming to an event on a page of its own', async () => {
    api.get.mockResolvedValue({ items: [bob], nextCursor: null });
    const root = await open('coming');
    expect(api.get).toHaveBeenCalledWith('/posts/p1/coming', {});
    expect(root.querySelector('h1')?.textContent).toBe('Who is coming');
    expect(root.querySelector('.profile-row')?.textContent).toContain('Bob');
    expect(root.querySelector('.feed-tabs')).toBeNull();
  });

  it('says so when there is nobody to show', async () => {
    api.get.mockResolvedValue({ items: [], nextCursor: null });
    expect((await open('reposts')).textContent).toContain('No reposts by anyone you can see.');
  });

  it('leads to each list from the counts under a post, leaving out the empty ones', () => {
    const fixture = TestBed.createComponent(PostCounts);
    fixture.componentRef.setInput(
      'post',
      testPost('p1', { likeCount: 2, repostCount: 0, quoteCount: 1 })
    );
    fixture.detectChanges();
    const links = [...(fixture.nativeElement as HTMLElement).querySelectorAll('a')];
    expect(links.map((a) => [a.textContent, a.getAttribute('href')])).toEqual([
      ['2 likes', '/posts/p1/likes'],
      ['1 quote', '/posts/p1/quotes'],
    ]);
  });
});
