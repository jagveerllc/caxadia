import { TestBed } from '@angular/core/testing';
import { HttpTestingController } from '@angular/common/http/testing';
import { describe, expect, it } from 'vitest';
import type { Workspace } from '@/api/types';
import { personalWorkspace, providePageTesting, settle, teamWorkspace } from '../testing';
import { CaxadiaApiKeysPage } from './api-keys.page';

async function permissions(workspace: Workspace) {
  TestBed.configureTestingModule({
    providers: providePageTesting({ workspaces: [workspace], current: workspace.slug }).providers,
  });
  const fixture = TestBed.createComponent(CaxadiaApiKeysPage);
  fixture.detectChanges();
  TestBed.inject(HttpTestingController)
    .expectOne(`/api/workspaces/${workspace.slug}/api-keys`)
    .flush({ items: [] });
  await settle();
  fixture.detectChanges();
  const root = fixture.nativeElement as HTMLElement;
  root.querySelector<HTMLButtonElement>('[data-testid="new-api-key"]')!.click();
  fixture.detectChanges();
  // The first is always on, and shown as such.
  return ['post', 'drafts', 'article'].filter(
    (id) =>
      !root.querySelector<HTMLInputElement>(`[data-testid="api-key-permission-${id}"]`)!.disabled
  );
}

describe('the API keys page', () => {
  const withFeatures = (workspace: Workspace, features: string[], canPublish = true) => ({
    ...workspace,
    canPublish,
    entitlements: { ...workspace.entitlements, features },
  });

  it.each([
    ['a person', personalWorkspace, ['post', 'drafts']],
    ['a person who can write articles', withFeatures(personalWorkspace, ['long_form']), 'all'],
    ['a team without publishing', withFeatures(teamWorkspace, ['long_form']), []],
    ['a team', withFeatures(teamWorkspace, ['long_form', 'team_publishing']), 'all'],
    [
      'a Viewer of a team',
      withFeatures(teamWorkspace, ['long_form', 'team_publishing'], false),
      [],
    ],
  ])('offers what the server lets a key of %s do', async (_, workspace, expected) => {
    expect(await permissions(workspace)).toEqual(
      expected === 'all' ? ['post', 'drafts', 'article'] : expected
    );
  });
});
