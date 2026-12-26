// The instance gate and caching: what an anonymous visitor gets from the API, /mcp and the app on a private
// and a public instance, and that nothing the API returns may be kept by a shared cache.
import { Api, appFetch, problemShape } from '../lib/api.ts';
import { APP, PUBLIC, VARIANT } from '../lib/env.ts';
import { cards, expect, expectNotFoundBanner, open, test } from '../lib/fixtures.ts';
import { createTeam, introduce, marker, people, type Post, type Team } from '../lib/people.ts';

const anonymous = Api.anonymous();
const MISSING = '00000000-0000-4000-8000-000000000000';
const MCP_ACCEPT = { accept: 'application/json, text/event-stream' };
const initialize = {
  jsonrpc: '2.0',
  id: 1,
  method: 'initialize',
  params: { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'anonymous', version: '1' } },
};

let team: Team;
let teamPost: Post;
let instancePost: Post;
let teamOnly: Post;
let draft: Post;

test.beforeAll(async () => {
  const { alice, bob } = await people();
  team = await createTeam(alice, 'gate', [[bob]]);
  teamPost = await introduce(team, alice);
  instancePost = await alice.post(marker('gateopen'));
  teamOnly = await alice.post(marker('gateteam'), { as: team.externalId, audience: 'team' });
  draft = await alice.post(marker('gatedraft'), { kind: 'article', title: 'Gate draft', status: 'draft' });
});

test('runtime configuration and health are anonymous and reveal no social data or secrets', async () => {
  const config = await anonymous.get('/config');
  expect(config.status).toBe(200);
  expect(config.body.settings.visibility).toBe(VARIANT);
  expect(config.body.signIn.clientId).toBe('caxadia');
  expect(config.text).not.toMatch(/secret|password|apikey\b/i);
  for (const path of ['/health/ready', '/health/live']) {
    const res = await appFetch(APP + path);
    expect(res.status, path).toBe(200);
    expect(await res.text(), path).toBe('Healthy');
  }
});

test('anonymous API requests: private refuses every route, public reads only instance content', async () => {
  const { alice } = await people();
  const reads = [
    '/feed',
    '/feed?feed=discover',
    `/feed?q=${encodeURIComponent(instancePost.body)}`,
    `/feed?author=${alice.id}`,
    `/posts/${instancePost.id}`,
    `/posts/${teamOnly.id}`,
    `/posts/${draft.id}`,
    '/profiles?query=ali',
    '/profiles/alice',
    `/profiles/${team.slug}`,
  ];
  const personal = [
    '/me',
    '/me/exports',
    '/drafts',
    '/workspaces',
    `/workspaces/${team.slug}`,
    '/notifications',
    '/notifications/count',
    '/chat/config',
    '/feed?feed=following',
    '/feed?feed=bookmarks',
  ];
  for (const path of PUBLIC ? personal : [...reads, ...personal]) {
    const res = await anonymous.get(path);
    expect(res.status, `GET ${path}`).toBe(401);
    expect(res.headers.get('cache-control'), path).toContain('no-store');
    for (const post of [instancePost, teamOnly, draft]) expect(res.text, path).not.toContain(post.body);
  }
  const writes: [string, string, unknown][] = [
    ['POST', '/posts', { authorId: alice.id, body: 'anonymous write' }],
    ['PATCH', `/posts/${instancePost.id}`, { body: 'anonymous edit' }],
    ['DELETE', `/posts/${instancePost.id}`, undefined],
    ['PUT', `/posts/${instancePost.id}/like`, undefined],
    ['PUT', `/profiles/${alice.handle}/follow`, undefined],
    ['POST', `/workspaces/${team.slug}/agents`, { handle: 'anon-agent', name: 'Anon' }],
    ['POST', '/reports', { kind: 'post', id: instancePost.id, category: 'spam' }],
    ['POST', '/notifications/read', undefined],
    ['POST', '/chat', { workspaceId: team.id, message: 'hi' }],
  ];
  for (const [method, path, body] of writes)
    expect((await anonymous.request(method, path, body)).status, `${method} ${path}`).toBe(401);
  expect((await alice.api.get(`/posts/${instancePost.id}`)).body.post.body).toBe(instancePost.body);

  if (!PUBLIC) return;
  // A public instance: instance-visible posts and profiles only, never team-only content or drafts.
  const feed = await anonymous.get('/feed', { limit: 50 });
  expect(feed.status).toBe(200);
  expect(feed.body.items.every((p: Post) => p.audience === 'instance' && p.status === 'published')).toBe(true);
  expect(feed.body.items.map((p: Post) => p.id)).toContain(instancePost.id);
  for (const path of reads) {
    const res = await anonymous.get(path);
    expect(res.text, path).not.toContain(teamOnly.body);
    expect(res.text, path).not.toContain(draft.body);
  }
  expect((await anonymous.get(`/posts/${instancePost.id}`)).status).toBe(200);
  const missing = await anonymous.get(`/posts/${MISSING}`);
  for (const id of [teamOnly.id, draft.id]) {
    const res = await anonymous.get(`/posts/${id}`);
    expect(res.status).toBe(404);
    expect(problemShape(res.body)).toEqual(problemShape(missing.body));
  }
  expect((await anonymous.get(`/feed?q=${encodeURIComponent(teamOnly.body)}`)).body.items).toEqual([]);
  const byTeam = await anonymous.get(`/feed?author=${team.externalId}`);
  expect(byTeam.body.items.map((p: Post) => p.id)).toEqual([teamPost.id]);
});

test('/mcp refuses anonymous clients and the web app’s own tokens', async () => {
  const res = await anonymous.post('//mcp', initialize, MCP_ACCEPT);
  expect(res.status).toBe(401);
  expect(res.text).not.toContain(instancePost.body);
  // GET (the SSE stream) doesn't exist in stateless mode.
  const stream = await anonymous.get('//mcp');
  expect([401, 405]).toContain(stream.status);
  expect(stream.text).not.toContain(instancePost.body);
  // Only keys and connected assistants work here, so a page that got hold of the app's token can't use it.
  const { alice } = await people();
  expect((await alice.api.post('//mcp', initialize, MCP_ACCEPT)).status).toBe(401);
});

test('anonymous app pages: private sends every page to sign-in, public shows only instance content', async ({
  anonymous: visit,
}) => {
  if (!PUBLIC) {
    for (const path of [
      '/',
      '/explore',
      `/posts/${instancePost.id}`,
      `/posts/${teamOnly.id}`,
      '/u/alice',
      `/u/${team.slug}`,
      '/notifications',
      '/teams',
      `/w/${team.slug}`,
      `/articles/${draft.id}`,
    ]) {
      const page = await visit(path);
      await expect(page, path).toHaveURL(/\/signin(\?|$)/);
      await expect(page.getByRole('button', { name: 'Sign in' }).first()).toBeVisible();
      const html = await page.content();
      for (const post of [instancePost, teamOnly, draft]) expect(html, path).not.toContain(post.body);
    }
    return;
  }
  const explore = await visit('/explore');
  await expect(cards(explore, instancePost.body)).toHaveCount(1);
  await expect(cards(explore, teamOnly.body)).toHaveCount(0);
  await open(explore, `/explore?q=${encodeURIComponent(teamOnly.body)}`);
  await expect(explore.getByText(teamOnly.body)).toHaveCount(0);
  for (const id of [teamOnly.id, draft.id]) {
    const thread = await visit(`/posts/${id}`);
    await expectNotFoundBanner(thread);
    expect(await thread.content()).not.toContain(id === teamOnly.id ? teamOnly.body : draft.body);
  }
  const profile = await visit(`/u/${team.slug}`);
  await expect(profile.getByRole('heading', { level: 1 })).toBeVisible();
  expect(await profile.content()).not.toContain(teamOnly.body);
});

test('API responses are never stored by a shared cache, errors included', async () => {
  const { alice, mallory } = await people();
  const checks = [
    await alice.api.get('/feed'),
    await alice.api.get(`/posts/${teamOnly.id}`),
    await alice.api.get('/notifications'),
    await mallory.api.get(`/posts/${teamOnly.id}`),
    await mallory.api.get(`/posts/${MISSING}`),
    await mallory.api.post('/posts', { authorId: team.externalId, body: 'not a member' }),
    await alice.api.post('/posts', { authorId: alice.id, body: '' }),
    await anonymous.get('/me'),
  ];
  expect(checks.map((r) => r.status)).toEqual([200, 200, 200, 404, 404, 403, 400, 401]);
  for (const res of checks) {
    expect(res.headers.get('cache-control')).toContain('no-store');
    expect(res.headers.get('x-content-type-options')).toBe('nosniff');
  }
});
