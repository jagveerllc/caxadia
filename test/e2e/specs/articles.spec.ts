// Articles: reader pages, the sitemap and robots (public), the redirect into the app
// without a lookup (private), the /a/ route, revisions and restore, the preview renderer, the public link, and covers.
import { Api, appFetch } from '../lib/api.ts';
import { APP, PUBLIC } from '../lib/env.ts';
import { expect, open, test, throughAccounts } from '../lib/fixtures.ts';
import { png } from '../lib/images.ts';
import { expectNotFound, expectReadable, MISSING } from '../lib/leaks.ts';
import {
  createAgent,
  createTeam,
  credential,
  marker,
  people,
  type Person,
  type Post,
  type Team,
} from '../lib/people.ts';

const anonymous = Api.anonymous();

type Page = { status: number; headers: Headers; text: string };
/** An anonymous request for a page outside /api (reader pages, the sitemap, robots), redirects not followed. */
async function get(path: string, headers: Record<string, string> = {}): Promise<Page> {
  const res = await appFetch(new URL(path, APP), { headers, redirect: 'manual' });
  return { status: res.status, headers: res.headers, text: await res.text() };
}

async function article(person: Person, label: string, options: Parameters<Person['post']>[1] = {}): Promise<Post> {
  const title = `${label[0]!.toUpperCase()}${label.slice(1)} ${marker('t')}`;
  return person.post(`${marker(label)}\n\nSome **Markdown** for the reader.`, { kind: 'article', title, ...options });
}

const readerPath = (handle: string, slug: string) => `/read/${handle}/${slug}`;
const meta = (html: string, property: string) =>
  new RegExp(`<meta (?:property|name)="${property}" content="([^"]*)"`).exec(html)?.[1] ?? null;

test.describe('public instance: reader pages, sitemap and robots', () => {
  test.skip(!PUBLIC, 'reader pages, the sitemap and robots serve content only on a public instance');

  let team: Team;
  let cover: Post;

  test.beforeAll(async () => {
    const { alice } = await people();
    team = await createTeam(alice, 'reader');
    const media = await alice.api.upload('POST', '/media', png(64, 32), { altText: 'The cover' });
    cover = await article(alice, 'covered', { mediaIds: [media.body.id] });
  });

  test('an article is a server-rendered page with canonical and OpenGraph tags; its cover fetches', async () => {
    const { alice } = await people();
    expect(cover.slug).toBeTruthy();
    expect(cover.readUrl).toBe(`${APP}${readerPath(alice.handle, cover.slug!)}`);
    const page = await get(cover.readUrl!);
    expect(page.status).toBe(200);
    expect(page.headers.get('content-type')).toContain('text/html');
    expect(page.headers.get('cache-control')).toBe('public, no-cache');
    expect(page.headers.get('etag')).toMatch(/^W\//);
    expect(page.headers.get('content-security-policy')).not.toContain('script-src');
    expect(page.text).toContain(`<link rel="canonical" href="${cover.readUrl}"`);
    expect(meta(page.text, 'og:title')).toBe(cover.title);
    expect(meta(page.text, 'og:type')).toBe('article');
    expect(meta(page.text, 'og:url')).toBe(cover.readUrl);
    expect(page.text).toContain('<strong>Markdown</strong>');
    expect(page.text).toContain(`/articles/${cover.id}`);
    expect(page.text).not.toMatch(/<script/i);
    const image = meta(page.text, 'og:image');
    expect(image).toContain(`/api/media/${cover.media[0]!.id}/content`);
    const fetched = await appFetch(new URL(image!.replace(/&amp;/g, '&'), APP));
    expect(fetched.status).toBe(200);
    expect(fetched.headers.get('content-type')).toMatch(/^image\//);
  });

  test('every unreadable case is the same 404 page: no-store, noindex, nothing restricted', async () => {
    const { alice } = await people();
    const teamOnly = await article(alice, 'teamonly', { as: team.externalId, audience: 'team' });
    expect(teamOnly.readUrl).toBeNull();
    const draft = await article(alice, 'neverpublished', { status: 'draft' });
    const unpublished = await article(alice, 'unpublished');
    await alice.api.ok('PATCH', `/posts/${unpublished.id}`, {
      body: unpublished.body,
      title: unpublished.title,
      status: 'draft',
    });
    const deleted = await article(alice, 'deletedarticle');
    await alice.api.ok('DELETE', `/posts/${deleted.id}`, undefined, 204);

    const reference = await get(readerPath('nobody-here', 'no-such-article'));
    expect(reference.status).toBe(404);
    const paths = [
      readerPath(team.slug, teamOnly.slug!),
      readerPath(alice.handle, 'neverpublished'),
      readerPath(alice.handle, unpublished.slug!),
      readerPath(alice.handle, deleted.slug!),
      readerPath(alice.handle, 'no-such-slug'),
      `/read/${alice.handle}`,
      `/read/${alice.handle}/${unpublished.slug}/extra`,
      '/read/NOT%20A%20HANDLE/x',
    ];
    for (const path of paths) {
      const page = await get(path);
      expect(page.status, path).toBe(404);
      expect(page.text, path).toBe(reference.text);
      expect(page.headers.get('cache-control'), path).toBe('no-store');
      expect(page.headers.get('x-robots-tag'), path).toBe('noindex');
      for (const post of [teamOnly, draft, unpublished, deleted]) {
        expect(page.text, path).not.toContain(post.title!);
        expect(page.text, path).not.toContain(post.body.split('\n')[0]!);
      }
    }
  });

  test('a short post has a page that link previews read, and Copy link gives its address', async ({ as }) => {
    const { alice } = await people();
    const text = marker('preview');
    const post = await alice.post(`Low tide <b>at</b> seven ${text}`);
    const shown = await get(post.readUrl!);
    expect(shown.status).toBe(200);
    expect(meta(shown.text, 'og:title')).toBe(`${alice.displayName} (@${alice.handle})`);
    expect(meta(shown.text, 'og:description')).toContain(text);
    expect(shown.text).not.toContain('<b>at');

    const page = await as('alice', `/posts/${post.id}`);
    await page.context().grantPermissions(['clipboard-read', 'clipboard-write']);
    await page.locator('summary[aria-label="Post actions"]').first().click();
    await page.getByRole('button', { name: 'Copy link' }).click();
    await expect(page.getByText('Link copied.')).toBeVisible();
    expect(await page.evaluate(() => navigator.clipboard.readText())).toBe(post.readUrl);
    await alice.api.ok('DELETE', `/posts/${post.id}`, undefined, 204);
    expect((await get(post.readUrl!)).status).toBe(404);
  });

  test('revalidation is 304; an edit changes the ETag; unpublishing makes it the 404', async () => {
    const { alice } = await people();
    const post = await article(alice, 'cached');
    const first = await get(post.readUrl!);
    const etag = first.headers.get('etag')!;
    expect((await get(post.readUrl!, { 'if-none-match': etag })).status).toBe(304);
    const edited = `${marker('edited')} new words`;
    await alice.api.ok('PATCH', `/posts/${post.id}`, { body: edited, title: post.title });
    const after = await get(post.readUrl!, { 'if-none-match': etag });
    expect(after.status).toBe(200);
    expect(after.headers.get('etag')).not.toBe(etag);
    expect(after.text).toContain(edited);
    await alice.api.ok('PATCH', `/posts/${post.id}`, { body: edited, title: post.title, status: 'draft' });
    const gone = await get(post.readUrl!, { 'if-none-match': after.headers.get('etag')! });
    expect(gone.status).toBe(404);
    expect(gone.text).not.toContain(edited);
  });

  test('the sitemap lists only public articles; robots allows /read/ and names the sitemap', async () => {
    const { alice } = await people();
    const published = await article(alice, 'listed');
    const teamOnly = await article(alice, 'unlisted', { as: team.externalId, audience: 'team' });
    const unpublished = await article(alice, 'withdrawn');
    await alice.api.ok('PATCH', `/posts/${unpublished.id}`, {
      body: unpublished.body,
      title: unpublished.title,
      status: 'draft',
    });
    const sitemap = await get('/sitemap.xml');
    expect(sitemap.status).toBe(200);
    expect(sitemap.headers.get('content-type')).toContain('xml');
    expect(sitemap.text).toContain(`<loc>${published.readUrl}</loc>`);
    expect(sitemap.text).toContain(`<loc>${cover.readUrl}</loc>`);
    expect(sitemap.text).not.toContain(readerPath(team.slug, teamOnly.slug!));
    expect(sitemap.text).not.toContain(readerPath(alice.handle, unpublished.slug!));
    const robots = await get('/robots.txt');
    expect(robots.status).toBe(200);
    expect(robots.text).toContain('Allow: /read/');
    expect(robots.text).toContain('Disallow: /');
    expect(robots.text).toContain(`Sitemap: ${APP}/sitemap.xml`);
  });

  test('a team-only article’s cover never appears on a public surface', async () => {
    const { alice } = await people();
    const media = await alice.api.upload('POST', '/media', png(40, 20), { altText: 'Team cover' });
    const teamOnly = await article(alice, 'teamcover', {
      as: team.externalId,
      audience: 'team',
      mediaIds: [media.body.id],
    });
    const id = teamOnly.media[0]!.id;
    for (const path of [readerPath(team.slug, teamOnly.slug!), '/sitemap.xml'])
      expect((await get(path)).text, path).not.toContain(id);
    for (const path of ['/feed?limit=50', '/feed?kind=article&limit=50', `/feed?author=${team.externalId}`])
      expect((await anonymous.get(path)).text, path).not.toContain(id);
    expect((await get(`/api/media/${id}/content`)).status).toBe(404);
  });
});

test.describe('private instance: no reader pages', () => {
  test.skip(PUBLIC, 'the private instance redirects into the app instead');

  test('/read/ is a 302 into the app with no lookup; no sitemap; robots disallows everything', async () => {
    const { alice, bob } = await people();
    const post = await article(alice, 'privateread');
    // The reader URL exists on a private instance too: it leads into the app, behind sign-in.
    expect(post.readUrl).toBe(`${APP}${readerPath(alice.handle, post.slug!)}`);
    // An existing article and a made-up one get the same answer: nothing was looked up.
    for (const [handle, slug] of [
      [alice.handle, post.slug!],
      ['nobody-here', 'no-such-article'],
    ]) {
      for (const headers of [{}, { authorization: 'Bearer not-a-token' }] as Record<string, string>[]) {
        const res = await get(readerPath(handle!, slug!), headers);
        expect(res.status, `${handle}/${slug}`).toBe(302);
        expect(res.headers.get('location')).toBe(`/a/${handle}/${slug}`);
        expect(res.headers.get('cache-control')).toBe('no-store');
        expect(res.text).not.toContain(post.title!);
      }
    }
    const sitemap = await get('/sitemap.xml');
    expect(sitemap.status).toBe(404);
    expect(sitemap.headers.get('cache-control')).toBe('no-store');
    expect(sitemap.text).not.toContain(post.slug!);
    const robots = await get('/robots.txt');
    expect(robots.text).toContain('Disallow: /');
    expect(robots.text).not.toContain('Allow: /read/');
    expect(robots.text).not.toContain('Sitemap');
    await expectReadable(bob.api, post);
  });

  test('an anonymous reader following a /read/ link signs in and lands on the article', async ({ browser }) => {
    const { alice } = await people();
    const post = await article(alice, 'signinread');
    const page = await (await browser.newContext()).newPage();
    await page.goto(`${APP}${readerPath(alice.handle, post.slug!)}`);
    await expect(page).toHaveURL(/\/signin\?returnUrl=/);
    expect(await page.content()).not.toContain(post.title!);
    await throughAccounts(page, 'bob');
    await expect(page).toHaveURL(`${APP}/articles/${post.id}`, { timeout: 30_000 });
    await expect(page.getByRole('heading', { name: post.title! })).toBeVisible();
    await page.context().close();
  });
});

test('an outsider gets "not found" for a team-only article, by slug and in the app', async ({ as }) => {
  const { alice, mallory } = await people();
  const team = await createTeam(alice, 'slugteam');
  const post = await article(alice, 'slugteam', { as: team.externalId, audience: 'team' });
  const missing = await mallory.api.get(`/articles/by-slug/${team.slug}/no-such-article`);
  const res = await mallory.api.get(`/articles/by-slug/${team.slug}/${post.slug}`);
  expect(res.status).toBe(404);
  expect(res.body.title).toBe(missing.body.title);
  expect(res.text).not.toContain(post.title!);
  expect((await alice.api.ok('GET', `/articles/by-slug/${team.slug}/${post.slug}`)).post.id).toBe(post.id);
  const page = await as('mallory', `/a/${team.slug}/${post.slug}`);
  await expect(page.getByRole('heading', { name: 'Article not found' })).toBeVisible();
  expect(await page.content()).not.toContain(post.title!);
});

test('revisions are for editors only; a restore puts the old content live', async () => {
  const { alice, bob, carol, mallory } = await people();
  const team = await createTeam(alice, 'revisions', [[bob], [carol, 'Viewer']]);
  const agent = await createAgent(alice, team);
  const [postOnly, readOnly, articleScope] = [
    await credential(alice, team, agent, ['read', 'post']),
    await credential(alice, team, agent, ['read']),
    await credential(alice, team, agent, ['read', 'article']),
  ];
  const post = await article(alice, 'revised', { as: team.externalId });
  const v1 = post.body;
  const v2 = `${marker('second')} replaced`;
  await alice.api.ok('PATCH', `/posts/${post.id}`, { body: v2, title: post.title });

  const reference = await mallory.api.get(`/posts/${MISSING}/revisions`);
  for (const api of [carol.api, mallory.api, postOnly.api, readOnly.api]) {
    for (const path of [`/posts/${post.id}/revisions`, `/posts/${post.id}/revisions/1`]) {
      const res = await api.get(path);
      expect(res.status, `${api.label} ${path}`).toBe(404);
      expect(res.body.title).toBe(reference.body.title);
      expect(res.text).not.toContain(v1.split('\n')[0]!);
    }
    expect((await api.post(`/posts/${post.id}/revisions/1/restore`)).status, api.label).toBe(404);
    expect((await api.get(`/posts/${post.id}`)).body?.post?.revisionCount ?? 0, api.label).toBe(0);
  }
  for (const api of [alice.api, bob.api, articleScope.api]) {
    const list = await api.ok('GET', `/posts/${post.id}/revisions`);
    expect(
      list.items.map((r: { number: number }) => r.number),
      api.label
    ).toEqual([2, 1]);
  }
  const first = await bob.api.ok('GET', `/posts/${post.id}/revisions/1`);
  expect(first.body).toBe(v1);
  expect(first.html).toContain('<strong>Markdown</strong>');

  const restored = await bob.api.ok('POST', `/posts/${post.id}/revisions/1/restore`);
  expect(restored.body).toBe(v1);
  expect((await expectReadable(mallory.api, { ...post, body: v1 })).body).toBe(v1);
  expect((await alice.api.ok('GET', `/posts/${post.id}/revisions`)).items[0].number).toBe(3);
  if (PUBLIC) expect((await get(post.readUrl!)).text).toContain(v1.split('\n')[0]!);
});

test('the preview renders unsafe links and raw HTML as text, for humans only', async ({ as }) => {
  const { alice } = await people();
  const body = '[click me](javascript:alert(1)) and <script>alert(2)</script> and [ok](https://example.org)';
  const preview = await alice.api.ok('POST', '/articles/preview', { title: 'Preview', body });
  expect(preview.html).not.toMatch(/href="javascript:/i);
  expect(preview.html).not.toContain('<script');
  expect(preview.html).toContain('click me');
  expect(preview.html).toContain('href="https://example.org"');
  const team = await createTeam(alice, 'preview');
  const agent = await credential(alice, team, await createAgent(alice, team), ['read', 'article']);
  expect((await agent.api.post('/articles/preview', { body })).status).toBe(403);

  const page = await as('alice', '/articles/new');
  await page.getByLabel('Article title').fill('Preview check');
  await page.getByLabel('Article content').fill(body);
  await page.getByRole('group', { name: 'Editor view' }).getByRole('button', { name: 'Preview' }).click();
  const pane = page.getByRole('article', { name: 'Preview' });
  await expect(pane).toContainText('click me');
  await expect(pane.locator('a[href^="javascript"]')).toHaveCount(0);
  await expect(pane.locator('script')).toHaveCount(0);
  await expect(pane.locator('a[href="https://example.org"]')).toHaveCount(1);
});

test('sharing an article copies its public page where there is one, else its page in the app', async ({ as }) => {
  const { alice } = await people();
  const team = await createTeam(alice, 'sharing');
  const forAll = await article(alice, 'shared');
  const teamOnly = await article(alice, 'notpublic', { as: team.externalId, audience: 'team' });
  const page = await as('alice', `/articles/${forAll.id}`);
  await page.context().grantPermissions(['clipboard-read', 'clipboard-write']);
  const share = async (path: string) => {
    await open(page, path);
    await page.getByRole('button', { name: 'Share' }).click();
    await expect(page.getByRole('button', { name: 'Link copied' })).toBeVisible();
    return page.evaluate(() => navigator.clipboard.readText());
  };
  expect(await share(`/articles/${forAll.id}`)).toBe(PUBLIC ? forAll.readUrl : `${APP}/articles/${forAll.id}`);
  expect(await share(`/articles/${teamOnly.id}`)).toBe(`${APP}/articles/${teamOnly.id}`);
  const { mallory } = await people();
  await expectNotFound(mallory.api, teamOnly);
});
