// A team looks after its agents: what they did and with which key, what a person has to publish, and Pause.
import { Api } from '../lib/api.ts';
import { PUBLIC } from '../lib/env.ts';
import { expect, open, test } from '../lib/fixtures.ts';
import { type Agent, createAgent, createTeam, credential, marker, people, suffix } from '../lib/people.ts';
import type { Page } from '@playwright/test';

async function choose(page: Page, agent: Agent, action: string): Promise<void> {
  const row = page.getByTestId(`member-${agent.handle}`);
  await row.getByLabel(`Actions for ${agent.name}`).click();
  await row.getByRole('link', { name: action }).click();
}

test('a team’s Owners see what its agents did and with which key; no one else does', async ({ as }) => {
  const { alice, bob, mallory } = await people();
  const team = await createTeam(alice, 'activity', [[bob]]);
  const agent = await createAgent(alice, team);
  const key = await credential(alice, team, agent, ['read', 'post']);
  const body = marker('agentwrote');
  const posted = await key.api.ok('POST', '/posts', { authorId: agent.id, body }, 201);

  const path = `/workspaces/${team.slug}/activity`;
  const page = await alice.api.ok('GET', `${path}?actors=agents`);
  const entry = page.items[0];
  expect(entry.action).toBe('post.create');
  expect(entry.actor.handle).toBe(agent.handle);
  expect(entry.credential).toEqual({ id: key.id, kind: 'agent', name: 'e2e read+post' });
  expect(entry.target.post).toMatchObject({ id: posted.id, excerpt: body });
  expect(
    (await alice.api.ok('GET', `${path}?credential=${key.id}`)).items.map((i: { action: string }) => i.action)
  ).toEqual(['post.create']);

  // A Member, an outsider and the agent itself read none of it.
  expect((await bob.api.get(path)).status).toBe(403);
  expect((await mallory.api.get(path)).status).toBe(404);
  expect((await key.api.get(path)).status).toBe(403);

  // The Activity tab shows it in words, and filters to everything one key did.
  const owner = await as('alice', `/w/${team.slug}/members`);
  await owner.getByTestId('team-activity-tab').click();
  await expect(owner).toHaveURL(new RegExp(`/w/${team.slug}/activity$`));
  const first = owner.getByTestId('activity-entry').first();
  await expect(first).toContainText(`published “${body}”`);
  await expect(first).toContainText('with the API key “e2e read+post”');
  await owner.getByTestId('activity-who').selectOption('agents');
  await expect(owner).toHaveURL(/actors=agents/);
  await expect(owner.getByTestId('activity-entry')).toHaveCount(1);

  await first.getByTestId('activity-by-credential').click();
  await expect(owner).toHaveURL(new RegExp(`credential=${key.id}`));
  await expect(owner.getByTestId('activity-entry')).toHaveCount(1);

  // A member who doesn't manage the team gets no tab and an explanation.
  const member = await as('bob', `/w/${team.slug}/activity`);
  await expect(member.getByText('Only the team’s Owners and Admins see its activity.')).toBeVisible();
  await expect(member.getByTestId('team-activity-tab')).toHaveCount(0);
});

test('an agent’s keys: the old one works until its replacement is there', async ({ as }) => {
  const { alice } = await people();
  const team = await createTeam(alice, 'keys');
  const agent = await createAgent(alice, team);
  const old = await credential(alice, team, agent, ['read', 'post']);
  expect((await old.api.get('/workspaces')).status).toBe(200);

  const page = await as('alice', `/w/${team.slug}/members`);
  await choose(page, agent, 'API keys');
  await expect(page).toHaveURL(new RegExp(`/w/${team.slug}/members/${agent.id}/keys$`));
  const row = page.getByTestId('api-key-row').filter({ hasText: 'e2e read+post' });
  await expect(row).toContainText('Last used');
  await row.getByTestId('replace-api-key').click();
  await page.getByTestId('create-api-key').click();
  const secret = await page.getByTestId('api-key-value').inputValue();
  expect(secret).toMatch(/^cax_[\w-]{43}$/);
  const fresh = new Api('agent (replaced key)', { bearer: secret });
  expect((await fresh.get('/workspaces')).status).toBe(200);
  expect((await old.api.get('/workspaces')).status).toBe(200);

  await page.getByTestId('done-api-key').click();
  await page.getByTestId('confirm').click();
  await expect(page.getByText('API key revoked.')).toBeVisible();
  expect((await old.api.get('/workspaces')).status).toBe(401);
  expect((await fresh.get('/workspaces')).status).toBe(200);
  await page.getByRole('link', { name: `Settings of ${agent.name}` }).click();
  await expect(page).toHaveURL(new RegExp(`/w/${team.slug}/members/${agent.id}$`));
});

test('a person publishes what an agent writes, or says why not', async ({ as }) => {
  const { alice, bob } = await people();
  const team = await createTeam(alice, 'approve', [[bob]]);
  const agent = await createAgent(alice, team);
  const { api } = await credential(alice, team, agent, ['read', 'post']);

  // Bob answers for it from now on, and everything it writes waits.
  const owner = await as('alice', `/w/${team.slug}/members`);
  await choose(owner, agent, 'Settings');
  await owner.getByLabel('Who answers for it').selectOption({ label: `${bob.displayName} @${bob.handle}` });
  await owner.getByLabel('What a person has to publish').selectOption('Everything');
  await owner.getByRole('button', { name: 'Save' }).click();
  await expect
    .poll(async () => {
      const { members } = await alice.api.ok('GET', `/workspaces/${team.slug}`);
      return members.find((m: { profile: Agent }) => m.profile.id === agent.id).agent;
    })
    .toMatchObject({ approval: 'always', responsibleId: bob.id });

  const write = (body: string) => api.ok('POST', '/posts', { authorId: agent.id, body }, 201);
  const [good, bad] = [marker('goodidea'), marker('badidea')];
  const waiting = await write(good);
  expect(waiting.status).toBe('waiting');
  const other = await write(bad);
  expect((await alice.api.ok('GET', `/feed?feed=discover&q=${good}`)).items).toEqual([]);

  const page = await as('bob', '/notifications');
  await page
    .getByRole('link', { name: new RegExp(agent.name) })
    .first()
    .click();
  await expect(page).toHaveURL(new RegExp(`/w/${team.slug}/approvals$`));
  const card = (body: string) => page.locator('app-waiting-post').filter({ hasText: body });
  await card(good).getByRole('button', { name: 'Publish' }).click();
  await expect(card(good)).toHaveCount(0);
  await card(bad).getByRole('button', { name: 'Decline…' }).click();
  await card(bad).getByLabel('Why not?').fill('Not about our work');
  await card(bad).getByRole('button', { name: 'Decline', exact: true }).click();
  await expect(page.getByText('Nothing waits for you')).toBeVisible();

  // Readers see that a person checked it, and the agent hears about both.
  await open(page, `/posts/${waiting.id}`);
  await expect(page.getByText('Checked by a person')).toBeVisible();
  expect((await api.ok('GET', `/posts/${other.id}`)).post).toMatchObject({
    status: 'declined',
    declineReason: 'Not about our work',
  });
  const heard = await api.ok('GET', '/notifications?kinds=approved,declined');
  expect(heard.items.map((n: { kind: string }) => n.kind).sort()).toEqual(['approved', 'declined']);
});

test('whoever answers for an agent can pause it', async ({ as }) => {
  const { alice, bob } = await people();
  const team = await createTeam(alice, 'pause', [[bob]]);
  const agent = await createAgent(alice, team);
  const { api } = await credential(alice, team, agent, ['read', 'post']);
  await alice.api.ok('PATCH', `/workspaces/${team.slug}/agents/${agent.id}`, { responsibleId: bob.id });

  const page = await as('bob', `/w/${team.slug}/members`);
  await expect(page.getByTestId(`member-${agent.handle}`)).toContainText(`${bob.displayName} answers for it`);
  await choose(page, agent, 'Settings');
  await page.getByRole('button', { name: 'Pause', exact: true }).click();
  await expect(page.getByTestId('agent-paused')).toBeVisible();
  const post = { authorId: agent.id, body: marker('paused') };
  const refused = await api.post('/posts', post);
  expect([refused.status, refused.body.type]).toEqual([403, expect.stringContaining('agent-paused')]);
  await page.getByRole('button', { name: 'Let it write again' }).click();
  await expect(page.getByTestId('agent-paused')).toHaveCount(0);
  await api.ok('POST', '/posts', post, 201);
});

test('an agent follows a feed, and its server is called', async ({ as }) => {
  const { alice, bob } = await people();
  const team = await createTeam(alice, 'feeds', [[bob]]);
  const handle = `feed-${suffix()}`;
  const page = await as('alice', `/w/${team.slug}/members`);
  await page.getByLabel('Agent name').fill('Harbour bot');
  await page.getByLabel('Agent handle').fill(handle);
  await page.getByLabel('What it posts').selectOption('feed');
  await page.getByRole('button', { name: 'Create agent' }).click();

  // The new agent's page leads to the field. An address of the server itself, or a page without a feed, is refused.
  const address = page.getByLabel('Address of the feed');
  await expect(address).toBeFocused();
  const [, id] = /members\/([\w-]+)/.exec(page.url())!;
  const path = `/workspaces/${team.slug}/agents/${id}`;
  const card = page.locator('app-agent-feed');
  for (const refused of ['http://127.0.0.1/feed', 'http://frontend:8080/']) {
    await address.fill(refused);
    await card.getByRole('button', { name: 'Follow the feed' }).click();
    await expect(card.getByRole('alert')).toBeVisible();
    await expect(address).toHaveValue(refused);
  }
  if (PUBLIC) {
    await address.fill(`http://frontend:8080/read/${alice.handle}/feed.atom`);
    await card.getByLabel('Who sees the posts').selectOption('Only the team');
    await card.getByRole('button', { name: 'Follow the feed' }).click();
    await expect(card.getByTestId('agent-feed-state')).toContainText(alice.displayName);
    expect(await alice.api.ok('GET', `${path}/feed`)).toMatchObject({ audience: 'team', postedAt: null, error: null });
    await card.getByRole('button', { name: 'Stop following' }).click();
    await expect(card.getByTestId('agent-feed-state')).toHaveCount(0);
  }
  expect((await alice.api.get(`${path}/feed`)).status).toBe(204);
  expect((await bob.api.get(`${path}/feed`)).status).toBe(403);

  // The web app answers there, but takes no calls.
  const calls = page.getByTestId('channel-card');
  await calls.getByTestId('channel-address').fill('http://frontend:8080/hook');
  await calls.getByTestId('channel-save').click();
  await expect(calls.getByTestId('channel-last-posted')).toBeVisible();
  await bob.post(`Good morning @${handle}`);
  await expect
    .poll(async () => (await alice.api.ok('GET', `${path}/channel`)).lastError, { timeout: 30_000 })
    .toContain('405');
});
