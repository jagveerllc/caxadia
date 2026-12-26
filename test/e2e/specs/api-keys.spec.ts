// A person's own API key (caxk_) through the official TypeScript MCP SDK, the drafts-only scope for keys and agent
// credentials, and what /mcp answers without a valid credential.
import { expect, test } from '../lib/fixtures.ts';
import { Mcp } from '../lib/mcp.ts';
import {
  apiKey,
  createAgent,
  createTeam,
  credential,
  idempotencyKey,
  marker,
  people,
  type Post,
} from '../lib/people.ts';

const HUMAN_ONLY = 'Only a person can do this. Sign in to the app.';

test.describe('API keys', () => {
  test('the TypeScript MCP SDK works with a drafts token as its person, until it is revoked', async () => {
    const { alice } = await people();
    const token = await apiKey(alice, ['drafts']);
    expect(token.token).toMatch(/^caxk_[\w-]{43}$/);
    const mcp = await Mcp.connect(token.token);
    try {
      const { tools } = await mcp.client.listTools();
      expect(tools.map((t) => t.name)).toContain('create_post');
      expect(tools.find((t) => t.name === 'create_post')?.description).toMatch(/drafts scope/);
      // It is alice.
      const me = await mcp.ok('get_me');
      expect(me.profile.id).toBe(alice.id);

      // A draft article is fine; publishing it, a published article, a short post or a reaction is refused.
      const body = marker('tokendraft');
      const draft: Post = await mcp.ok('create_post', {
        authorId: alice.id,
        body,
        title: 'Drafted by my client',
        kind: 'article',
        status: 'draft',
        idempotencyKey: idempotencyKey(),
      });
      expect(draft.status).toBe('draft');
      const publish = await mcp.call('update_post', {
        id: draft.id,
        body,
        title: 'Drafted by my client',
        status: 'published',
      });
      expect(publish.isError).toBe(true);
      expect(publish.text).toContain('drafts scope');
      for (const [name, args] of [
        [
          'create_post',
          { authorId: alice.id, body: 'live', title: 'Live', kind: 'article', idempotencyKey: idempotencyKey() },
        ],
        ['create_post', { authorId: alice.id, body: 'short', idempotencyKey: idempotencyKey() }],
        ['set_reaction', { postId: draft.id, kind: 'like', enabled: true }],
      ] as const)
        expect((await mcp.call(name, args)).isError, name).toBe(true);
      // alice publishes it herself, in the app's API.
      expect(
        (
          await alice.api.ok('PATCH', `/posts/${draft.id}`, {
            body,
            title: 'Drafted by my client',
            status: 'published',
          })
        ).status
      ).toBe('published');

      // Human-only operations refuse the token outright.
      for (const [method, path, payload] of [
        ['POST', token.path, { name: 'minted', scopes: ['read'], expiresInDays: 1 }],
        ['GET', '/me/exports', undefined],
      ] as const) {
        const res = await token.api.request(method, path, payload);
        expect(res.status, `${method} ${path}`).toBe(403);
        expect(res.body.detail, `${method} ${path}`).toBe(HUMAN_ONLY);
      }
      expect((await token.api.get('/chat/config')).status).toBe(403);

      // Revoked: the next request through MCP or HTTP is refused, and a new connection too.
      await alice.api.ok('DELETE', `${token.path}/${token.id}`, undefined, 204);
      await expect(mcp.client.listTools()).rejects.toThrow();
      await expect(Mcp.connect(token.token)).rejects.toThrow();
      expect((await token.api.get('/me')).status).toBe(401);
      const { items } = await alice.api.ok('GET', token.path);
      expect(items.map((key: { id: string }) => key.id)).not.toContain(token.id);
    } finally {
      await mcp.close().catch(() => undefined);
    }
  });

  test('the drafts scope never publishes, for a token or an agent credential', async () => {
    const { alice, bob } = await people();
    const team = await createTeam(alice, 'drafts');
    const agent = await createAgent(alice, team);
    const agentDrafts = await credential(alice, team, agent, ['read', 'drafts']);
    const tokenDrafts = await apiKey(alice, ['drafts']);
    const bobs = await bob.post(marker('draftsbob'));
    for (const [who, api, authorId] of [
      ['token', tokenDrafts.api, alice.id],
      ['agent', agentDrafts.api, team.externalId],
    ] as const) {
      const body = marker(`drafts${who}`);
      const draft = await api.ok(
        'POST',
        '/posts',
        { authorId, body, title: 'Notes', kind: 'article', status: 'draft' },
        201
      );
      expect(
        (await api.patch(`/posts/${draft.id}`, { body: `${body} v2`, title: 'Notes', status: 'draft' })).status,
        who
      ).toBe(200);
      expect((await api.patch(`/posts/${draft.id}`, { body, title: 'Notes', status: 'published' })).status, who).toBe(
        403
      );
      expect((await api.post('/posts', { authorId, body, title: 'Live', kind: 'article' })).status, who).toBe(403);
      expect((await api.post('/posts', { authorId, body: 'short' })).status, who).toBe(403);
      expect((await api.put(`/posts/${bobs.id}/like`)).status, who).toBe(403);
      expect((await api.put(`/profiles/${bob.handle}/follow`)).status, who).toBe(403);
      expect(
        (await api.ok('GET', '/drafts')).items.map((p: Post) => p.id),
        who
      ).toContain(draft.id);
      // Still a draft, as the edit left it; a human publishes it.
      const stored = await alice.api.ok('GET', `/posts/${draft.id}`);
      expect([stored.post.status, stored.post.body], who).toEqual(['draft', `${body} v2`]);
      expect(
        (await alice.api.ok('PATCH', `/posts/${draft.id}`, { body, title: 'Notes', status: 'published' })).status
      ).toBe('published');
      // Published, it is out of the drafts scope's reach.
      expect((await api.patch(`/posts/${draft.id}`, { body: 'rewritten', title: 'Notes' })).status, who).toBe(403);
      expect((await api.delete(`/posts/${draft.id}`)).status, who).toBe(403);
    }
  });
});
