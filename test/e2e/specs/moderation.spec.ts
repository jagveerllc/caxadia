// Moderation: a report leaves for Accounts with a copy of what the reporter sees, and what a moderator decides there
// comes back. Hidden posts and suspended people and teams are gone for everyone else, on every surface. The decisions
// are made together, since the app reads them every half minute, and undone at the end, since the people are shared.
import { inAccounts } from '../lib/accounts.ts';
import { Api, appFetch } from '../lib/api.ts';
import { ACCOUNTS, APP, PUBLIC } from '../lib/env.ts';
import { expect, open, test } from '../lib/fixtures.ts';
import { png } from '../lib/images.ts';
import { expectAbsent, expectNotFound, expectReadable, feedSurfaces } from '../lib/leaks.ts';
import { Mcp } from '../lib/mcp.ts';
import { aPerson, aPost, aTeam, decide, report } from '../lib/reports.ts';
import {
  apiKey,
  createAgent,
  createTeam,
  credential,
  marker,
  people,
  revoke,
  type Credential,
  type Person,
  type Post,
  type Team,
} from '../lib/people.ts';

const anonymous = Api.anonymous();
const MCP_ACCEPT = { accept: 'application/json, text/event-stream' };
const initialize = {
  jsonrpc: '2.0',
  id: 1,
  method: 'initialize',
  params: { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'e2e', version: '1' } },
};

const status = async (url: string) => (await appFetch(new URL(url, APP))).status;
async function imagePost(person: Person, body: string): Promise<Post> {
  const media = await person.api.upload('POST', '/media', png(), { altText: 'An image' });
  return person.post(body, { mediaIds: [media.body.id] });
}

type Report = {
  reporter: string;
  category: string;
  reason?: string;
  item: { kind: string; id: string; text: string; url: string; images?: unknown[] };
};
const reportsOf = async (text: string) =>
  (await inAccounts<Report[]>('GET', '/reports')).filter((r) => r.item.text === text);

test('people report from a post’s menu; Accounts gets a copy of what they see, and nobody reports team-only posts', async ({
  as,
}) => {
  const { alice, bob, mallory } = await people();
  const post = await imagePost(alice, marker('reported'));
  const page = await as('bob', `/posts/${post.id}`);
  await page.locator('summary[aria-label="Post actions"]').first().click();
  await page.getByRole('button', { name: 'Report post' }).click();
  const dialog = page.getByRole('dialog', { name: 'Report this post' });
  await dialog.getByRole('radio').first().check();
  await dialog.getByLabel('Anything to add? (optional)').fill('An e2e report');
  await dialog.getByRole('button', { name: 'Send report' }).click();
  await expect(dialog).toHaveCount(0);
  await page.locator('summary[aria-label="Post actions"]').first().click();
  await page.getByRole('link', { name: `Mute or block @${alice.handle}` }).click();
  await expect(page.getByRole('button', { name: 'Mute', exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Block', exact: true })).toBeVisible();
  const [sent] = await reportsOf(post.body);
  expect(sent).toMatchObject({ reporter: 'sub-bob', reason: 'An e2e report', item: { kind: 'post', id: post.id } });
  expect(sent!.item.url).toBe(`${APP}/posts/${post.id}`);
  expect(sent!.item.images).toHaveLength(1);

  // A person's own post has no such menu entry, and what the reporter can't see or the team keeps to itself stays there.
  await open(page, `/u/${bob.handle}`);
  await expect(page.getByRole('button', { name: 'Report', exact: false })).toHaveCount(0);
  const team = await createTeam(alice, 'reports', [[bob]]);
  const secret = await alice.post(marker('teamreport'), { as: team.externalId, audience: 'team' });
  for (const person of [bob, mallory]) expect((await report(person, 'post', secret.id)).status).toBe(404);
  expect(await reportsOf(secret.body)).toEqual([]);
  expect((await anonymous.post('/reports', { kind: 'post', id: post.id, category: 'spam' })).status).toBe(401);
  const agent = await credential(alice, team, await createAgent(alice, team), ['read', 'post']);
  expect((await agent.api.post('/reports', { kind: 'post', id: post.id, category: 'spam' })).status).toBe(403);
});

test.describe('after a moderator’s decision', () => {
  let hidden: Post;
  let hiddenArticle: Post;
  let theirs: Post;
  let theirArticle: Post;
  let quote: Post;
  let other: Post;
  let team: Team;
  let writer: Credential;
  let teamPosts: Post[];
  let imageUrl: string;
  let agentUrl: string;
  // For Dave, who is in none of the teams.
  const gone = async (post: Post) => (await (await people()).dave.api.get(`/posts/${post.id}`)).status === 404;
  const decided = async () => {
    const { mallory } = await people();
    return [aPost(hidden), aPost(hiddenArticle), aPerson(mallory), aTeam(team)];
  };

  test.beforeAll(async () => {
    const { alice, bob, carol, mallory } = await people();
    hidden = await alice.post(marker('hidden'));
    await bob.react(hidden.id, 'like');
    hiddenArticle = await alice.post(marker('hiddenarticle'), { kind: 'article', title: `Hidden ${marker('t')}` });

    theirs = await imagePost(mallory, `${marker('suspended')} hello @bob`);
    imageUrl = (await bob.api.ok('GET', `/posts/${theirs.id}`)).post.media[0].url;
    quote = await bob.post(marker('quotesuspended'), { quoteOfId: theirs.id });
    other = await alice.post(marker('likedbysuspended'));
    await mallory.react(other.id, 'like');
    theirArticle = await mallory.post(marker('suspendedarticle'), {
      kind: 'article',
      title: `Suspended ${marker('t')}`,
    });

    team = await createTeam(alice, 'suspteam', [[bob, 'Admin'], [carol]]);
    const agent = await createAgent(alice, team);
    writer = await credential(alice, team, agent, ['read', 'post']);
    const media = await writer.api.upload('POST', '/media', png(), { altText: 'Agent image' });
    teamPosts = [
      await alice.post(marker('teampost'), { as: team.externalId }),
      await writer.api.ok(
        'POST',
        '/posts',
        { authorId: agent.id, body: marker('agentimage'), mediaIds: [media.body.id] },
        201
      ),
    ];
    agentUrl = (await writer.api.ok('GET', `/posts/${teamPosts[1]!.id}`)).post.media[0].url;
    for (const url of [imageUrl, agentUrl]) expect(await status(url)).toBe(200);
    if (PUBLIC) for (const { readUrl } of [hiddenArticle, theirArticle]) expect(await status(readUrl!)).toBe(200);

    await decide(await decided(), true, () => gone(teamPosts[0]!));
  });

  test.afterAll(async () => {
    await decide(await decided(), false, async () => !(await gone(teamPosts[0]!)));
  });

  test('a hidden post is gone for everyone but its author, who can’t publish it again', async ({ as }) => {
    const { alice, bob, carol } = await people();
    for (const api of [bob.api, carol.api, ...(PUBLIC ? [anonymous] : [])]) {
      for (const post of [hidden, hiddenArticle]) await expectNotFound(api, post);
      expectAbsent(
        await feedSurfaces(api, [hidden, hiddenArticle]),
        [hidden, hiddenArticle],
        `${api.label} feeds after hiding`
      );
    }
    if (PUBLIC) expect(await status(hiddenArticle.readUrl!)).toBe(404);
    // Its author still reads it, but no feed lists it, and notifications about it go (the like was alice's).
    expect((await expectReadable(alice.api, hidden)).hidden).toBe(true);
    expectAbsent(await feedSurfaces(alice.api, [hidden]), [hidden], 'alice feeds');
    expect((await alice.notifications({ limit: 100 })).items.some((n) => n.postId === hidden.id)).toBe(false);
    await alice.api.patch(`/posts/${hidden.id}`, { body: `${hidden.body} again` });
    expect(await gone(hidden)).toBe(true);

    const page = await as('alice', `/posts/${hidden.id}`);
    const note = page.getByTestId('hidden-notice');
    await expect(note).toContainText('Hidden by a moderator');
    await expect(note.getByRole('link')).toHaveAttribute('href', new RegExp(`^${ACCOUNTS}/decisions`));
  });

  test('all of a suspended person’s content is gone for everyone else, on every surface', async () => {
    const { alice, bob, mallory } = await people();
    const both = [theirs, theirArticle];
    for (const api of [bob.api, alice.api, ...(PUBLIC ? [anonymous] : [])]) {
      for (const post of both) await expectNotFound(api, post);
      expect((await api.get(`/profiles/${mallory.handle}`)).status, api.label).toBe(404);
      expectAbsent(
        await feedSurfaces(api, both, [`/feed?author=${mallory.id}`, `/profiles?query=${mallory.handle}`]),
        both,
        api.label
      );
    }
    expect(await status(imageUrl)).toBe(404);
    expect((await bob.api.ok('GET', `/posts/${quote.id}`)).post.quote).toEqual({ id: theirs.id, post: null });
    expect((await bob.notifications({ limit: 100 })).items.some((n) => n.postId === theirs.id)).toBe(false);
    expect((await alice.notifications({ limit: 100 })).items.some((n) => n.actor.id === mallory.id)).toBe(false);
    expect((await alice.post(`${marker('mentionsuspended')} @mallory`)).mentions).toEqual([]);
    if (PUBLIC) {
      expect(await status(theirArticle.readUrl!)).toBe(404);
      expect(await appFetch(new URL('/sitemap.xml', APP)).then((r) => r.text())).not.toContain(theirArticle.slug!);
    }
    const mcp = await Mcp.connect((await apiKey(bob, [])).token);
    try {
      const texts = [
        (await mcp.call('read_post', { id: theirs.id })).text,
        (await mcp.call('read_feed', { author: mallory.id })).text,
        (await mcp.call('read_feed', { query: theirs.body.slice(0, 30) })).text,
        (await mcp.call('search_profiles', { query: mallory.handle })).text,
      ];
      expectAbsent(texts.join('\n'), both, 'bob MCP');
      expect(texts[3]).not.toContain(mallory.id);
    } finally {
      await mcp.close();
    }
  });

  test('a suspended person reads, but writes nothing, and the app says why', async ({ as }) => {
    const { alice, mallory } = await people();
    expect((await mallory.api.ok('GET', '/me')).profile.suspended).toBe(true);
    await expectReadable(mallory.api, theirs);
    await expectReadable(mallory.api, other);
    for (const [method, path, body] of [
      ['POST', '/posts', { authorId: mallory.id, body: 'while suspended' }],
      ['PATCH', `/posts/${theirs.id}`, { body: 'edit while suspended' }],
      ['DELETE', `/posts/${theirs.id}`, undefined],
      ['PUT', `/posts/${other.id}/like`, undefined],
      ['PUT', `/profiles/${alice.handle}/follow`, undefined],
      ['POST', '/notifications/read', undefined],
      ['POST', '/reports', { kind: 'post', id: other.id, category: 'spam' }],
    ] as const) {
      const res = await mallory.api.request(method, path, body);
      expect(res.status, `${method} ${path}`).toBe(403);
      expect(res.body?.type, `${method} ${path}`).toContain('suspended');
    }
    const page = await as('mallory', '/explore');
    await expect(page.getByText('Your account is suspended. You can read, export and delete')).toBeVisible();
    await expect(page.getByTestId('write')).toHaveCount(0);
  });

  test('a suspended team’s posts and agents are gone outside it, and nobody publishes as it', async () => {
    const { alice, carol, dave, mallory } = await people();
    expect((await writer.api.get('/me')).status).toBe(401);
    expect((await writer.api.post('//mcp', initialize, MCP_ACCEPT)).status).toBe(401);
    expect(await status(agentUrl)).toBe(404);
    for (const post of teamPosts) {
      for (const api of [dave.api, mallory.api, ...(PUBLIC ? [anonymous] : [])]) await expectNotFound(api, post);
      await expectReadable(carol.api, post);
    }
    expect((await alice.tryPost('as a suspended team', { as: team.externalId })).status).toBe(403);
  });
});

test('an agent’s image URL is bound to the credential it was read through', async () => {
  const { alice } = await people();
  const team = await createTeam(alice, 'credurl');
  const agent = await createAgent(alice, team);
  const [a, b] = [
    await credential(alice, team, agent, ['read', 'post']),
    await credential(alice, team, agent, ['read']),
  ];
  const media = await a.api.upload('POST', '/media', png(), { altText: 'Bound image' });
  const post = await a.api.ok('POST', '/posts', { authorId: agent.id, body: '', mediaIds: [media.body.id] }, 201);
  const mcp = await Mcp.connect(a.token);
  let viaA: string;
  try {
    viaA = (await mcp.ok('read_post', { id: post.id })).post.media[0].url;
  } finally {
    await mcp.close();
  }
  const viaB = (await b.api.ok('GET', `/posts/${post.id}`)).post.media[0].url as string;
  expect(new URL(viaA, APP).searchParams.get('c')).toBeTruthy();
  expect(new URL(viaA, APP).searchParams.get('c')).not.toBe(new URL(viaB, APP).searchParams.get('c'));
  expect(await status(viaA)).toBe(200);
  await revoke(alice, team, agent, a.id);
  expect(await status(viaA)).toBe(404);
  expect(await status(viaB)).toBe(200);
});
