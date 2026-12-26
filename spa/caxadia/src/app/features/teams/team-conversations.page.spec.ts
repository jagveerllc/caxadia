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
  testSession,
} from '../testing';
import { TeamConversationsPage } from './team-conversations.page';

const inTeam = (id: string, team = teamWorkspace.id): Post =>
  testPost(id, { kind: 'post', title: null, audience: 'team', workspaceId: team });

describe('TeamConversationsPage', () => {
  const api = { get: vi.fn(), post: vi.fn() };
  beforeEach(() => {
    api.get.mockReset().mockResolvedValue({ items: [], nextCursor: null });
    api.post.mockReset();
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
    const fixture = TestBed.createComponent(TeamConversationsPage);
    const show = async () => {
      fixture.detectChanges();
      await settle();
      fixture.detectChanges();
    };
    await show();
    return { fixture, show, root: fixture.nativeElement as HTMLElement };
  }
  const bodies = (root: HTMLElement) =>
    [...root.querySelectorAll('.post-body')].map((body) => body.textContent?.trim());

  it('lists the team’s conversations and starts one under your own name', async () => {
    api.get.mockResolvedValue({ items: [inTeam('p1')], nextCursor: null });
    const { fixture, show, root } = await render();
    expect(api.get).toHaveBeenCalledWith('/feed', {
      feed: 'discover',
      team: teamWorkspace.id,
      replies: 'exclude',
      cursor: undefined,
    });
    expect(bodies(root)).toEqual(['Body p1']);

    api.post.mockResolvedValue(inTeam('p2'));
    const box = root.querySelector<HTMLTextAreaElement>('#post-body')!;
    box.value = 'Hello team';
    box.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    root.querySelector('form')!.dispatchEvent(new Event('submit'));
    await show();
    expect(api.post.mock.calls[0][1]).toMatchObject({
      authorId: personalWorkspace.externalId,
      audience: 'team',
      teamId: teamWorkspace.id,
    });
    expect(bodies(root)).toEqual(['Body p2', 'Body p1']);
  });
});
