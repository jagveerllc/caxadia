import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import type { Post } from '@/api/types';
import {
  personalWorkspace,
  providePageTesting,
  settle,
  teamWorkspace,
  testPost,
  testProfile,
  testSession,
} from '../testing';
import { TeamApprovalsPage } from './team-approvals.page';

const bot = testProfile({ id: 'bot', kind: 'agent', handle: 'bot', name: 'Bot' });
const waiting = (id: string): Post =>
  testPost(id, { kind: 'post', title: null, status: 'waiting', author: bot });

describe('TeamApprovalsPage', () => {
  const api = { get: vi.fn(), post: vi.fn(), patch: vi.fn() };
  beforeEach(() => {
    for (const call of Object.values(api)) call.mockReset().mockResolvedValue(undefined);
    api.get.mockResolvedValue({ items: [waiting('p1'), waiting('p2')] });
    TestBed.configureTestingModule({
      providers: [
        ...providePageTesting({
          workspaces: [personalWorkspace, teamWorkspace],
          current: teamWorkspace.slug,
        }).providers,
        { provide: Api, useValue: api },
        { provide: Session, useValue: testSession() },
      ],
    });
  });

  async function render() {
    const fixture = TestBed.createComponent(TeamApprovalsPage);
    const show = async () => {
      fixture.detectChanges();
      await settle();
      fixture.detectChanges();
    };
    await show();
    const root = fixture.nativeElement as HTMLElement;
    const button = (text: string) =>
      [...root.querySelectorAll('button')].find((b) => b.textContent?.trim() === text)!;
    const bodies = () =>
      [...root.querySelectorAll('.post-body')].map((body) => body.textContent?.trim());
    return { root, button, bodies, show };
  }

  it('publishes the version that is shown', async () => {
    const { root, button, bodies, show } = await render();
    expect(api.get).toHaveBeenCalledWith('/workspaces/studio/waiting', { cursor: undefined });
    expect(bodies()).toEqual(['Body p1', 'Body p2']);
    expect(root.querySelector('.post-actions')).toBeNull();
    button('Publish').click();
    await show();
    expect(api.patch).toHaveBeenCalledWith('/posts/p1', {
      status: 'published',
      expectedUpdatedAt: waiting('p1').updatedAt,
    });
    expect(bodies()).toEqual(['Body p2']);
  });

  it('declines with a reason for the agent', async () => {
    const { root, button, bodies, show } = await render();
    button('Decline…').click();
    await show();
    root.querySelector('textarea')!.value = 'Too long';
    button('Decline').click();
    await show();
    expect(api.post).toHaveBeenCalledWith('/posts/p1/decline', {
      reason: 'Too long',
      expectedUpdatedAt: waiting('p1').updatedAt,
    });
    expect(bodies()).toEqual(['Body p2']);
  });

  it('asks for a new decision when a submission changes before decline', async () => {
    const { root, button, bodies, show } = await render();
    button('Decline…').click();
    await show();
    api.post.mockRejectedValue(new HttpErrorResponse({ status: 409 }));
    api.get.mockResolvedValue({ items: [{ ...waiting('p1'), body: 'Revised' }] });
    button('Decline').click();
    await show();
    expect(bodies()).toEqual(['Revised']);
    expect(root.querySelector('textarea')).toBeNull();
    expect(button('Decline…')).toBeDefined();
  });

  it('shows what the agent changed in the meantime, and why nothing was published', async () => {
    const { root, button, bodies, show } = await render();
    api.patch.mockRejectedValue(
      new HttpErrorResponse({ status: 409, error: { detail: 'It changed in the meantime.' } })
    );
    api.get.mockResolvedValue({ items: [{ ...waiting('p1'), body: 'Shorter' }] });
    button('Publish').click();
    await show();
    expect(bodies()).toEqual(['Shorter']);
    expect(root.querySelector('[role="alert"]')?.textContent).toContain('It changed');
  });

  it('says when nothing waits', async () => {
    api.get.mockResolvedValue({ items: [] });
    const { root } = await render();
    expect(root.textContent).toContain('Nothing waits for you');
  });
});
