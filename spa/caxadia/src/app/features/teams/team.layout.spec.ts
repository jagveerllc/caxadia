import { Component, inject } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { beforeEach, describe, expect, it } from 'vitest';
import { WorkspaceService } from '@/core/workspaces';
import type { Workspace } from '@/api/types';
import { personalWorkspace, providePageTesting, teamWorkspace } from '../testing';
import { TeamLayout } from './team.layout';

const other: Workspace = {
  ...teamWorkspace,
  id: 'other',
  slug: 'other',
  name: 'Consulting',
  role: 'Viewer',
  canManage: false,
  canPublish: false,
};

/** A page takes its team when it starts, so another team needs a new page. */
@Component({ template: 'Page of {{ team.name }}' })
class Page {
  protected readonly team = inject(WorkspaceService).team()!;
}

describe('TeamLayout', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        ...providePageTesting({
          workspaces: [personalWorkspace, teamWorkspace, other],
          current: teamWorkspace.slug,
        }).providers,
        provideRouter([
          {
            path: 'w/:slug',
            component: TeamLayout,
            children: [
              { path: 'members', component: Page },
              { path: 'members/:agentId', component: Page },
            ],
          },
        ]),
      ],
    });
  });

  const tabs = (root: HTMLElement) =>
    [...root.querySelectorAll('nav a')].map((a) => a.textContent?.trim());

  it('has the sections of the team that the role may see', async () => {
    const harness = await RouterTestingHarness.create('/w/studio/members/bot');
    const root = harness.routeNativeElement!;
    expect(root.querySelector('h1')?.textContent).toBe('Design studio');
    expect(tabs(root)).toEqual([
      'Conversations',
      'People & agents',
      'Approvals',
      'Results',
      'Activity',
    ]);
    expect(root.querySelector('[aria-current="page"]')?.textContent?.trim()).toBe(
      'People & agents'
    );
    expect(root.textContent).toContain('Page of Design studio');

    TestBed.inject(WorkspaceService).select(other.slug);
    harness.detectChanges();
    expect(root.querySelector('h1')?.textContent).toBe('Consulting');
    expect(tabs(root)).toEqual(['Conversations', 'People & agents']);
    expect(root.textContent).toContain('Page of Consulting');
    expect(root.textContent).not.toContain('Page of Design studio');
  });

  it('has no page in a personal workspace', async () => {
    TestBed.inject(WorkspaceService).select(personalWorkspace.slug);
    const harness = await RouterTestingHarness.create('/w/alice/members');
    const root = harness.routeNativeElement!;
    expect(root.textContent).toContain('This is your personal workspace.');
    expect(root.textContent).not.toContain('Page of');
  });
});
