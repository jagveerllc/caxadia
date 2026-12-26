import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import { providePageTesting, settle, testPost, testProfile, testSession } from '@/features/testing';
import type { DraftComment } from '@/api/types';
import { DraftComments, PostCard } from './index';

const comment = (id: string, changes: Partial<DraftComment> = {}): DraftComment => ({
  id,
  author: testProfile({ id: 'bob', handle: 'bob', name: 'Bob' }),
  body: `Comment ${id}`,
  createdAt: new Date().toISOString(),
  canDelete: false,
  ...changes,
});

describe('comments on a team’s draft', () => {
  const api = { get: vi.fn(), post: vi.fn(), delete: vi.fn() };
  beforeEach(() => {
    for (const call of Object.values(api)) call.mockReset();
    api.get.mockResolvedValue({ items: [comment('c1')], nextCursor: null });
    TestBed.configureTestingModule({
      providers: [
        ...providePageTesting({}).providers,
        { provide: Api, useValue: api },
        { provide: Session, useValue: testSession() },
      ],
    });
  });

  async function open() {
    const fixture = TestBed.createComponent(DraftComments);
    fixture.componentRef.setInput('postId', 'd1');
    const update = async () => {
      fixture.detectChanges();
      await settle();
      fixture.detectChanges();
    };
    await update();
    const root = fixture.nativeElement as HTMLElement;
    return {
      root,
      update,
      shown: () => [...root.querySelectorAll('li .post-body')].map((p) => p.textContent.trim()),
      write: async (text: string) => {
        const box = root.querySelector('textarea')!;
        box.value = text;
        box.dispatchEvent(new Event('input'));
        fixture.detectChanges();
        root.querySelector<HTMLButtonElement>('[type=submit]')!.click();
        await update();
      },
    };
  }

  it('shows what was said, adds to it and lets a person delete their own', async () => {
    const page = await open();
    expect(api.get).toHaveBeenCalledWith('/posts/d1/comments', { cursor: undefined });
    expect(page.shown()).toEqual(['Comment c1']);
    expect(page.root.querySelector('li button')).toBeNull();
    expect(page.root.querySelector<HTMLButtonElement>('[type=submit]')!.disabled).toBe(true);

    api.post.mockResolvedValue(comment('c2', { canDelete: true }));
    await page.write('  Looks good ');
    expect(api.post).toHaveBeenCalledExactlyOnceWith('/posts/d1/comments', { body: 'Looks good' });
    expect(page.shown()).toEqual(['Comment c1', 'Comment c2']);
    expect(page.root.querySelector('textarea')!.value).toBe('');

    api.delete.mockResolvedValue(undefined);
    page.root.querySelector<HTMLButtonElement>('li button')!.click();
    await page.update();
    expect(api.delete).toHaveBeenCalledExactlyOnceWith('/posts/d1/comments/c2');
    expect(page.shown()).toEqual(['Comment c1']);
  });

  it('keeps what was written when it could not be sent', async () => {
    const page = await open();
    api.post.mockRejectedValue(
      new HttpErrorResponse({ status: 409, error: { detail: 'This is published.' } })
    );
    await page.write('Too late');
    expect(page.root.querySelector('.form-error')?.textContent).toContain('This is published.');
    expect(page.root.querySelector('textarea')!.value).toBe('Too late');
  });

  it('leads from a draft in a list to its comments, and from nothing else', () => {
    const link = (post: Parameters<typeof testPost>[1], own = false) => {
      const fixture = TestBed.createComponent(PostCard);
      fixture.componentRef.setInput('post', testPost('d1', { kind: 'post', ...post }));
      fixture.componentRef.setInput('showThread', !own);
      fixture.detectChanges();
      return (fixture.nativeElement as HTMLElement).querySelector('.show-thread');
    };
    const draft = { status: 'draft', commentCount: 2 } as const;
    expect(link(draft)?.textContent).toBe('2 comments');
    expect(link(draft)?.getAttribute('href')).toBe('/posts/d1');
    expect(link({ ...draft, commentCount: 0 })?.textContent).toBe('Comment');
    expect(link({ ...draft, kind: 'article' })?.getAttribute('href')).toBe('/articles/d1');
    expect(link(draft, true)).toBeNull();
    expect(link({ status: 'draft' })).toBeNull();
  });
});
