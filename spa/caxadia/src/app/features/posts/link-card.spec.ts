import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { Api } from '@/core/api';
import type { PageLink } from '@/api/types';
import { LinkCard } from './link-card';

const reading: PageLink = {
  url: 'https://harbour.example/seals',
  title: null,
  description: '',
  site: '',
  image: null,
};
const card: PageLink = {
  ...reading,
  title: '<b>Seals</b> & tides',
  description: 'What they do.',
  site: 'harbour.example',
};

describe('LinkCard', () => {
  const get = vi.fn();
  const ready = vi.fn();
  beforeEach(() => {
    vi.useFakeTimers();
    get.mockReset();
    ready.mockReset();
    TestBed.configureTestingModule({ providers: [{ provide: Api, useValue: { get } }] });
  });
  afterEach(() => vi.useRealTimers());

  function render(link: PageLink) {
    const fixture = TestBed.createComponent(LinkCard);
    fixture.componentRef.setInput('link', link);
    fixture.componentRef.setInput('postId', 'p1');
    fixture.componentInstance.ready.subscribe(ready);
    fixture.detectChanges();
    return { fixture, root: fixture.nativeElement as HTMLElement };
  }

  it('shows the page in its own words, as text, below its host', () => {
    const { root } = render(card);
    const link = root.querySelector('a')!;
    expect([...link.querySelectorAll('.link-words > *')].map((part) => part.textContent)).toEqual([
      'harbour.example',
      '<b>Seals</b> & tides',
      'What they do.',
    ]);
    expect(link.getAttribute('href')).toBe(card.url);
    expect(link.rel).toBe('noopener noreferrer nofollow ugc');
    expect(root.querySelector('b, img')).toBeNull();
    vi.advanceTimersByTime(60_000);
    expect(get).not.toHaveBeenCalled();
  });

  it('shows nothing while the server reads the page, and looks again until it has', async () => {
    get
      .mockRejectedValueOnce(new Error('offline'))
      .mockResolvedValueOnce({ post: { link: reading } });
    get.mockResolvedValueOnce({ post: { link: card } });
    const { root } = render(reading);
    expect(root.querySelector('a')).toBeNull();
    await vi.advanceTimersByTimeAsync(10_000);
    expect(get).toHaveBeenCalledTimes(2);
    expect(ready).not.toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(60_000);
    expect(get).toHaveBeenCalledTimes(3);
    expect(ready).toHaveBeenCalledExactlyOnceWith(card);
  });

  it('stops looking when the page has no card, or the post is gone from the screen', async () => {
    get.mockResolvedValue({ post: { link: null } });
    render(reading);
    await vi.advanceTimersByTimeAsync(60_000);
    expect(get).toHaveBeenCalledOnce();
    render(reading).fixture.destroy();
    await vi.advanceTimersByTimeAsync(60_000);
    expect(get).toHaveBeenCalledOnce();
  });
});
