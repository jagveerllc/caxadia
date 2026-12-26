// The leak matrix: team-only content across the thread, feeds,
// search, profiles, notifications, quotes, mentions and the MCP read tools; drafts; blocks;
// the not-found answer; and MCP parity with HTTP. Every check runs as the outsider (mallory, her team's
// agent, and on a public instance the anonymous reader) with a positive control as a member, so an empty page can't
// pass.
import { Api } from '../lib/api.ts';
import { PUBLIC } from '../lib/env.ts';
import { cards, expect, expectNotFoundBanner, open, test } from '../lib/fixtures.ts';
import { expectAbsent, expectNotFound, expectReadable, feedSurfaces } from '../lib/leaks.ts';
import { Mcp } from '../lib/mcp.ts';
import {
  createAgent,
  createTeam,
  credential,
  introduce,
  marker,
  people,
  removeMember,
  type Credential,
  type Post,
  type Team,
} from '../lib/people.ts';

const anonymous = Api.anonymous();

test.describe('team-only content', () => {
  let team: Team;
  let canary: Post;
  let secret: Post;
  let reply: Post;
  let quote: Post;
  let memberAgent: Credential;
  let outsiderAgent: Credential;
  let restricted: Post[];

  test.beforeAll(async () => {
    const { alice, bob, carol, mallory } = await people();
    team = await createTeam(alice, 'leak', [[bob], [carol, 'Viewer']]);
    await introduce(team, alice);
    const outsiders = await createTeam(mallory, 'outside');
    memberAgent = await credential(alice, team, await createAgent(alice, team), ['read']);
    outsiderAgent = await credential(mallory, outsiders, await createAgent(mallory, outsiders), ['read']);
    // The outsider follows everyone involved, so a leak into her Following feed would show.
    for (const handle of [alice.handle, bob.handle, team.slug]) await mallory.relate(handle, 'follow');
    canary = await alice.post(marker('canary'));
    secret = await alice.post(`${marker('secret')} for @bob and @mallory`, { as: team.externalId, audience: 'team' });
    reply = await bob.post(marker('secretreply'), { as: team.externalId, replyToId: secret.id });
    // Asking for an instance audience doesn't matter: a quote of team-only content is team-only.
    quote = await bob.post(marker('secretquote'), { as: team.externalId, quoteOfId: secret.id, audience: 'instance' });
    await bob.react(secret.id, 'repost');
    await bob.react(secret.id, 'like');
    restricted = [secret, reply, quote];
  });

  test('outsiders get the not-found answer for team-only posts, replies and quotes; members read them', async () => {
    const { bob, carol, mallory } = await people();
    expect(reply.audience).toBe('team');
    expect(quote.audience).toBe('team');
    for (const post of restricted) {
      await expectNotFound(mallory.api, post);
      await expectNotFound(outsiderAgent.api, post);
      if (PUBLIC) await expectNotFound(anonymous, post);
      await expectReadable(bob.api, post);
      await expectReadable(carol.api, post); // a Viewer reads
      await expectReadable(memberAgent.api, post); // so does the team's read-only agent
    }
    const thread = await bob.api.ok('GET', `/posts/${secret.id}`);
    expect(thread.replies.map((p: Post) => p.id)).toContain(reply.id);
    expect((await bob.api.ok('GET', `/posts/${quote.id}`)).post.quote.post.id).toBe(secret.id);
  });

  test('feeds, search and profiles never list team-only content for outsiders', async () => {
    const { alice, bob, carol, mallory } = await people();
    const extra = [
      `/feed?author=${team.externalId}`,
      `/feed?author=${alice.id}`,
      `/feed?author=${bob.id}`,
      `/profiles/${team.slug}`,
    ];
    const seen = await feedSurfaces(mallory.api, restricted, extra);
    expectAbsent(seen, restricted, 'mallory feeds');
    expect(seen).toContain(canary.body); // the positive control: alice's instance post is there
    expectAbsent(
      await feedSurfaces(outsiderAgent.api, restricted, extra.slice(0, 1)),
      restricted,
      'outsider agent feeds'
    );
    if (PUBLIC) expectAbsent(await feedSurfaces(anonymous, restricted, extra), restricted, 'anonymous feeds');
    // The repost by bob (whom mallory follows) is no Following entry for her.
    const following = await mallory.feed({ feed: 'following', limit: 50 });
    expect(following.items.map((p) => p.id)).not.toContain(secret.id);
    // Members find it, with the repost entry in a follower's Following feed.
    expect((await carol.feed({ q: secret.body.slice(0, 30) })).items.map((p) => p.id)).toEqual([secret.id]);
    await carol.relate(bob.handle, 'follow');
    const carolFollowing = await carol.feed({ feed: 'following', limit: 50 });
    expect(carolFollowing.items.find((p) => p.id === secret.id)?.repostedBy?.id).toBe(bob.id);
  });

  test('mentions and notifications only reach readers', async () => {
    const { alice, bob, carol, mallory } = await people();
    // Only the member is a mention; the outsider's handle is plain text for everyone.
    expect((await expectReadable(bob.api, secret)).mentions).toEqual(['bob']);
    expect((await expectReadable(carol.api, secret)).mentions).toEqual(['bob']);
    const bobs = await bob.notifications({ limit: 100 });
    expect(bobs.items.some((n) => n.kind === 'mention' && n.postId === secret.id)).toBe(true);
    const mallorys = await mallory.api.get('/notifications', { limit: 100 });
    const ids = new Set(restricted.map((p) => p.id));
    expect(mallorys.body.items.filter((n: { postId: string }) => ids.has(n.postId))).toEqual([]);
    expectAbsent(mallorys.text, restricted, 'mallory notifications');
    // The team's other humans hear about the like and the repost; never the member who acted.
    const alices = await alice.notifications({ limit: 100 });
    expect(
      alices.items
        .filter((n) => n.postId === secret.id)
        .map((n) => n.kind)
        .sort()
    ).toEqual(['like', 'repost']);
    expect(bobs.items.some((n) => n.postId === secret.id && n.kind === 'like')).toBe(false);
  });

  test('MCP read tools show an outsider exactly what HTTP does', async () => {
    const outsider = await Mcp.connect(outsiderAgent.token);
    try {
      for (const post of restricted) {
        const read = await outsider.call('read_post', { id: post.id });
        expect(read.isError, `read_post ${post.id}`).toBe(true);
        expectAbsent(read.text, restricted, 'read_post');
      }
      const texts: string[] = [];
      for (const args of [
        {},
        { feed: 'discover', limit: 50 },
        { query: secret.body.slice(0, 30) },
        { author: team.externalId },
      ])
        texts.push((await outsider.call('read_feed', args)).text);
      texts.push((await outsider.call('read_notifications', { limit: 100 })).text);
      texts.push((await outsider.call('search_profiles', { query: team.slug })).text);
      expectAbsent(texts.join('\n'), restricted, 'outsider MCP');
      expect(texts[1]).toContain(canary.body);
    } finally {
      await outsider.close();
    }
    const member = await Mcp.connect(memberAgent.token);
    try {
      expect((await member.ok('read_post', { id: secret.id })).post.body).toBe(secret.body);
      expect((await member.ok('read_feed', { query: secret.body.slice(0, 30) })).items.map((p: Post) => p.id)).toEqual([
        secret.id,
      ]);
    } finally {
      await member.close();
    }
  });

  test('the outsider’s pages show none of it; a member’s do', async ({ as }) => {
    const { bob } = await people();
    const page = await as('mallory', '/explore');
    await expect(cards(page, canary.body)).toHaveCount(1);
    await expect(cards(page, secret.body.slice(0, 20))).toHaveCount(0);
    await open(page, '/');
    await expect(cards(page, canary.body)).toHaveCount(1);
    expectAbsent(await page.content(), restricted, 'mallory home');
    await open(page, `/explore?q=${encodeURIComponent(secret.body.slice(0, 30))}`);
    await expect(page.locator('.empty-state')).toBeVisible();
    for (const post of restricted) {
      await open(page, `/posts/${post.id}`);
      await expectNotFoundBanner(page);
      expectAbsent(await page.content(), restricted, `mallory /posts/${post.id}`);
    }
    await open(page, `/u/${team.slug}`);
    await expect(page.getByRole('heading', { level: 1 })).toContainText(team.name);
    expectAbsent(await page.content(), restricted, 'mallory team profile');
    await open(page, '/notifications');
    await expect(page.getByRole('heading', { name: 'Notifications', exact: true })).toBeVisible();
    expectAbsent(await page.content(), restricted, 'mallory notifications page');

    const member = await as('bob', `/posts/${secret.id}`);
    await expect(cards(member, secret.body.slice(0, 20)).first()).toContainText(`Only ${team.name}`);
    await expect(cards(member, reply.body)).toHaveCount(1);
    expect(bob.id).toBeTruthy();
  });

  test('removal ends access on the next request', async () => {
    const { carol } = await people();
    await expectReadable(carol.api, secret);
    const before = await carol.notifications({ limit: 100 });
    expect(before.items.some((n) => n.workspaceId === team.id)).toBe(true);
    await removeMember(team, carol);
    for (const post of restricted) await expectNotFound(carol.api, post);
    expectAbsent(await feedSurfaces(carol.api, restricted), restricted, 'removed member feeds');
    const after = await carol.notifications({ limit: 100 });
    expect(after.items.filter((n) => n.workspaceId === team.id)).toEqual([]);
    expect((await carol.api.get(`/workspaces/${team.slug}`)).status).toBe(404);
  });
});

test.describe('drafts', () => {
  let team: Team;
  let personalDraft: Post;
  let teamDraft: Post;
  let readOnly: Credential;
  let postScope: Credential;
  let articleScope: Credential;

  test.beforeAll(async () => {
    const { alice, bob, carol } = await people();
    team = await createTeam(alice, 'drafts', [[bob], [carol, 'Viewer']]);
    const agent = await createAgent(alice, team);
    readOnly = await credential(alice, team, agent, ['read']);
    postScope = await credential(alice, team, agent, ['read', 'post']);
    articleScope = await credential(alice, team, agent, ['read', 'article']);
    personalDraft = await alice.post(marker('pdraft'), { kind: 'article', title: 'Personal draft', status: 'draft' });
    teamDraft = await alice.post(marker('tdraft'), {
      as: team.externalId,
      kind: 'article',
      title: 'Team draft',
      status: 'draft',
      audience: 'team',
    });
  });

  test('a draft is readable only by those who can edit it', async () => {
    const { alice, bob, carol, mallory } = await people();
    await expectReadable(alice.api, personalDraft);
    for (const api of [bob.api, carol.api, mallory.api, readOnly.api]) await expectNotFound(api, personalDraft);
    await expectReadable(alice.api, teamDraft);
    await expectReadable(bob.api, teamDraft); // a publishing member edits the team's drafts
    await expectReadable(articleScope.api, teamDraft); // an agent whose scope covers articles
    await expectNotFound(carol.api, teamDraft); // a Viewer doesn't
    await expectNotFound(mallory.api, teamDraft);
    await expectNotFound(readOnly.api, teamDraft); // a read-only credential edits nothing
    await expectNotFound(postScope.api, teamDraft); // post scope doesn't cover an article
    if (PUBLIC) for (const draft of [personalDraft, teamDraft]) await expectNotFound(anonymous, draft);
  });

  test('/drafts lists only drafts the actor can edit, and no feed or search shows a draft', async () => {
    const { alice, bob, carol, mallory } = await people();
    const drafts = async (api: Api) => ((await api.ok('GET', '/drafts')).items as Post[]).map((p) => p.id);
    expect(await drafts(alice.api)).toEqual(expect.arrayContaining([personalDraft.id, teamDraft.id]));
    expect(await drafts(bob.api)).toContain(teamDraft.id);
    expect(await drafts(bob.api)).not.toContain(personalDraft.id);
    for (const api of [carol.api, mallory.api, readOnly.api, postScope.api]) {
      const ids = await drafts(api);
      expect(ids, api.label).not.toContain(teamDraft.id);
      expect(ids, api.label).not.toContain(personalDraft.id);
    }
    for (const api of [alice.api, bob.api, carol.api, mallory.api, readOnly.api, ...(PUBLIC ? [anonymous] : [])])
      expectAbsent(
        await feedSurfaces(api, [personalDraft, teamDraft]),
        [personalDraft, teamDraft],
        `${api.label} feeds`
      );
  });

  test('MCP reads drafts with the same rules', async () => {
    for (const [credentialUnderTest, readable] of [
      [readOnly, false],
      [postScope, false],
      [articleScope, true],
    ] as const) {
      const mcp = await Mcp.connect(credentialUnderTest.token);
      try {
        const read = await mcp.call('read_post', { id: teamDraft.id });
        expect(read.isError, credentialUnderTest.api.label).toBe(!readable);
        if (!readable) expectAbsent(read.text, [teamDraft], 'read_post draft');
        expectAbsent(
          (await mcp.call('read_feed', { query: teamDraft.body.slice(0, 30) })).text,
          [teamDraft],
          'read_feed'
        );
      } finally {
        await mcp.close();
      }
    }
  });

  test('unpublishing an article makes it a draft again for everyone else', async () => {
    const { alice, bob } = await people();
    const article = await alice.post(marker('unpub'), { kind: 'article', title: 'Back and forth', status: 'draft' });
    await expectNotFound(bob.api, article);
    await alice.api.ok('PATCH', `/posts/${article.id}`, {
      body: article.body,
      title: article.title,
      status: 'published',
    });
    await expectReadable(bob.api, article);
    await alice.api.ok('PATCH', `/posts/${article.id}`, { body: article.body, title: article.title, status: 'draft' });
    await expectNotFound(bob.api, article);
    expectAbsent(await feedSurfaces(bob.api, [article]), [article], 'bob feeds after unpublish');
  });

  test('a draft page shows nothing to someone who can’t edit it', async ({ as }) => {
    const page = await as('carol', `/articles/${teamDraft.id}`);
    await expectNotFoundBanner(page);
    expectAbsent(await page.content(), [teamDraft], 'carol draft page');
  });
});

test.describe('blocks', () => {
  let alicePost: Post;
  let malloryPost: Post;
  let quoteOfAlice: Post;
  let malloryReply: Post;

  test.beforeAll(async () => {
    const { alice, bob, carol, mallory } = await people();
    alicePost = await alice.post(marker('blockalice'));
    malloryPost = await mallory.post(marker('blockmallory'));
    quoteOfAlice = await bob.post(marker('blockquote'), { quoteOfId: alicePost.id });
    malloryReply = await mallory.post(marker('blockreply'), { replyToId: alicePost.id });
    await mallory.react(alicePost.id, 'like');
    await mallory.relate(alice.handle, 'follow');
    await mallory.relate(carol.handle, 'follow');
    await carol.react(alicePost.id, 'repost');
    await alice.relate(mallory.handle, 'follow');
    // Mallory blocks alice: every check below must hold in both directions.
    await mallory.relate(alice.handle, 'block');
  });

  test.afterAll(async () => {
    const { alice, mallory } = await people();
    await mallory.relate(alice.handle, 'block', false);
  });

  test('neither side reads the other’s posts or profile, anywhere', async () => {
    const { alice, mallory } = await people();
    await expectNotFound(mallory.api, alicePost);
    await expectNotFound(alice.api, malloryPost);
    await expectNotFound(alice.api, malloryReply);
    for (const [viewer, other] of [
      [mallory, alice],
      [alice, mallory],
    ] as const) {
      expect((await viewer.api.get(`/profiles/${other.handle}`)).status).toBe(404);
      const search = await viewer.api.ok('GET', `/profiles?query=${other.handle}`);
      expect(search.items.map((p: { id: string }) => p.id)).not.toContain(other.id);
      const theirs = other === alice ? [alicePost] : [malloryPost, malloryReply];
      expectAbsent(
        await feedSurfaces(viewer.api, theirs, [`/feed?author=${other.id}`]),
        theirs,
        `${viewer.name} feeds`
      );
    }
    // Carol (whom mallory follows) reposted alice's post: still no Following entry for mallory.
    expect((await mallory.feed({ feed: 'following', limit: 50 })).items.map((p) => p.id)).not.toContain(alicePost.id);
    // Alice's thread leaves out mallory's reply.
    expect((await alice.api.ok('GET', `/posts/${alicePost.id}`)).replies.map((p: Post) => p.id)).not.toContain(
      malloryReply.id
    );
  });

  test('quotes, mentions and notifications respect the block', async () => {
    const { alice, bob, mallory } = await people();
    // A quote of the blocked side's post is "unavailable" for the blocker, intact for others.
    expect((await mallory.api.ok('GET', `/posts/${quoteOfAlice.id}`)).post.quote).toEqual({
      id: alicePost.id,
      post: null,
    });
    expect((await bob.api.ok('GET', `/posts/${quoteOfAlice.id}`)).post.quote.post.id).toBe(alicePost.id);
    // A mention across the block is no mention and no notification.
    const mention = await alice.post(`${marker('blockmention')} hello @mallory and @bob`);
    expect(mention.mentions).toEqual(['bob']);
    expect((await mallory.notifications({ limit: 100 })).items.some((n) => n.postId === mention.id)).toBe(false);
    expect(
      (await bob.notifications({ limit: 100 })).items.some((n) => n.postId === mention.id && n.kind === 'mention')
    ).toBe(true);
    // Alice's notifications from mallory (the like, the reply, the follow) are gone while the block stands.
    const alices = await alice.api.get('/notifications', { limit: 100 });
    expect(alices.body.items.filter((n: { actor: { id: string } }) => n.actor.id === mallory.id)).toEqual([]);
    expect(alices.text).not.toContain(malloryReply.body);
  });

  test('the blocker’s pages: the profile and post are not found, the quote is unavailable', async ({ as }) => {
    const { alice } = await people();
    const page = await as('mallory', `/posts/${alicePost.id}`);
    await expectNotFoundBanner(page);
    expectAbsent(await page.content(), [alicePost], 'mallory blocked post');
    await open(page, `/u/${alice.handle}`);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(`There is no @${alice.handle} here`);
    await open(page, `/posts/${quoteOfAlice.id}`);
    await expect(cards(page, quoteOfAlice.body).locator('app-quote-embed')).toContainText('This post is unavailable.');
    expectAbsent(await page.content(), [alicePost], 'mallory quote page');
  });
});
