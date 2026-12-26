import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import { providePageTesting, testPost, testSession } from '@/features/testing';
import type { Post } from '@/api/types';
import { CountRead } from './count-read';

@Component({
  imports: [CountRead],
  template: `@for (post of posts(); track $index) {
    <article [appCountRead]="post"></article>
  }`,
})
class Page {
  readonly posts = signal<(Post | null)[]>([]);
}

describe('counting reads', () => {
  const post = vi.fn();
  let screens: ((shown: boolean) => void)[];

  beforeEach(() => {
    vi.useFakeTimers();
    post.mockReset().mockResolvedValue(undefined);
    screens = [];
    vi.stubGlobal(
      'IntersectionObserver',
      class {
        constructor(changed: (entries: { isIntersecting: boolean }[]) => void) {
          screens.push((isIntersecting) => changed([{ isIntersecting }]));
        }
        observe() {}
        disconnect() {}
      }
    );
  });
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.useRealTimers();
  });

  function open(posts: (Post | null)[], signedIn = true) {
    TestBed.configureTestingModule({
      providers: [
        ...providePageTesting({ signedIn }).providers,
        { provide: Api, useValue: { post } },
        { provide: Session, useValue: testSession(signedIn ? undefined : null) },
      ],
    });
    const fixture = TestBed.createComponent(Page);
    fixture.componentInstance.posts.set(posts);
    fixture.detectChanges();
    return fixture;
  }

  it('sends what was on the screen for two seconds, together and once', () => {
    open([testPost('a'), testPost('b'), testPost('c'), testPost('a')]);
    screens.forEach((show) => show(true));
    vi.advanceTimersByTime(1_000);
    screens[2]!(false);
    vi.advanceTimersByTime(1_000);
    expect(post).not.toHaveBeenCalled();
    vi.advanceTimersByTime(10_000);
    expect(post.mock.calls).toEqual([['/posts/reads', { ids: ['a', 'b'] }]]);

    screens[0]!(false);
    screens[0]!(true);
    screens[2]!(true);
    vi.advanceTimersByTime(12_000);
    expect(post.mock.calls.slice(1)).toEqual([['/posts/reads', { ids: ['c'] }]]);
  });

  it('sends no more at once than the server takes', () => {
    open(Array.from({ length: 230 }, (_, i) => testPost(`p${i}`)));
    screens.forEach((show) => show(true));
    vi.advanceTimersByTime(12_000);
    expect(post.mock.calls.map(([, { ids }]) => ids.length)).toEqual([100, 100, 30]);
    expect(new Set(post.mock.calls.flatMap(([, { ids }]) => ids)).size).toBe(230);
  });

  it('sends the rest when the page is left', () => {
    open([testPost('a')]);
    screens[0]!(true);
    vi.advanceTimersByTime(2_000);
    const hidden = vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('hidden');
    document.dispatchEvent(new Event('visibilitychange'));
    expect(post).toHaveBeenCalledOnce();
    hidden.mockRestore();
  });

  it('leaves out your own posts, what isn’t published, and one that is gone from the page', () => {
    const fixture = open([
      testPost('mine', { readCount: 0 }),
      testPost('draft', { status: 'draft' }),
      null,
      testPost('gone'),
    ]);
    screens.forEach((show) => show(true));
    fixture.componentInstance.posts.update((posts) => posts.slice(0, 3));
    fixture.detectChanges();
    vi.advanceTimersByTime(20_000);
    expect(post).not.toHaveBeenCalled();
  });

  it('counts nobody who isn’t signed in', () => {
    open([testPost('a')], false);
    screens[0]!(true);
    vi.advanceTimersByTime(20_000);
    expect(post).not.toHaveBeenCalled();
  });
});
