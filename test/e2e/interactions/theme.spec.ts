// The pages people use in both themes and on a narrow screen, against made-up data: axe fails a page on any serious or critical
// finding, colour contrast first of all. specs/a11y.spec.ts covers every page with real content.
import AxeBuilder from '@axe-core/playwright';
import { expect, test } from '@playwright/test';
import { image, post, profile, serve, summary } from './fixtures.ts';

const agent = summary('release-notes', 'Release notes', 'agent');
const bob = { ...summary('bob', 'Bob'), bio: 'Rivers and trains.' };
const studio = { ...summary('studio', 'Design Studio', 'team'), bio: 'We draw things.' };
/** What Accounts adds on their own page, and what this app does. */
const page = (person: object, details: object = {}) => ({
  shared: {
    ...{ links: ['https://harbour.example/bob'], team: null, followers: 3, following: 1 },
    ...{ youFollow: true, hidden: false, editUrl: null, ...person },
  },
  details: { profile: { ...person, following: true }, pinnedPost: null, agents: [], team: null, ...details },
});
const bobs = page(bob, { profile: { ...bob, following: true, followsYou: true } });
const link = {
  url: 'https://harbour.example/seals',
  title: 'Seals and tides',
  description: 'What the harbour’s seals do when the tide is high.',
  site: 'harbour.example',
  image,
};
const posts = [
  { ...post, body: 'Fog over the estuary #morning, @bob', likedByMe: true, bookmarked: true, repostedByMe: true },
  { ...post, id: 'reply', author: bob, media: [], replyToId: 'story', body: 'It lifted in four minutes.' },
  { ...post, id: 'team', author: agent, media: [], audience: 'team', body: 'Three changes to review.', link },
];
const space = {
  ...{ id: 'space', slug: 'garden', name: 'Balcony gardeners', description: 'Vegetables on balconies.' },
  ...{ rules: 'Be kind.', access: 'request', allowAgents: true, memberCount: 12, createdAt: post.createdAt },
  ...{ role: 'moderator', canModerate: true, canManage: true, askedCount: 1, hidden: false },
  inviteUrl: 'https://harbour.example/s/garden#invite=aa11bb22cc33dd44ee55ff66',
};
const feed = { items: posts, nextCursor: 'older' };
const notification = (id: string, text: string, readAt: string | null) => ({
  id,
  text,
  createdAt: '2026-12-09T12:00:00Z',
  readAt,
  by: 'Bob',
  quote: 'It lifted in four minutes.',
  place: 'Studio',
  url: '/posts/story',
});

const agentSettings = { approval: 'outside', dailyPosts: 20, pausedAt: post.createdAt, responsibleId: 'ws_bob' };
const studioWorkspace = {
  ...{ id: 'studio', externalId: 'ws_studio', slug: 'studio', name: 'Design Studio', kind: 'Team', role: 'Owner' },
  ...{ canPublish: true, canManage: true, entitlements: { included: true, features: [], limits: {} } },
};
const key = {
  ...{ id: 'key', name: 'Laptop', prefix: 'caxk_Ab3dE6', scopes: ['read', 'post'], createdAt: post.createdAt },
  ...{ expiresAt: '2030-01-01T09:00:00Z', lastUsedAt: null, owner: null, mine: true },
};
const acted = (id: string, action: string, actor: object, target: object, credential: object | null = null) => ({
  ...{ id, action, actor, credential, createdAt: post.createdAt },
  target: {
    kind: 'profile',
    id: null,
    profile: null,
    post: null,
    credential: null,
    role: null,
    revision: null,
    ...target,
  },
});

const chat = { id: 'chat', title: 'What did I miss?', updatedAt: post.createdAt };
const proposal = {
  id: 'proposal',
  token: 'token',
  name: 'create_post',
  summary: 'Publish as Alice.',
  arguments: { body: 'Fog again tomorrow, so bring a lamp.', audience: 'instance', replyToId: 'story' },
  state: 'pending',
};
const answers = {
  '/api/chat/config': { enabled: true, unavailableReason: null },
  '/api/chat/conversations': { items: [chat], nextCursor: null },
  '/api/chat/conversations/chat': {
    ...chat,
    messages: [
      { id: 'q', role: 'user', content: 'What did I miss?', tools: [], actions: [] },
      {
        id: 'a',
        role: 'assistant',
        content: '**Fog over the estuary.** Bob says it lifted in four minutes. I prepared an answer:',
        tools: [
          { name: 'read_feed', summary: 'Read your feed.', failed: false },
          { name: 'read_post', summary: 'Read a post and its replies.', failed: true },
        ],
        actions: [proposal, { ...proposal, id: 'done', state: 'done' }],
      },
    ],
  },
  '/api/feed': feed,
  '/api/drafts': {
    items: [
      {
        ...posts[2],
        ...{ id: 'later', status: 'draft', canEdit: true, canDelete: true },
        ...{ publishAt: '2030-01-01T09:00:00Z', thread: [{ ...posts[1], status: 'draft' }] },
      },
      { ...post, id: 'draft', kind: 'article', status: 'draft', title: 'Rivers', media: [] },
    ],
  },
  '/api/posts/story': {
    post: { ...posts[0], threadCount: 1, thread: [posts[2]] },
    ancestors: [],
    replies: [posts[1]],
    nextCursor: null,
  },
  '/api/posts/story/likes': { items: [bob, agent], nextCursor: 'older' },
  '/api/profiles': { items: [bob, agent], nextCursor: null },
  '/api/profiles/bob': bobs.shared,
  '/api/profiles/bob/details': { ...bobs.details, pinnedPost: posts[1] },
  '/api/profiles/studio': page(studio).shared,
  '/api/profiles/studio/details': page(studio, { agents: [agent] }).details,
  '/api/profiles/release-notes': page({ ...agent, team: summary('studio', 'Design Studio', 'team') }).shared,
  '/api/profiles/release-notes/details': page(agent, { team: studio, responsible: profile }).details,
  '/api/workspaces/studio': {
    workspace: studioWorkspace,
    members: [
      { profile, role: 'Owner' },
      { profile: bob, role: 'Member' },
      { profile: agent, role: 'Member', agent: agentSettings },
    ],
  },
  '/api/workspaces/studio/agents/ws_release-notes/credentials': { items: [key] },
  '/api/workspaces/studio/agents/ws_release-notes/feed': {
    ...{ url: 'https://harbour.example/feed', title: 'Harbour news', audience: 'team', checkedAt: post.createdAt },
    ...{ postedAt: null, error: 'harbour.example answered 500.' },
  },
  '/api/workspaces/studio/waiting': {
    items: [{ ...post, id: 'waits', author: agent, status: 'waiting', media: [], canEdit: true }],
    nextCursor: null,
  },
  '/api/workspaces/studio/results': {
    totals: { posts: 3, reads: 120, likes: 8, reposts: 2, replies: 5, quotes: 1 },
    items: [{ ...posts[2], readCount: 40 }],
    nextCursor: null,
  },
  '/api/workspaces/studio/activity': {
    items: [
      acted('made', 'key.create', bob, { kind: 'credential', profile: bob, credential: { ...key, kind: 'member' } }),
      acted('paused', 'agent.pause', profile, { profile: agent }),
      acted('edited', 'post.edit', agent, { kind: 'post' }, { id: 'key', kind: 'agent', name: 'Publisher' }),
    ],
    nextCursor: 'older',
  },
  '/api/workspaces/studio/channel': null,
  '/api/workspaces/studio/agents/ws_release-notes/channel': null,
  '/api/workspaces/studio/files/usage': {
    storedBytes: 157_286_400,
    downloadedBytes: 2_147_483_648,
    downloadsResetAt: '2027-01-01T00:00:00Z',
  },
  '/api/workspaces/alice/files/usage': {
    storedBytes: 1_048_576,
    downloadedBytes: 0,
    downloadsResetAt: '2027-01-01T00:00:00Z',
  },
  '/api/spaces': { items: [{ ...space, role: null }], nextCursor: 'older' },
  '/api/me/spaces': { items: [space, { ...space, id: 'attic', slug: 'attic', deletedAt: post.createdAt }] },
  '/api/spaces/garden': space,
  '/api/spaces/garden/members': { items: [bob, agent], nextCursor: null },
  '/api/spaces/attic': { ...space, slug: 'attic', deletedAt: post.createdAt },
  '/api/tags/trending': { items: [{ tag: 'morning', authors: 3, posts: 4 }] },
  '/api/notifications': {
    items: [
      notification('n1', 'Bob replied to your post.', null),
      notification('n2', 'Bob quoted your post.', '2026-12-10T12:00:00Z'),
    ],
    nextCursor: null,
  },
  '/api/notifications/count': { count: 2 },
  '/api/notifications/choices': {
    items: [
      {
        id: 'like',
        label: 'Likes',
        value: 'everyone',
        options: [
          { id: 'everyone', label: 'From everyone' },
          { id: 'off', label: 'Off' },
        ],
      },
    ],
  },
  '/api/me/muted-words': { items: [{ id: 'm', value: 'spoilers', createdAt: post.createdAt, expiresAt: null }] },
  '/api/me/exports': { items: [] },
  '/api/me/muted': { items: [bob], nextCursor: null },
  '/api/me/subscriptions': { items: [agent], nextCursor: null },
  '/api/workspaces/studio/api-keys': { items: [key, { ...key, id: 'theirs', owner: 'Bob', mine: false }] },
};
const pages = [
  '/',
  '/explore',
  '/explore?q=fog&since=week',
  '/people',
  '/w/studio',
  '/w/studio/conversations',
  '/posts/story',
  '/posts/story/likes',
  '/u/bob',
  '/u/studio',
  '/u/release-notes',
  '/articles',
  '/articles/new',
  '/drafts',
  '/notifications',
  '/w/alice/chat',
  '/w/alice/chat?c=chat',
]
  .concat([
    '/spaces',
    '/spaces/new',
    '/s/garden',
    '/s/garden/about',
    '/s/garden/members',
    '/s/garden/settings',
    '/s/attic',
  ])
  .concat([
    '/w/studio/members',
    '/w/studio/members/ws_release-notes',
    '/w/studio/members/ws_release-notes/keys',
    '/w/studio/approvals',
    '/w/studio/results',
    '/w/studio/activity',
    '/w/studio/settings',
    '/w/studio/settings/conversations',
    '/w/studio/settings/channel',
    '/w/studio/settings/files',
    '/w/studio/settings/export',
  ])
  .concat([
    '/settings',
    '/settings/notifications',
    '/settings/feed',
    '/settings/api-keys',
    '/connect',
    '/settings/export',
  ])
  .concat(['/bookmarks', '/teams', '/tags/morning', '/nowhere']);

for (const [theme, width] of [
  ['dark', 1366],
  ['light', 1366],
  ['light', 320],
] as const) {
  test(`${theme} pages are readable at ${width} px`, async ({ page }) => {
    test.setTimeout(180_000);
    await serve(page, {
      ...answers,
      '/api/config': {
        customization: {
          version: 1,
          instance: { id: 'caxadia', productId: 'caxadia' },
          branding: { theme, allowUserTheme: true },
        },
      },
    });
    await page.setViewportSize({ width, height: 900 });
    for (const path of pages) {
      await test.step(path, async () => {
        await page.goto(path);
        await expect(page.locator('html')).toHaveAttribute('data-theme', theme);
        await expect(page.locator('h1').first()).toBeAttached();
        await page.waitForLoadState('networkidle');
        await expect.soft(page.getByRole('alert').filter({ hasText: /\S/ }), path).toHaveCount(0);
        if (path === '/explore') {
          await page.getByLabel('Your post', { exact: true }).fill('A thought');
          await page.getByRole('button', { name: 'Add another post' }).click();
          await page.getByText('Everyone on this network can see and reply').click();
        }
        if (path === '/drafts') {
          await page.locator('article').first().getByLabel('Post actions').click();
          await page.getByRole('button', { name: 'Edit post' }).click();
          await page.getByRole('button', { name: 'Change schedule' }).click();
          const settled = (dialog: Element) =>
            Promise.all(dialog.getAnimations({ subtree: true }).map((animation) => animation.finished));
          await page.locator('.dialog-backdrop').evaluate(settled);
        }
        const { violations } = await new AxeBuilder({ page })
          .withTags(['wcag2a', 'wcag2aa', 'wcag21aa', 'wcag22aa'])
          .analyze();
        const found = violations
          .filter((v) => v.impact === 'serious' || v.impact === 'critical')
          .map((v) => `${v.id}: ${v.nodes.map((n) => n.target.join(' ')).join(', ')}`);
        expect.soft(found, `${theme} ${path}`).toEqual([]);
        const wide = await page.evaluate(() => document.documentElement.scrollWidth);
        expect.soft(wide, `${path} is no wider than the screen`).toBeLessThanOrEqual(width);
      });
    }
  });
}
