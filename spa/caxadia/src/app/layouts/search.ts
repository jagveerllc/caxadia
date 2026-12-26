import { Injectable, inject } from '@angular/core';
import {
  type PaletteGroup,
  type PaletteItem,
  type PaletteSource,
  rankBy,
} from '@jagveerllc/platform/palette';
import { profileName } from '@jagveerllc/platform/profiles';
import type { Feed, Post, Profile, Space } from '@/api/types';
import { Api } from '@/core/api';
import { PageFields } from '@/core/page-fields';
import { profileLink } from '@/core/profiles';
import { iconPath } from '@/shared/components/icon';

interface Found {
  people: Profile[];
  spaces: Space[];
  posts: Post[];
}

const SHOWN = 5;

/** What the search box finds besides the menu's pages: people, Spaces, posts, and what someone can write. */
@Injectable({ providedIn: 'root' })
export class Search implements PaletteSource<Found> {
  private readonly api = inject(Api);
  private readonly fields = inject(PageFields);

  find(query: string) {
    return {
      people: this.api
        .get<{ items: Profile[] }>('/profiles', { query })
        .then(({ items }) => items.slice(0, SHOWN)),
      spaces: this.api
        .get<{ items: Space[] }>('/spaces', { q: query })
        .then(({ items }) => items.slice(0, SHOWN)),
      posts: this.api.get<Feed>('/feed', { q: query, limit: SHOWN }).then(({ items }) => items),
    };
  }

  groups(query: string, found: Partial<Found> | null): PaletteGroup[] {
    const byName = (items: PaletteItem[]) => rankBy(items, (item) => item.label, query);
    return [
      {
        name: 'People, teams and agents',
        items: (found?.people ?? []).map((person) => ({
          key: person.id,
          label: profileName(person),
          detail: person.handle ? `@${person.handle}` : null,
          icon: iconPath(person.kind === 'agent' ? 'agent' : 'person'),
          link: profileLink(person) ?? '/people',
        })),
      },
      {
        name: 'Spaces',
        items: (found?.spaces ?? []).map((space) => ({
          key: space.id,
          label: space.name,
          icon: iconPath('group'),
          link: ['/s', space.slug],
        })),
      },
      {
        name: 'Posts',
        items: (found?.posts ?? []).map((post) => ({
          key: post.id,
          label: post.title || post.body.replace(/\s+/g, ' ').slice(0, 120) || 'A picture',
          detail: profileName(post.author),
          icon: iconPath(post.kind === 'article' ? 'article' : 'reply'),
          link: [post.kind === 'article' ? '/articles' : '/posts', post.id],
        })),
      },
      { name: 'Write', items: byName(this.writing()) },
      {
        name: 'More pages',
        last: true,
        items: byName([
          { key: 'people', label: 'Find people', link: '/people' },
          { key: 'bookmarks', label: 'Bookmarks', link: '/bookmarks' },
          { key: 'drafts', label: 'Drafts', link: '/drafts' },
          { key: 'teams', label: 'Teams & agents', link: '/teams' },
        ]),
      },
      {
        name: 'Search',
        last: true,
        items: query
          ? [
              {
                key: 'search',
                label: `All posts and people for “${query}”`,
                icon: iconPath('search'),
                link: '/explore',
                queryParams: { q: query },
              },
            ]
          : [],
      },
    ];
  }

  private writing(): PaletteItem[] {
    if (!this.fields.canWrite()) return [];
    return [
      {
        key: 'post',
        label: 'Write a post',
        icon: iconPath('edit'),
        run: () => void this.fields.write(),
      },
      {
        key: 'article',
        label: 'Write an article',
        icon: iconPath('article'),
        link: '/articles/new',
      },
    ];
  }
}
