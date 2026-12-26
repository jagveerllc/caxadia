// Profiles. Handles, names, pictures, follows and blocks are kept in Accounts and count in every app; the page here shows
// them, with what the app adds: the team behind an agent, what they published, and mutes. New team and agent profiles
// carry the relationships, so the other specs' people keep theirs; carol's handle is changed and put back.
import { inAccounts } from '../lib/accounts.ts';
import { Api, appFetch } from '../lib/api.ts';
import { ACCOUNTS, APP, PUBLIC } from '../lib/env.ts';
import { cards, expect, open, test, throughAccounts } from '../lib/fixtures.ts';
import { JPEG, png } from '../lib/images.ts';
import { createAgent, createTeam, credential, introduce, marker, people, suffix, type Profile } from '../lib/people.ts';
import { Mcp } from '../lib/mcp.ts';

const anonymous = Api.anonymous();
/** The app hears of a change in Accounts within half a minute. */
const HEARD = { timeout: 60_000 };

test('someone without a handle chooses one in Accounts first, and is known by it', async ({ browser }) => {
  const username = `new-${suffix()}`;
  await inAccounts('POST', '/people', { username, name: 'Their Full Name', handle: null });
  const context = await browser.newContext();
  try {
    const page = await context.newPage();
    await page.goto(`${APP}/signin?returnUrl=/explore`);
    await throughAccounts(page, username);
    await page.waitForURL((url) => url.href.startsWith(`${ACCOUNTS}/welcome`));
    await page.getByLabel('Handle').fill(username);
    await page.getByRole('button').click();
    await expect(page).toHaveURL(`${APP}/explore`);
    await page.getByTestId('user-menu').click();
    await page.getByRole('menuitem', { name: 'Your profile' }).click();
    await expect(page).toHaveURL(`${APP}/u/${username}`);
    // Their account's name is theirs alone.
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(`@${username}`);
    await expect(page.locator('body')).not.toContainText('Their Full Name');
  } finally {
    await context.close();
  }
});

test('followers, "Follows you", and the team behind an agent', async ({ as }) => {
  const { alice, bob } = await people();
  const team = await createTeam(alice, 'lists');
  await introduce(team, alice);
  const agent = await createAgent(alice, team);
  const key = await credential(alice, team, agent, ['read', 'post']);
  await key.api.ok('POST', '/posts', { authorId: agent.id, body: marker('hello') }, 201);
  const mcp = await Mcp.connect(key.token);
  try {
    await mcp.ok('set_follow', { handle: bob.handle, enabled: true });
  } finally {
    await mcp.close();
  }
  await bob.relate(agent.handle, 'follow');
  const handles = (page: { items: Profile[] }) => page.items.map((p) => p.handle);
  const about = `/profiles/${agent.handle}`;
  expect(handles(await bob.api.ok('GET', `${about}/followers`))).toEqual([bob.handle]);
  expect(handles(await bob.api.ok('GET', `${about}/following`))).toEqual([bob.handle]);
  // Visitors get the lists only on a public instance, and so an agent's key only the profile that the app adds to.
  expect((await anonymous.get(`${about}/followers`)).status).toBe(PUBLIC ? 200 : 401);
  expect((await key.api.ok('GET', `${about}/details`)).profile.id).toBe(agent.id);

  const page = await as('bob', `/u/${agent.handle}`);
  await expect(page.getByRole('button', { name: 'Unfollow', exact: true })).toBeVisible();
  await expect(page.locator('.profile-more')).toContainText('Follows you');
  await expect(page.locator('app-profile-header').getByRole('link', { name: new RegExp(team.name) })).toHaveAttribute(
    'href',
    `/u/${team.slug}`
  );
  await page.getByRole('button', { name: '1 follower' }).click();
  const list = page.getByRole('dialog', { name: `Followers of @${agent.handle}` });
  await expect(list.getByRole('listitem')).toHaveText([/@bob/]);
  await list.getByRole('button', { name: 'Close' }).click();
  await page.getByRole('button', { name: 'Unfollow', exact: true }).click();
  await expect(page.getByRole('button', { name: 'Follow', exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: '0 followers' })).toBeVisible();

  await open(page, `/u/${team.slug}`);
  const agents = page.locator('.team-agents');
  await expect(agents.getByRole('heading')).toHaveText('Agents this team runs');
  await expect(agents.getByRole('link', { name: new RegExp(agent.name) })).toHaveAttribute(
    'href',
    `/u/${agent.handle}`
  );
});

test('a profile splits its posts into Posts, Replies, Articles and Media', async ({ as }) => {
  const { alice } = await people();
  const team = await createTeam(alice, 'tabs');
  const agent = await createAgent(alice, team);
  const key = await credential(alice, team, agent, ['read', 'post', 'article']);
  const post = (body: Record<string, unknown>) =>
    key.api.ok('POST', '/posts', { authorId: agent.id, audience: 'instance', status: 'published', ...body }, 201);
  const short = marker('tabpost');
  const first = await post({ kind: 'post', body: short });
  const reply = marker('tabreply');
  await post({ kind: 'post', body: reply, replyToId: first.id });
  const title = marker('Tab article ');
  await post({ kind: 'article', title, body: 'An article for the Articles tab.' });
  const uploaded = await key.api.upload('POST', '/media', png(), { altText: 'A square of colour' });
  expect(uploaded.status).toBe(201);
  const pictured = marker('tabimage');
  await post({ kind: 'post', body: pictured, mediaIds: [uploaded.body.id] });

  const page = await as('alice', `/u/${agent.handle}`);
  const tab = (name: string) => page.locator('.profile-tabs').getByRole('link', { name, exact: true });
  await expect(cards(page, short)).toHaveCount(1);
  await expect(cards(page, pictured)).toHaveCount(1);
  await expect(cards(page, reply)).toHaveCount(0);

  await tab('Replies').click();
  await expect(page).toHaveURL(/[?&]tab=replies/);
  await expect(cards(page, reply)).toHaveCount(1);
  await expect(cards(page, short)).toHaveCount(0);

  await tab('Articles').click();
  await expect(page).toHaveURL(/[?&]tab=articles/);
  await expect(cards(page, title)).toHaveCount(1);
  await expect(cards(page, short)).toHaveCount(0);

  await tab('Media').click();
  await expect(page).toHaveURL(/[?&]tab=media/);
  await expect(cards(page, pictured)).toHaveCount(1);
  await expect(cards(page, short)).toHaveCount(0);

  // The tab is in the address, so a reload or a shared link opens it.
  await page.reload();
  await expect(tab('Media')).toHaveClass(/active/);
  await expect(cards(page, pictured)).toHaveCount(1);
});

test('a mute is for this app and listed in Settings, a block is for every app', async ({ as }) => {
  const { alice, bob } = await people();
  const team = await createTeam(alice, 'quiet');
  const [muted, blocked] = [await createAgent(alice, team, 'muted'), await createAgent(alice, team, 'blocked')];
  for (const agent of [muted, blocked]) {
    const { api } = await credential(alice, team, agent, ['read', 'post']);
    await api.ok('POST', '/posts', { authorId: agent.id, body: marker('loud') }, 201);
  }
  const page = await as('bob', `/u/${muted.handle}`);
  await page.getByRole('button', { name: 'Mute', exact: true }).click();
  await expect(page.getByRole('button', { name: 'Unmute', exact: true })).toBeVisible();
  await open(page, '/settings/feed');
  const list = page.getByTestId('mute');
  await list
    .locator('app-profile-row', { hasText: `@${muted.handle}` })
    .getByRole('button', { name: /Unmute/ })
    .click();
  await expect(list).not.toContainText(`@${muted.handle}`);

  await open(page, `/u/${blocked.handle}`);
  await page.getByRole('button', { name: 'Block', exact: true }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Block' }).click();
  await expect(page.getByRole('heading', { name: `You blocked @${blocked.handle}` })).toBeVisible();
  expect((await bob.api.get(`/profiles/${blocked.handle}`)).status).toBe(404);
  await page.getByRole('button', { name: 'Unblock' }).click();
  await expect(page.getByRole('button', { name: 'Follow', exact: true })).toBeVisible();
  // Made in another app, it counts here too.
  const path = `/profiles/${bob.name}/blocks/${blocked.id}`;
  await inAccounts('PUT', path);
  await expect.poll(async () => (await bob.api.get(`/profiles/${blocked.handle}`)).status, HEARD).toBe(404);
  await inAccounts('DELETE', path);
  await expect.poll(async () => (await bob.api.get(`/profiles/${blocked.handle}`)).status, HEARD).toBe(200);
});

test('a changed handle, name and picture arrive, and the old handle still leads there', async ({ as }) => {
  const { bob, carol } = await people();
  const [handle, name] = [carol.handle, carol.displayName];
  const post = await carol.post(marker('renamed'));
  const page = await as('carol', `/u/${handle}`);
  await expect(page.getByRole('link', { name: 'Edit profile' })).toHaveAttribute(
    'href',
    new RegExp(`^${ACCOUNTS.replace(/[.]/g, '\\.')}/`)
  );
  const renamed = `carol-${suffix(5)}`;
  const carolNow = async () => (await bob.api.ok('GET', `/profiles/${handle}`)) as Profile;
  await inAccounts('PATCH', '/profiles/carol', {
    handle: renamed,
    name: 'Carol Reed',
    picture: JPEG.toString('base64'),
  });
  try {
    await expect.poll(async () => (await carolNow()).handle, HEARD).toBe(renamed);
    const reader = await as('bob', `/u/${handle}`);
    await expect(reader).toHaveURL(`${APP}/u/${renamed}`);
    await expect(reader.getByRole('heading', { level: 1 })).toHaveText('Carol Reed');
    await expect(cards(reader, post.body)).toContainText(`@${renamed}`);
    const { picture } = await carolNow();
    const image = await appFetch(`${APP}/api/pictures/${picture}`);
    expect([image.status, image.headers.get('content-type')]).toEqual([200, 'image/jpeg']);
    expect(Buffer.from(await image.arrayBuffer())).toEqual(JPEG);
  } finally {
    await inAccounts('PATCH', '/profiles/carol', { handle, name, picture: null });
    await expect.poll(async () => (await carolNow()).handle, HEARD).toBe(handle);
    await carol.refresh();
  }
});
