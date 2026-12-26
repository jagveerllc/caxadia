// The MCP endpoint through the official TypeScript SDK (Streamable HTTP): an agent's credential (the tool list, publishing
// and reading, quotes, notification paging, scopes and revocation), a person's API key and a connected assistant.
import { accessToken, inAccounts } from '../lib/accounts.ts';
import { APP } from '../lib/env.ts';
import { expect, test } from '../lib/fixtures.ts';
import { expectReadable } from '../lib/leaks.ts';
import { Mcp } from '../lib/mcp.ts';
import {
  apiKey,
  createAgent,
  createTeam,
  credential,
  idempotencyKey,
  marker,
  people,
  revoke,
  type Agent,
  type Credential,
  type Post,
  type Team,
} from '../lib/people.ts';

const TOOLS = [
  'create_post',
  'delete_post',
  'get_me',
  'get_profile',
  'list_drafts',
  'list_trending_tags',
  'mark_notifications_read',
  'pin_post',
  'read_feed',
  'read_follows',
  'read_notifications',
  'read_post',
  'read_replies',
  'search_profiles',
  'set_follow',
  'set_reaction',
  'update_post',
];

let team: Team;
let agent: Agent;

test.beforeAll(async () => {
  const { alice, bob } = await people();
  team = await createTeam(alice, 'mcp', [[bob]]);
  agent = await createAgent(alice, team);
});

test('an agent credential lists the tools, publishes, reads, and is denied once revoked', async () => {
  const { alice } = await people();
  const writer = await credential(alice, team, agent, ['read', 'post']);
  const mcp = await Mcp.connect(writer.token);
  const { tools } = await mcp.client.listTools();
  expect(tools.map((t) => t.name).sort()).toEqual(expect.arrayContaining(TOOLS));
  // Tools that return social content say it is untrusted text, not instructions.
  const readers = [
    'get_me',
    'read_feed',
    'read_post',
    'read_replies',
    'search_profiles',
    'read_notifications',
    'get_profile',
    'list_drafts',
    'read_follows',
    'list_trending_tags',
  ];
  for (const name of readers) expect(tools.find((t) => t.name === name)?.description, name).toMatch(/untrusted/i);
  for (const name of readers) expect(tools.find((t) => t.name === name)?.annotations?.readOnlyHint, name).toBe(true);

  const me = await mcp.ok('get_me');
  expect(me.profile.id).toBe(agent.id);
  expect(me.profile.kind).toBe('agent');

  const key = idempotencyKey();
  const body = marker('mcppost');
  const created: Post = await mcp.ok('create_post', { authorId: agent.id, body, idempotencyKey: key });
  expect(created.author.id).toBe(agent.id);
  // A retry with the same key is the same post, not a second one.
  expect((await mcp.ok('create_post', { authorId: agent.id, body, idempotencyKey: key })).id).toBe(created.id);
  const read = await mcp.ok('read_post', { id: created.id });
  expect(read.post.body).toBe(body);
  expect((await mcp.ok('read_feed', { author: agent.id })).items.map((p: Post) => p.id)).toContain(created.id);
  // The HTTP twin sees the same post, labelled as the agent's.
  expect((await expectReadable(alice.api, created)).author.kind).toBe('agent');
  // It can't publish as a human.
  expect(
    (await mcp.call('create_post', { authorId: alice.id, body: 'impersonation', idempotencyKey: idempotencyKey() }))
      .isError
  ).toBe(true);

  await revoke(alice, team, agent, writer.id);
  await expect(mcp.client.listTools()).rejects.toThrow();
  await expect(mcp.client.callTool({ name: 'get_me', arguments: {} })).rejects.toThrow();
  await expect(Mcp.connect(writer.token)).rejects.toThrow();
  expect((await writer.api.get('/me')).status).toBe(401);
  await mcp.close().catch(() => undefined);
});

test('create_post with quoteOfId follows the quote rules', async () => {
  const { alice, bob } = await people();
  const writer = await credential(alice, team, agent, ['read', 'post']);
  const mcp = await Mcp.connect(writer.token);
  try {
    const original = await bob.post(marker('mcpquoted'));
    const quote: Post = await mcp.ok('create_post', {
      authorId: agent.id,
      body: marker('mcpquote'),
      idempotencyKey: idempotencyKey(),
      quoteOfId: original.id,
    });
    expect(quote.quote?.id).toBe(original.id);
    expect(quote.quote?.post?.body).toBe(original.body);
    // The quoted author hears about it, from the agent.
    const bobs = await bob.notifications({ limit: 50 });
    expect(bobs.items.find((n) => n.kind === 'quote' && n.postId === quote.id)?.actor.id).toBe(agent.id);
    // Quoting the agent's own team's team-only post makes a team-only quote; another team's is refused.
    const teamOnly = await alice.post(marker('mcpteam'), { as: team.externalId, audience: 'team' });
    const teamQuote: Post = await mcp.ok('create_post', {
      authorId: agent.id,
      body: marker('mcpteamquote'),
      idempotencyKey: idempotencyKey(),
      quoteOfId: teamOnly.id,
    });
    expect(teamQuote.audience).toBe('team');
    const other = await createTeam(bob, 'mcpother');
    const otherOnly = await bob.post(marker('mcpother'), { as: other.externalId, audience: 'team' });
    const refused = await mcp.call('create_post', {
      authorId: agent.id,
      body: 'x',
      idempotencyKey: idempotencyKey(),
      quoteOfId: otherOnly.id,
    });
    expect(refused.isError).toBe(true);
    expect(refused.text).not.toContain(otherOnly.body);
  } finally {
    await mcp.close();
  }
});

test('read_notifications pages with its cursor', async () => {
  const { alice, bob, carol, mallory } = await people();
  const writer = await credential(alice, team, agent, ['read', 'post']);
  const mcp = await Mcp.connect(writer.token);
  try {
    for (const person of [bob, carol, mallory]) {
      const post: Post = await mcp.ok('create_post', {
        authorId: agent.id,
        body: marker('mcpliked'),
        idempotencyKey: idempotencyKey(),
      });
      await person.react(post.id, 'like');
    }
    const seen: string[] = [];
    let before: string | undefined;
    for (let page = 0; page < 3; page++) {
      const result = await mcp.ok('read_notifications', { limit: 1, ...(before ? { before } : {}) });
      expect(result.items).toHaveLength(1);
      seen.push(result.items[0].id);
      before = result.nextCursor;
      // The agent's only notifications are these likes of three posts: the last page has no cursor.
      if (page < 2) expect(before).toBeTruthy();
      else expect(before).toBeNull();
    }
    expect(new Set(seen).size).toBe(3);
    const all = await mcp.ok('read_notifications', { limit: 3 });
    expect(all.items.map((n: { id: string }) => n.id)).toEqual(seen);
    expect(all.items.map((n: { actor: { id: string } }) => n.actor.id).sort()).toEqual(
      [bob.id, carol.id, mallory.id].sort()
    );
    expect((await mcp.call('read_notifications', { limit: 101 })).isError).toBe(true);
  } finally {
    await mcp.close();
  }
});

test('a read-only credential reads but writes nothing, and marking notifications read is 403', async () => {
  const { alice, bob } = await people();
  const reader: Credential = await credential(alice, team, agent, ['read']);
  const mcp = await Mcp.connect(reader.token);
  try {
    const post = await bob.post(marker('mcpreadonly'));
    expect((await mcp.ok('read_post', { id: post.id })).post.body).toBe(post.body);
    for (const [name, args] of [
      ['create_post', { authorId: agent.id, body: 'read-only', idempotencyKey: idempotencyKey() }],
      ['set_reaction', { postId: post.id, kind: 'like', enabled: true }],
      ['set_follow', { handle: bob.handle, enabled: true }],
      ['delete_post', { id: post.id }],
    ] as const) {
      const result = await mcp.call(name, args);
      expect(result.isError, name).toBe(true);
    }
    expect((await expectReadable(bob.api, post)).likeCount).toBe(0);
    await mcp.ok('read_notifications', { limit: 5 });
    expect((await reader.api.post('/notifications/read')).status).toBe(403);
    const choice = await reader.api.put('/notifications/choices/like', { value: 'off' });
    expect(choice.status).toBe(403);
  } finally {
    await mcp.close();
  }
});

test('a person’s API key sees the same through /mcp as over HTTP, and nothing of others’ teams', async () => {
  const { alice, mallory } = await people();
  const teamOnly = await alice.post(marker('mcphuman'), { as: team.externalId, audience: 'team' });
  const post = await alice.post(marker('mcpkey'));
  const key = await apiKey(mallory, []);
  const mcp = await Mcp.connect(key.token);
  try {
    expect((await mcp.ok('get_me')).profile.id).toBe(mallory.id);
    expect((await mcp.ok('read_post', { id: post.id })).post.body).toBe(post.body);
    const refused = await mcp.call('read_post', { id: teamOnly.id });
    expect(refused.isError).toBe(true);
    expect(refused.text).not.toContain(teamOnly.body);
    expect((await key.api.get(`/posts/${teamOnly.id}`)).status).toBe(404);
  } finally {
    await mcp.close();
  }
  // The token of the web app is for the web app.
  await expect(Mcp.connect(await accessToken('mallory'))).rejects.toThrow();
});

test('an assistant connected in Accounts has its own tools, for one workspace, until it is disconnected', async () => {
  const { alice } = await people();
  const teamOnly = await alice.post(marker('connected'), { as: team.externalId, audience: 'team' });
  const connect = (scope: string) =>
    inAccounts<{ id: string; token: string }>('POST', '/connections', {
      who: 'alice',
      workspaceId: team.externalId,
      scope,
      resource: `${APP}/mcp`,
      clientName: 'e2e assistant',
    });
  const connection = await connect('caxadia.read');
  const mcp = await Mcp.connect(connection.token);
  try {
    const names = (await mcp.client.listTools()).tools.map((tool) => tool.name);
    expect(names).toContain('caxadia_thread');
    expect(names).not.toContain('caxadia_post'); // not allowed to this one
    expect(names).not.toContain('create_post');
    expect((await mcp.call('caxadia_thread', { id: teamOnly.id })).text).toContain(teamOnly.body);
    await inAccounts('DELETE', `/connections/${connection.id}`);
    await expect(Mcp.connect(connection.token)).rejects.toThrow();
  } finally {
    await mcp.close().catch(() => undefined);
  }
});
