import { Component, Type, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, ParamMap, Router, convertToParamMap } from '@angular/router';
import { BehaviorSubject } from 'rxjs';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { Announcer } from '@jagveerllc/platform/ui';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import {
  personalWorkspace,
  providePageTesting,
  settle,
  teamWorkspace,
  testPost,
  testProfile,
  testSession,
  refusal,
} from '@/features/testing';
import type { Me, MutedWord, Post } from '@/api/types';
import { MutedWordsPanel } from '@/features/settings/muted-words-panel';
import { MutedPost, mutedList } from './muted-post';
import { MutedWordsService } from './muted-words.service';
import { TagPage } from './tag.page';
import { TrendingTags } from './trending-tags';

const word = (value: string, id = value): MutedWord => ({
  id,
  value,
  createdAt: '2026-12-10T08:00:00Z',
  expiresAt: null,
});

@Component({
  selector: 'app-muted-host',
  imports: [MutedPost],
  template: `<app-muted-post [post]="post()"><p class="inner">The post itself</p></app-muted-post>`,
})
class MutedHost {
  readonly post = signal<Post>(testPost('p1'));
}

describe('discovery', () => {
  let api: Record<'get' | 'post' | 'delete', ReturnType<typeof vi.fn>>;
  let me: ReturnType<typeof signal<Me | null>>;
  let params: BehaviorSubject<ParamMap>;
  let announced: string[];

  beforeEach(() => {
    api = {
      get: vi.fn().mockResolvedValue({ items: [], nextCursor: null }),
      post: vi.fn(),
      delete: vi.fn().mockResolvedValue(undefined),
    };
    me = signal<Me | null>({
      profile: testProfile(),
      workspaces: [personalWorkspace, teamWorkspace],
      followingCount: 1,
    });
    params = new BehaviorSubject(convertToParamMap({ tag: 'rust' }));
    announced = [];
    TestBed.configureTestingModule({
      providers: [
        ...providePageTesting().providers,
        { provide: Api, useValue: api },
        { provide: Session, useValue: testSession(me) },
        { provide: ActivatedRoute, useValue: { paramMap: params } },
      ],
    });
    vi.spyOn(TestBed.inject(Announcer), 'announce').mockImplementation((text) => {
      announced.push(text);
    });
  });

  async function render<T>(component: Type<T>) {
    const fixture = TestBed.createComponent(component);
    fixture.detectChanges();
    await settle();
    fixture.detectChanges();
    return { fixture, root: fixture.nativeElement as HTMLElement };
  }

  describe('a folded post', () => {
    it('names what was muted, and opens on request with focus on the post', async () => {
      expect(mutedList(['spoilers'])).toBe('“spoilers”');
      expect(mutedList(['#rust', 'new phone'])).toBe('#rust and “new phone”');
      expect(mutedList(['a', 'b', '#c'])).toBe('“a”, “b” and #c');

      const { fixture, root } = await render(MutedHost);
      const content = () => root.querySelector<HTMLElement>('.muted-content')!;
      // Nothing muted: the post shows as it is.
      expect(root.querySelector('.muted-post')).toBeNull();
      expect(content().hidden).toBe(false);

      fixture.componentInstance.post.set(
        testPost('p2', {
          mutedWords: ['spoilers', '#rust'],
          author: testProfile({ name: 'Bob' }),
        })
      );
      fixture.detectChanges();
      expect(root.querySelector('.muted-post p')?.textContent?.trim()).toBe(
        'This post by Bob contains “spoilers” and #rust, which you muted.'
      );
      expect(content().hidden).toBe(true);

      root.querySelector<HTMLButtonElement>('.muted-post button')!.click();
      fixture.detectChanges();
      await settle();
      expect(root.querySelector('.muted-post')).toBeNull();
      expect(content().hidden).toBe(false);
      expect(document.activeElement).toBe(content());
    });

    it('folds what a moderator gets past a block, and says why it is there', async () => {
      const { fixture, root } = await render(MutedHost);
      const author = testProfile({ name: 'Bob', blocked: true });
      const notice = () => root.querySelector('.muted-post p')?.textContent?.trim();
      fixture.componentInstance.post.set(testPost('p2', { author, audience: 'team' }));
      fixture.detectChanges();
      expect(notice()).toBe(
        'There is a block between you and Bob. You can see this post because you look after this team.'
      );
      const space = { id: 's1', slug: 'garden', name: 'Garden', joined: true };
      fixture.componentInstance.post.set(testPost('p3', { author, space }));
      fixture.detectChanges();
      expect(notice()).toContain('because you look after this Space.');
    });
  });

  describe('trending tags', () => {
    it('lists the tags with their counts, linked to their pages', async () => {
      api.get.mockResolvedValueOnce({
        items: [
          { tag: 'rust', authors: 3, posts: 5 },
          { tag: 'café', authors: 2, posts: 1 },
        ],
      });
      const { root } = await render(TrendingTags);
      expect(api.get).toHaveBeenCalledWith('/tags/trending');
      const items = [...root.querySelectorAll('.card-list li')];
      expect(items.map((li) => li.textContent?.replace(/\s+/g, ' ').trim())).toEqual([
        '#rust, 5 posts by 3 authors',
        '#café, 1 post by 2 authors',
      ]);
      expect(items[1].querySelector('a')?.getAttribute('href')).toBe('/tags/caf%C3%A9');
    });

    it('says when nothing is trending', async () => {
      api.get.mockResolvedValueOnce({ items: [] });
      const { root } = await render(TrendingTags);
      expect(root.querySelector('.card-list')).toBeNull();
      expect(root.textContent).toContain('Nothing is trending yet.');
    });
  });

  describe('a tag page', () => {
    it('lists the posts with the tag and pages through them', async () => {
      api.get.mockImplementation((path: string, query?: Record<string, unknown>) =>
        Promise.resolve(
          path === '/me/muted-words'
            ? { items: [] }
            : query?.['cursor']
              ? { items: [testPost('b')], nextCursor: null }
              : { items: [testPost('a')], nextCursor: 'c1' }
        )
      );
      const { fixture, root } = await render(TagPage);
      expect(root.querySelector('h1')?.textContent?.trim()).toBe('#rust');
      expect(api.get).toHaveBeenCalledWith('/feed', {
        feed: 'discover',
        tag: 'rust',
        cursor: undefined,
      });
      await fixture.componentInstance.list.more();
      fixture.detectChanges();
      expect(fixture.componentInstance.items().map((p) => p.id)).toEqual(['a', 'b']);
      expect(root.querySelector('.feed-end')?.textContent).toContain('every post with #rust');
    });

    it('moves to the normalized address, and says when the address is not a tag', async () => {
      const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
      params.next(convertToParamMap({ tag: 'Café' }));
      const { fixture, root } = await render(TagPage);
      expect(navigate).toHaveBeenCalledWith(['/tags', 'café'], { replaceUrl: true });
      expect(root.querySelector('h1')?.textContent?.trim()).toBe('#café');

      params.next(convertToParamMap({ tag: '123' }));
      fixture.detectChanges();
      expect(root.querySelector('h1')?.textContent?.trim()).toBe('Not a tag');
      expect(root.querySelector('.empty-state h2')?.textContent).toContain('isn’t a tag');
      expect(api.get).not.toHaveBeenCalledWith('/feed', expect.anything());
    });

    it('mutes and unmutes its tag for a signed-in reader, then reloads the posts', async () => {
      api.get.mockImplementation((path: string) =>
        Promise.resolve(
          path === '/me/muted-words' ? { items: [] } : { items: [], nextCursor: null }
        )
      );
      api.post.mockResolvedValue(word('#rust', 'm1'));
      const { fixture, root } = await render(TagPage);
      const button = () => root.querySelector<HTMLButtonElement>('.page-heading button')!;
      const label = () => button().textContent?.replace(/\s+/g, ' ').trim();
      expect(label()).toBe('Mute #rust');

      button().click();
      await settle();
      fixture.detectChanges();
      expect(api.post).toHaveBeenCalledWith('/me/muted-words', { value: '#rust', expiresAt: null });
      expect(label()).toBe('Unmute #rust');
      expect(root.querySelector('p.banner')?.textContent).toContain('You muted #rust');
      expect(announced).toContain('Muted #rust. Its posts are folded in your feeds.');
      expect(api.get.mock.calls.filter(([path]) => path === '/feed')).toHaveLength(2);

      button().click();
      await settle();
      fixture.detectChanges();
      expect(api.delete).toHaveBeenCalledWith('/me/muted-words/m1');
      expect(label()).toBe('Mute #rust');
      expect(announced).toContain('Unmuted #rust.');
    });

    it('has no mute button for an anonymous reader', async () => {
      me.set(null);
      const { root } = await render(TagPage);
      expect(root.querySelector('.page-heading button')).toBeNull();
      expect(api.get).not.toHaveBeenCalledWith('/me/muted-words');
    });
  });

  describe('the settings panel', () => {
    it('mutes a word for a while, lists it and unmutes it', async () => {
      vi.useFakeTimers({ toFake: ['Date'] });
      vi.setSystemTime(new Date('2026-12-10T08:00:00Z'));
      try {
        api.get.mockResolvedValueOnce({ items: [word('#rust', 'm1')] });
        const { fixture, root } = await render(MutedWordsPanel);
        const values = () =>
          [...root.querySelectorAll('[data-testid="muted-words"] .value')].map(
            (v) => v.textContent
          );
        expect(values()).toEqual(['#rust']);

        api.post.mockResolvedValueOnce({
          ...word('new phone', 'm2'),
          expiresAt: '2026-12-17T08:00:00Z',
        });
        const panel = fixture.componentInstance;
        panel.value = '  New Phone ';
        panel.duration = 'week';
        await panel.add();
        fixture.detectChanges();
        expect(api.post).toHaveBeenCalledWith('/me/muted-words', {
          value: 'New Phone',
          expiresAt: '2026-12-17T08:00:00.000Z',
        });
        expect(values()).toEqual(['#rust', 'new phone']);
        expect(panel.value).toBe('');
        expect(announced).toContain('Muted new phone.');

        const unmute = root.querySelector<HTMLButtonElement>('[data-testid="muted-words"] button')!;
        expect(unmute.textContent?.replace(/\s+/g, ' ').trim()).toBe('Unmute #rust');
        unmute.click();
        await settle();
        fixture.detectChanges();
        expect(api.delete).toHaveBeenCalledWith('/me/muted-words/m1');
        expect(values()).toEqual(['new phone']);
        expect(TestBed.inject(MutedWordsService).tags().size).toBe(0);
      } finally {
        vi.useRealTimers();
      }
    });

    it('shows a refusal where it happened', async () => {
      api.get.mockResolvedValueOnce({ items: [] });
      api.post.mockRejectedValueOnce(refusal('You can mute at most 100 words and tags.'));
      const { fixture, root } = await render(MutedWordsPanel);
      fixture.componentInstance.value = 'one more';
      await fixture.componentInstance.add();
      fixture.detectChanges();
      expect(root.querySelector('[role="alert"]')?.textContent).toContain('at most 100');
      expect(root.textContent).toContain("You haven't muted any words or tags.");
    });
  });
});
