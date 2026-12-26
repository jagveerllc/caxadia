import { TestBed } from '@angular/core/testing';
import { HttpTestingController } from '@angular/common/http/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { WorkspaceService } from '@/core/workspaces';
import { personalWorkspace, providePageTesting, teamWorkspace } from '@/features/testing';
import { TeamsPage } from './teams.page';

describe('TeamsPage (the teams overview)', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [TeamsPage],
      providers: [...providePageTesting().providers],
    });
  });
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  function render() {
    const fixture = TestBed.createComponent(TeamsPage);
    fixture.detectChanges();
    return { fixture, page: fixture.nativeElement as HTMLElement };
  }

  it('lists only teams, each opening its conversations', () => {
    const { page } = render();
    const rows = Array.from(page.querySelectorAll<HTMLAnchorElement>('a.team-row'));
    expect(rows.map((row) => row.getAttribute('href'))).toEqual(['/w/studio/conversations']);
    expect(rows[0].textContent).toContain('Design studio');
    expect(rows[0].textContent).toContain('@studio');
  });

  it('offers retry instead of the empty state on a failed load', async () => {
    const service = TestBed.inject(WorkspaceService);
    service.clear();
    const { page, fixture } = render();
    const http = TestBed.inject(HttpTestingController);
    http.expectOne('/api/workspaces').flush({}, { status: 403, statusText: 'Refused' });
    await vi.waitFor(() => expect(service.status()).toBe('error'));
    fixture.detectChanges();
    expect(page.querySelector('.empty-state')).toBeNull();
    page.querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
    http.expectOne('/api/workspaces').flush([personalWorkspace, teamWorkspace]);
    await vi.waitFor(() => expect(service.status()).toBe('ready'));
    fixture.detectChanges();
    expect(page.querySelector('a.team-row')).not.toBeNull();
  });

  it('invites a person without teams to create one', () => {
    TestBed.inject(WorkspaceService).setWorkspaces([personalWorkspace]);
    const { page } = render();
    expect(page.textContent).toContain('You haven’t joined a team yet');
    expect(page.querySelector('a.team-row')).toBeNull();
  });

  it('sends team creation to the account center', () => {
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      imports: [TeamsPage],
      providers: [
        ...providePageTesting({
          config: { account: { createTeam: 'https://account.example.org/teams/new' } },
          workspaces: [personalWorkspace, teamWorkspace],
        }).providers,
      ],
    });
    const { page, fixture } = render();
    expect(
      page.querySelector<HTMLAnchorElement>('a[href^="https://account.example.org/teams/new"]')
    ).not.toBeNull();
    TestBed.inject(WorkspaceService).setWorkspaces([personalWorkspace]);
    fixture.detectChanges();
    expect(
      page.querySelector('.empty-state a[href^="https://account.example.org/teams/new"]')
    ).not.toBeNull();
  });
});
