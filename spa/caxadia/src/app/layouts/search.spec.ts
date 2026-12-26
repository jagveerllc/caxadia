import { TestBed } from '@angular/core/testing';
import { firstValueFrom, forkJoin } from 'rxjs';
import { describe, expect, it, vi } from 'vitest';
import type { PaletteGroup } from '@jagveerllc/platform/palette';
import type { Me } from '@/api/types';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import {
  personalWorkspace,
  providePageTesting,
  testPost,
  testProfile,
  testSession,
} from '@/features/testing';
import { Search } from './search';

function setup(me?: Me) {
  const get = vi.fn();
  TestBed.configureTestingModule({
    providers: [
      ...providePageTesting().providers,
      { provide: Api, useValue: { get } },
      { provide: Session, useValue: testSession(me) },
    ],
  });
  return { get, search: TestBed.inject(Search) };
}

const shown = (groups: PaletteGroup[]) =>
  Object.fromEntries(
    groups
      .filter(({ items }) => items.length)
      .map(({ name, items }) => [name, items.map(({ label }) => label)])
  );

describe('what the search box finds', () => {
  it('asks for people, Spaces and posts, and leads to each and to the whole search', async () => {
    const { get, search } = setup();
    const people = ['ada', 'bob', 'cy', 'di', 'ed', 'flo'].map((id) =>
      testProfile({ id, name: null })
    );
    const posts = [
      testPost('a', { title: 'On tides' }),
      testPost('p', { kind: 'post', title: null, body: 'High\n\ntide' }),
      testPost('i', { kind: 'post', title: null, body: '' }),
    ];
    const spaces = [{ id: 's', slug: 'sailing', name: 'Sailing' }];
    const answers: Record<string, unknown[]> = {
      '/profiles': people,
      '/spaces': spaces,
      '/feed': posts,
    };
    get.mockImplementation((path: string) => Promise.resolve({ items: answers[path] }));
    const found = await firstValueFrom(forkJoin(search.find('tide')));
    expect(get.mock.calls).toEqual([
      ['/profiles', { query: 'tide' }],
      ['/spaces', { q: 'tide' }],
      ['/feed', { q: 'tide', limit: 5 }],
    ]);
    const groups = search.groups('tide', found);
    expect(shown(groups)).toEqual({
      'People, teams and agents': ['@ada', '@bob', '@cy', '@di', '@ed'],
      Spaces: ['Sailing'],
      Posts: ['On tides', 'High tide', 'A picture'],
      Search: ['All posts and people for “tide”'],
    });
    expect(groups.flatMap(({ items }) => items).map(({ link }) => link)).toEqual([
      ...['ada', 'bob', 'cy', 'di', 'ed'].map((handle) => ['/u', handle]),
      ['/s', 'sailing'],
      ['/articles', 'a'],
      ['/posts', 'p'],
      ['/posts', 'i'],
      '/explore',
    ]);
  });

  it('offers what someone can write, unless they are suspended', () => {
    expect(shown(setup().search.groups('', null))['Write']).toEqual([
      'Write a post',
      'Write an article',
    ]);
    TestBed.resetTestingModule();
    const { search } = setup({
      profile: testProfile({ suspended: true }),
      workspaces: [personalWorkspace],
      followingCount: 0,
    });
    expect(shown(search.groups('', null))['Write']).toBeUndefined();
    expect(shown(search.groups('teams', null))['More pages']).toEqual(['Teams & agents']);
  });
});
