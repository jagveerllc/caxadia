// Teams from Accounts, agents and their credentials, and chat without a provider; plus two people posting through the
// app.
import { Api } from '../lib/api.ts';
import { cards, expect, open, test } from '../lib/fixtures.ts';
import { expectNotFound, expectReadable } from '../lib/leaks.ts';
import { createAgent, createTeam, credential, marker, people, revoke, setMember, type Post } from '../lib/people.ts';

test('two people in the app: publish team-only as the team', async ({ as }) => {
  const { alice, carol } = await people();
  const team = await createTeam(alice, 'app', [[carol]]);
  const canary = await alice.post(marker('appcanary'));

  const owner = await as('alice', `/w/${team.slug}`);
  const member = await as('carol');
  const body = marker('appteam');
  await owner.getByPlaceholder('What’s on your mind?').fill(body);
  await owner.locator('.composer-settings summary').click();
  await owner.selectOption('#post-audience', { label: `Only ${team.name}` });
  await owner.getByRole('button', { name: 'Post', exact: true }).click();
  await expect(cards(owner, body)).toContainText(`Only ${team.name}`);
  const posted = (await alice.feed({ q: body })).items[0] as Post;
  expect(posted.author.id).toBe(team.externalId);
  expect(posted.audience).toBe('team');

  await open(member, '/explore');
  await expect(cards(member, body)).toContainText(`Only ${team.name}`);
  const outsider = await as('mallory', '/explore');
  await expect(cards(outsider, canary.body)).toHaveCount(1);
  await expect(cards(outsider, body)).toHaveCount(0);
});

test('a team talks under its people’s own names, and its Viewers join in once it lets them', async ({ as }) => {
  const { alice, bob, carol, mallory } = await people();
  const team = await createTeam(alice, 'talk', [[bob], [carol, 'Viewer']]);
  const [question, answer, aside] = [marker('question'), marker('answer'), marker('aside')];

  const owner = await as('alice', `/w/${team.slug}/conversations`);
  await expect(owner.getByLabel('Post as').locator('option:checked')).toContainText(`@${alice.handle}`);
  await owner.getByLabel('Your post', { exact: true }).fill(question);
  await owner.getByRole('button', { name: 'Post', exact: true }).click();
  await expect(cards(owner, question)).toContainText(`@${alice.handle}`);
  const asked = (await alice.feed({ team: team.id })).items[0]!;
  expect(asked).toMatchObject({ body: question, audience: 'team', workspaceId: team.id });
  expect(asked.author.id).toBe(alice.id);
  await expectNotFound(mallory.api, asked);
  expect((await mallory.api.get('/feed', { team: team.id })).status).toBe(404);

  // It is on a member's Home, without following anyone, and they answer as themselves.
  const member = await as('bob');
  await expect(cards(member, question)).toBeVisible();
  await open(member, `/posts/${asked.id}`);
  await member.getByLabel('Your reply', { exact: true }).fill(answer);
  await member.getByRole('button', { name: 'Reply', exact: true }).click();
  await expect(cards(member, answer)).toContainText(`@${bob.handle}`);
  await open(owner, '/notifications');
  await expect(owner.getByRole('listitem').filter({ hasText: answer })).toContainText('replied to your post.');

  // A Viewer reads it and is told why there is no box, until an Owner opens replies to them.
  const viewer = await as('carol', `/posts/${asked.id}`);
  await expect(viewer.locator('.composer-refusal')).toContainText(`You’re a Viewer in ${team.name}`);
  expect((await carol.tryPost(aside, { replyToId: asked.id })).status).toBe(403);
  await open(owner, `/w/${team.slug}/settings/conversations`);
  await owner.getByLabel('Viewers can reply').check();
  await expect
    .poll(async () => (await carol.load()).workspaces.find((w) => w.id === team.id)?.viewersCanReply)
    .toBe(true);
  await open(viewer, `/posts/${asked.id}`);
  await viewer.getByLabel('Your reply', { exact: true }).fill(aside);
  await viewer.getByRole('button', { name: 'Reply', exact: true }).click();
  await expect(cards(viewer, aside)).toContainText(`@${carol.handle}`);

  // Whoever wrote in the conversation hears of it; the team's Owner can take it down.
  const told = await bob.notifications({ limit: 50, kind: 'conversation' });
  expect(told.items.map((n) => [n.actor.id, n.workspaceId])).toContainEqual([carol.id, team.id]);
  await open(owner, `/posts/${asked.id}`);
  const theirs = cards(owner, aside);
  await theirs.getByLabel('Post actions').click();
  await theirs.getByRole('button', { name: 'Delete post' }).click();
  await theirs.getByRole('button', { name: 'Delete', exact: true }).click();
  await expect(cards(owner, aside)).toHaveCount(0);
  await expect(cards(owner, answer)).toHaveCount(1);
});

test('an Owner connects the team to a channel, sees what a post there came to, and disconnects it', async ({ as }) => {
  const { alice, bob } = await people();
  const team = await createTeam(alice, 'channel', [[bob]]);
  const owner = await as('alice', `/w/${team.slug}/settings/channel`);
  const card = owner.getByTestId('channel-card');
  await card.getByLabel('Where to post').selectOption('signed');
  await card.getByTestId('channel-address').fill('http://127.0.0.1/hook');
  await card.getByTestId('channel-save').click();
  await expect(card.getByTestId('channel-refused')).toBeVisible();
  // The web app answers there, but takes no posts.
  await card.getByTestId('channel-address').fill('http://frontend:8080/hook');
  await card.getByTestId('channel-event-post.reply').uncheck();
  await card.getByTestId('channel-save').click();
  await expect(card.getByTestId('channel-last-posted')).toBeVisible();
  await card.getByTestId('channel-test').click();
  await expect(card.getByTestId('channel-last-error')).toContainText('405');

  const path = `/workspaces/${team.slug}/channel`;
  const saved = await alice.api.ok('GET', path);
  expect(saved).toMatchObject({
    format: 'signed',
    events: ['post.mention', 'post.waiting'],
    enabled: true,
  });
  expect(saved.addressHint).not.toContain('/hook');
  expect((await bob.api.get(path)).status).toBe(403);
  const member = await as('bob', `/w/${team.slug}/settings/channel`);
  await expect(member).toHaveURL(`/w/${team.slug}/settings`);
  await expect(member.getByTestId('workspace-details')).toBeVisible();
  await expect(member.getByTestId('settings-nav').getByRole('link', { name: 'Channel' })).toHaveCount(0);

  await card.getByTestId('channel-remove').click();
  await owner.getByRole('alertdialog').getByRole('button', { name: 'Disconnect' }).click();
  await expect(card.getByTestId('channel-remove')).toHaveCount(0);
  expect((await alice.api.get(path)).status).toBe(204);
});

test('a Viewer reads the team and publishes nothing; a new role holds from the next token', async () => {
  const { alice, bob, mallory } = await people();
  const team = await createTeam(alice, 'viewers', [[bob, 'Viewer']]);
  const teamOnly = await alice.post(marker('viewer'), { as: team.externalId, audience: 'team' });
  const detail = await bob.api.ok('GET', `/workspaces/${team.slug}`);
  expect(detail.members.map((m: { profile: { id: string } }) => m.profile.id).sort()).toEqual(
    [alice.id, bob.id].sort()
  );
  await expectReadable(bob.api, teamOnly);
  expect((await bob.tryPost('Viewer must not publish', { as: team.externalId })).status).toBe(403);
  await expectNotFound(mallory.api, teamOnly);
  await setMember(team, bob, 'Member');
  expect((await bob.tryPost(marker('nowmember'), { as: team.externalId })).status).toBe(201);
});

test('agent credentials act within their scope, are shown once, and stop on revocation or lost membership', async () => {
  const { alice, bob, mallory } = await people();
  const team = await createTeam(alice, 'agents', [[bob]]);
  const agent = await createAgent(alice, team);
  const base = `/workspaces/${team.slug}/agents/${agent.id}/credentials`;
  // Only managers issue credentials; scopes must include read.
  expect((await bob.api.post(base, { name: 'x', scopes: ['read'] })).status).toBe(403);
  expect((await mallory.api.post(base, { name: 'x', scopes: ['read'] })).status).toBe(404);
  expect((await alice.api.post(base, { name: 'x', scopes: ['post'] })).status).toBe(400);
  const writer = await credential(alice, team, agent, ['read', 'post']);
  expect(writer.token).toMatch(/^cax_/);
  const listed = await alice.api.ok('GET', base);
  expect(JSON.stringify(listed)).not.toContain(writer.token);
  expect(listed.items.map((c: { id: string }) => c.id)).toContain(writer.id);

  // Within scope: publish as itself; never as a human; an article needs the article scope.
  const post = await writer.api.ok('POST', '/posts', { authorId: agent.id, body: marker('agentpost') }, 201);
  expect(post.author.kind).toBe('agent');
  expect((await writer.api.post('/posts', { authorId: alice.id, body: 'as alice' })).status).toBe(403);
  expect(
    (
      await writer.api.post('/posts', {
        authorId: agent.id,
        kind: 'article',
        title: 'No',
        body: 'article',
        status: 'draft',
      })
    ).status
  ).toBe(403);
  // Human-only operations are refused.
  for (const [method, path, body] of [
    ['POST', `/workspaces/${team.slug}/agents`, { handle: 'agent-child', name: 'Child' }],
    ['POST', base, { name: 'self-issued', scopes: ['read'] }],
    ['GET', '/me/exports', undefined],
    ['POST', '/chat', { workspaceId: team.id, message: 'hi' }],
  ] as const)
    expect((await writer.api.request(method, path, body)).status, `${method} ${path}`).toBe(403);
  // Agents are never Owners or Admins.
  for (const role of ['Owner', 'Admin'])
    expect((await alice.api.patch(`/workspaces/${team.slug}/agents/${agent.id}`, { role })).status, role).toBe(400);

  // Revocation ends a credential on the next request.
  await revoke(alice, team, agent, writer.id);
  expect((await writer.api.get('/me')).status).toBe(401);
  // Downgrading the agent to Viewer revokes its credentials; removing it does too.
  const second = await credential(alice, team, agent, ['read', 'post']);
  await alice.api.ok('PATCH', `/workspaces/${team.slug}/agents/${agent.id}`, { role: 'Viewer' });
  expect((await second.api.get('/me')).status).toBe(401);
  expect((await alice.api.post(base, { name: 'x', scopes: ['read', 'post'] })).status).toBe(403); // a Viewer reads only
  const third = await credential(alice, team, agent, ['read']);
  expect((await third.api.get('/me')).status).toBe(200);
  await alice.api.ok('DELETE', `/workspaces/${team.slug}/agents/${agent.id}`, undefined, 204);
  expect((await third.api.get('/me')).status).toBe(401);
});

test('chat is off without a provider, and never for agents', async () => {
  const { alice } = await people();
  const config = await alice.api.ok('GET', '/chat/config');
  // No provider, endpoint, project or key.
  expect(config).toEqual({ enabled: false, unavailableReason: null, marketplace: null });
  const personal = alice.workspaces.find((w) => w.kind === 'Personal')!;
  expect(await alice.api.ok('GET', `/chat/config?workspaceId=${personal.id}`)).toEqual(config);
  const res = await alice.api.post('/chat', {
    workspaceId: personal.id,
    message: 'Hello',
  });
  expect(res.status).toBe(503);
  expect(res.text).not.toMatch(/apikey|api_key|baseurl/i);
  expect((await Api.anonymous().post('/chat', { workspaceId: personal.id, message: 'hi' })).status).toBe(401);
});

test('a team is not found for outsiders', async () => {
  const { alice, bob, mallory } = await people();
  const team = await createTeam(alice, 'detail', [[bob]]);
  const missing = await mallory.api.get('/workspaces/no_such_team_x');
  const res = await mallory.api.get(`/workspaces/${team.slug}`);
  expect(res.status).toBe(404);
  expect(res.body.title).toBe(missing.body.title);
  expect((await mallory.api.ok('GET', '/workspaces')).map((w: { id: string }) => w.id)).not.toContain(team.id);
});
