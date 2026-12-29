// Media: uploading and attaching, alt text, and the content route's access checks
// on signed, viewer-bound URLs. An image URL in a response is signed for whoever received it
// and works for whoever holds it, evaluated as that viewer, until it expires or that viewer loses access; so the
// outsider checks below use the URLs an outsider can actually make (unsigned, or another viewer's with her own id).
// Media:RequireAltText and Media:SignedUrlMinutes differ by variant (run.sh): public runs with true and 1 minute.
import { Api, appFetch, problemShape, type Upload } from '../lib/api.ts';
import { APP, PUBLIC } from '../lib/env.ts';
import { cards, expect, test } from '../lib/fixtures.ts';
import { oversized, png, svg, text } from '../lib/images.ts';
import { expectNotFound, MISSING } from '../lib/leaks.ts';
import { Mcp } from '../lib/mcp.ts';
import {
  createAgent,
  createTeam,
  credential,
  idempotencyKey,
  marker,
  people,
  removeMember,
  revoke,
  type Media,
  type Person,
  type Post,
} from '../lib/people.ts';

const anonymous = Api.anonymous();
let requireAltText = false;

test.beforeAll(async () => {
  requireAltText = (await anonymous.ok('GET', '/config')).settings.media.requireAltText;
});

async function upload(api: Api, file: Upload = png(), altText = 'A test image'): Promise<Media> {
  const res = await api.upload('POST', '/media', file, altText ? { altText } : {});
  if (res.status !== 201) throw new Error(`${api.label} upload: ${res.status} ${res.text}`);
  return res.body;
}

/** A published post with one image (alt text always given, so it works with Media:RequireAltText too). */
async function imagePost(person: Person, body: string, options: Parameters<Person['post']>[1] = {}): Promise<Post> {
  const media = await upload(person.api);
  return person.post(body, { ...options, mediaIds: [media.id] });
}

type Content = { status: number; headers: Headers; body: Buffer };
async function content(url: string, headers: Record<string, string> = {}): Promise<Content> {
  const res = await appFetch(new URL(url, APP), { headers });
  return { status: res.status, headers: res.headers, body: Buffer.from(await res.arrayBuffer()) };
}
const unsigned = (url: string) => new URL(url, APP).pathname;
const withParams = (url: string, change: Record<string, string>) => {
  const u = new URL(url, APP);
  for (const [k, v] of Object.entries(change)) u.searchParams.set(k, v);
  return u.pathname + u.search;
};

async function expectImage(url: string): Promise<Content> {
  const res = await content(url);
  expect(res.status, url).toBe(200);
  expect(res.headers.get('content-type')).toMatch(/^image\//);
  expect(res.headers.get('x-content-type-options')).toBe('nosniff');
  expect(res.headers.get('content-security-policy')).toBe("default-src 'none'; sandbox");
  return res;
}

/** Refused exactly like an unknown image with the same kind of query, and not stored by any cache. */
async function expectRefused(url: string): Promise<void> {
  const res = await content(url);
  const query = new URL(url, APP).search;
  const missing = await content(`/api/media/${MISSING}/content${query}`);
  expect(res.status, url).toBe(404);
  expect(problemShape(JSON.parse(res.body.toString())), url).toEqual(problemShape(JSON.parse(missing.body.toString())));
  expect(res.headers.get('cache-control'), url).toContain('no-store');
  expect(res.headers.get('content-type'), url).not.toMatch(/^image\//);
}

test('1–2. upload and attach in the browser, including an image-only post; alt text when it is required', async ({
  as,
}) => {
  const { alice } = await people();
  const page = await as('alice', '/');
  const composer = page.locator('app-composer').first();
  const postButton = composer.getByRole('button', { name: 'Post', exact: true });

  // With text.
  const body = marker('mediaui');
  await composer.getByPlaceholder('What’s on your mind?').fill(body);
  await composer
    .locator('input[type=file]')
    .setInputFiles({ name: 'a.png', mimeType: 'image/png', buffer: png().bytes });
  const alt = composer.getByPlaceholder(/What’s in this image\?/);
  await expect(alt).toBeVisible();
  await expect(composer.getByRole('status').filter({ hasText: 'Uploading' })).toHaveCount(0);
  if (requireAltText) {
    await expect(composer.getByText('Describe image 1 (required)')).toBeVisible();
    await expect(postButton).toBeDisabled();
  }
  const description = `A red square ${marker('alt')}`;
  await alt.fill(description);
  await expect(postButton).toBeEnabled();
  await postButton.click();
  const image = cards(page, body).locator(`img[alt="${description}"]`);
  await expect(image).toBeVisible();
  await expect.poll(() => image.evaluate((img) => (img as HTMLImageElement).naturalWidth)).toBe(24);

  // Image only: no text at all. First the composer must be ready again (it ignores files while publishing).
  await expect(composer.getByPlaceholder('What’s on your mind?')).toBeEnabled();
  await expect(composer.getByPlaceholder('What’s on your mind?')).toHaveValue('');
  await expect(composer.locator('.attachment')).toHaveCount(0);
  await composer
    .locator('input[type=file]')
    .setInputFiles({ name: 'b.png', mimeType: 'image/png', buffer: png(30, 30).bytes });
  await expect(composer.getByRole('status').filter({ hasText: 'Uploading' })).toHaveCount(0);
  if (requireAltText) await expect(postButton).toBeDisabled();
  const onlyAlt = `Image only ${marker('alt')}`;
  await composer.getByPlaceholder(/What’s in this image\?/).fill(onlyAlt);
  await postButton.click();
  const only = page.locator('app-post-card').filter({ has: page.locator(`img[alt="${onlyAlt}"]`) });
  await expect(only.locator('img')).toBeVisible();
  const posted = (await alice.feed({ author: alice.id, limit: 5 })).items.find((p) => p.media[0]?.altText === onlyAlt);
  expect(posted?.body).toBe('');
  expect(posted?.media.map((m) => [m.width, m.height, m.contentType])).toEqual([[30, 30, 'image/png']]);
});

test('2. Media:RequireAltText decides whether an image without alt text may be attached', async () => {
  const { alice } = await people();
  const bare = await upload(alice.api, png(), '');
  const res = await alice.tryPost(marker('noalt'), { mediaIds: [bare.id] });
  if (!requireAltText) {
    expect(res.status).toBe(201);
    return;
  }
  expect(res.status).toBe(400);
  expect((res.body as unknown as { type: string }).type).toContain('alt-text-required');
  await alice.api.ok('PATCH', `/media/${bare.id}`, { altText: 'Now described' });
  expect((await alice.tryPost(marker('nowalt'), { mediaIds: [bare.id] })).status).toBe(201);
});

test('3–4. a team-only image: refused to outsiders, and to a member once removed', async ({ as }) => {
  const { alice, bob, mallory } = await people();
  const team = await createTeam(alice, 'media', [[bob]]);
  const post = await imagePost(alice, marker('teamimage'), { as: team.externalId, audience: 'team' });
  const bobsUrl = (await bob.api.ok('GET', `/posts/${post.id}`)).post.media[0].url as string;
  expect(new URL(bobsUrl, APP).searchParams.get('v')).toBe(bob.id);
  const image = await expectImage(bobsUrl);
  // A browser asks again each time, so that a hidden picture is gone at once.
  expect(image.headers.get('cache-control')).toBe('private, no-cache');

  await expectNotFound(mallory.api, post);
  await expectRefused(unsigned(bobsUrl));
  await expectRefused(withParams(bobsUrl, { v: mallory.id }));
  const outsider = await as('mallory', '/');
  const opened = await outsider.goto(APP + unsigned(bobsUrl));
  expect(opened?.status()).toBe(404);

  await removeMember(team, bob);
  await expectRefused(bobsUrl);
});

test('5. a block, or a deletion, after the URL was signed ends it', async () => {
  const { alice, bob, mallory } = await people();
  const post = await imagePost(alice, marker('blockimage'));
  const mallorysUrl = (await mallory.api.ok('GET', `/posts/${post.id}`)).post.media[0].url as string;
  await expectImage(mallorysUrl);
  await mallory.relate(alice.handle, 'block');
  try {
    await expectRefused(mallorysUrl);
  } finally {
    await mallory.relate(alice.handle, 'block', false);
  }
  const bobsUrl = (await bob.api.ok('GET', `/posts/${post.id}`)).post.media[0].url as string;
  const alicesUrl = post.media[0]!.url;
  await expectImage(bobsUrl);
  await alice.api.ok('DELETE', `/posts/${post.id}`, undefined, 204);
  await expectRefused(bobsUrl);
  await expectRefused(alicesUrl);
});

test('6. anonymous, unsigned: public revalidates every use, private reads nothing', async () => {
  const { alice } = await people();
  const post = await imagePost(alice, marker('anonimage'));
  const path = unsigned(post.media[0]!.url);
  if (!PUBLIC) {
    await expectRefused(path);
    expect((await anonymous.get(`/posts/${post.id}`)).status).toBe(401);
    return;
  }
  const url = (await anonymous.ok('GET', `/posts/${post.id}`)).post.media[0].url as string;
  expect(new URL(url, APP).search).toBe('');
  const first = await expectImage(url);
  expect(first.headers.get('cache-control')).toBe('public, no-cache');
  const etag = first.headers.get('etag')!;
  expect(etag).toBeTruthy();
  const again = await content(url, { 'if-none-match': etag });
  expect(again.status).toBe(304);
  // A team-only image is never public.
  const team = await createTeam(alice, 'anonmedia');
  const teamOnly = await imagePost(alice, marker('anonteam'), { as: team.externalId, audience: 'team' });
  await expectRefused(unsigned(teamOnly.media[0]!.url));
});

test('7. an expired URL is refused', async () => {
  const { alice, bob } = await people();
  const post = await imagePost(alice, marker('expiry'));
  const url = (await bob.api.ok('GET', `/posts/${post.id}`)).post.media[0].url as string;
  const expires = Number(new URL(url, APP).searchParams.get('e'));
  const left = expires * 1000 - Date.now();
  test.skip(
    left > 120_000,
    `needs Media:SignedUrlMinutes=1 (the public variant); this URL lasts ${Math.round(left / 1000)} s`
  );
  await expectImage(url);
  await new Promise((resolve) => setTimeout(resolve, left + 3_000));
  await expectRefused(url);
  // A fresh read signs a fresh URL.
  await expectImage((await bob.api.ok('GET', `/posts/${post.id}`)).post.media[0].url);
});

test('8. a tampered v, e or s is the unknown-image 404', async () => {
  const { alice, bob } = await people();
  const post = await imagePost(alice, marker('tamper'));
  const url = (await bob.api.ok('GET', `/posts/${post.id}`)).post.media[0].url as string;
  await expectImage(url);
  const q = new URL(url, APP).searchParams;
  const s = q.get('s')!;
  for (const change of [
    { v: alice.id },
    { v: '0' },
    { e: String(Number(q.get('e')) + 60) },
    { s: (s[0] === 'A' ? 'B' : 'A') + s.slice(1) },
    { s: '' },
  ] as Record<string, string>[])
    await expectRefused(withParams(url, change));
});

test('9. an agent uploads over HTTP, attaches through MCP, and its URL ends with its credential', async () => {
  const { alice } = await people();
  const team = await createTeam(alice, 'mediaagent');
  const agent = await createAgent(alice, team);
  const writer = await credential(alice, team, agent, ['read', 'post']);
  const media = await upload(writer.api);
  const mcp = await Mcp.connect(writer.token);
  let url: string;
  try {
    const post: Post = await mcp.ok('create_post', {
      authorId: agent.id,
      body: '',
      idempotencyKey: idempotencyKey(),
      mediaIds: [media.id],
    });
    expect(post.media.map((m) => m.id)).toEqual([media.id]);
    url = (await mcp.ok('read_post', { id: post.id })).post.media[0].url;
    expect(new URL(url, APP).searchParams.get('v')).toBe(agent.id);
    await expectImage(url);
  } finally {
    await mcp.close();
  }
  await revoke(alice, team, agent, writer.id);
  await expectRefused(url);
  // A read-only credential can't upload.
  const reader = await credential(alice, team, agent, ['read']);
  expect((await reader.api.upload('POST', '/media', png(), { altText: 'x' })).status).toBe(403);
});

test('10. an image-only quote; quoting team-only content makes its image team-only', async () => {
  const { alice, bob, mallory } = await people();
  const original = await alice.post(marker('quotedforimage'));
  const media = await upload(bob.api);
  const quote = await bob.post('', { quoteOfId: original.id, mediaIds: [media.id] });
  expect(quote.body).toBe('');
  expect(quote.quote?.post?.id).toBe(original.id);
  await expectImage((await mallory.api.ok('GET', `/posts/${quote.id}`)).post.media[0].url);

  const team = await createTeam(alice, 'quoteimage', [[bob]]);
  const teamOnly = await alice.post(marker('teamquoted'), { as: team.externalId, audience: 'team' });
  const teamQuote = await imagePost(bob, '', { as: team.externalId, quoteOfId: teamOnly.id, audience: 'instance' });
  expect(teamQuote.audience).toBe('team');
  const alicesUrl = (await alice.api.ok('GET', `/posts/${teamQuote.id}`)).post.media[0].url as string;
  await expectImage(alicesUrl);
  await expectNotFound(mallory.api, teamQuote);
  await expectRefused(unsigned(alicesUrl));
  await expectRefused(withParams(alicesUrl, { v: mallory.id }));
});

test('11. uploads that are refused: not an image, too large, or not allowed to upload', async () => {
  const { alice, bob } = await people();
  for (const file of [svg(), text()]) {
    const res = await alice.api.upload('POST', '/media', file, { altText: 'x' });
    expect(res.status, file.name).toBe(400);
    expect(res.body.type, file.name).toContain('unsupported-image');
  }
  const big = await alice.api.upload('POST', '/media', oversized(9 * 1024 * 1024), { altText: 'x' });
  expect(big.status).toBe(413);
  expect(big.body.type).toContain('file-too-large');
  expect(big.body.max).toBe(8 * 1024 * 1024);
  expect((await anonymous.upload('POST', '/media', png(), { altText: 'x' })).status).toBe(401);
  // Someone else's upload can't be attached; it reads like an id that doesn't exist.
  const alices = await upload(alice.api);
  const taken = await bob.tryPost(marker('notmine'), { mediaIds: [alices.id] });
  const unknown = await bob.tryPost(marker('unknown'), { mediaIds: [MISSING] });
  expect(taken.status).toBe(400);
  expect(problemShape(taken.body)).toEqual(problemShape(unknown.body));
  // An unattached upload is the uploader's alone.
  await expectImage(alices.url);
  await expectRefused(withParams(alices.url, { v: bob.id }));
});
