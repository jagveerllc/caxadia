// Spaces: starting one, joining and asking, who reads what, and looking after one.
import { test, expect, cards, open } from '../lib/fixtures.ts';
import { expectNotFound } from '../lib/leaks.ts';
import { marker, people, suffix } from '../lib/people.ts';

test('a person starts a Space, and another finds it, joins and writes there', async ({ as }) => {
  const { alice, bob } = await people();
  const name = `Garden ${suffix()}`;

  const owner = await as('alice', '/spaces');
  await owner.getByRole('link', { name: 'New Space' }).click();
  await owner.getByLabel('Name', { exact: true }).fill(name);
  await expect(owner.getByLabel('Address')).toHaveValue(name.toLowerCase().replace(' ', '-'));
  await owner.getByLabel('What it is about').fill('Vegetables on balconies');
  await owner.getByLabel('Rules').fill('Be kind.');
  await owner.getByRole('button', { name: 'Start the Space' }).click();
  await expect(owner.getByRole('heading', { level: 1, name })).toBeVisible();
  const slug = new URL(owner.url()).pathname.split('/').pop()!;

  const guest = await as('bob', '/spaces');
  await guest.getByRole('searchbox', { name: 'Search Spaces' }).fill(name);
  await guest.keyboard.press('Enter');
  await guest.getByRole('link', { name: new RegExp(name) }).click();
  await expect(guest.getByText('Join to start the first one.')).toBeVisible();
  await guest.getByRole('button', { name: 'Join', exact: true }).click();
  await expect(guest.getByRole('button', { name: 'Leave' })).toBeVisible();
  const body = marker('tomatoes');
  await guest.getByLabel('Your post', { exact: true }).fill(body);
  await guest.getByRole('button', { name: 'Post', exact: true }).click();
  await expect(cards(guest, body)).toContainText(`@${bob.handle}`);

  // It is on the Home of whoever is in there, and says where it is from.
  await open(owner, '/');
  await cards(owner, body)
    .getByRole('link', { name: `In ${name}` })
    .click();
  await expect(owner).toHaveURL(new RegExp(`/s/${slug}$`));

  // Everyone reads an open one, and only its members answer.
  const posted = (await alice.feed({ q: body })).items[0]!;
  const reader = await as('carol', `/posts/${posted.id}`);
  await expect(reader.getByText(`Only members of ${name} can reply.`)).toBeVisible();
  await expect(reader.getByLabel('Your reply', { exact: true })).toHaveCount(0);

  await guest.getByRole('button', { name: 'Leave' }).click();
  await guest.getByRole('alertdialog').getByRole('button', { name: 'Leave' }).click();
  await expect(guest.getByRole('button', { name: 'Join', exact: true })).toBeVisible();
});

test('people ask to join a closed Space, and nobody else reads what is written there', async ({ as }) => {
  const { alice, bob, mallory } = await people();
  const [slug, body] = [`club-${suffix()}`, marker('secret')];
  const space = await alice.api.ok('POST', '/spaces', { slug, name: `Club ${slug}`, access: 'request' }, 201);
  const post = await alice.post(body, { spaceId: space.id });
  expect(post.audience).toBe('space');
  await expectNotFound(mallory.api, post);

  const guest = await as('bob', `/s/${slug}`);
  await expect(guest.getByText('Only members read what is written here.')).toBeVisible();
  await guest.getByRole('button', { name: 'Ask to join' }).click();
  await expect(guest.getByRole('button', { name: 'Cancel request' })).toBeVisible();

  const owner = await as('alice', '/notifications');
  await owner.getByText(`${bob.displayName} asks to join Club ${slug}.`).click();
  await expect(owner).toHaveURL(new RegExp(`/s/${slug}/members$`));
  await owner.getByRole('button', { name: `Let in ${bob.displayName}` }).click();
  await expect(owner.getByText('Nobody asks to join.')).toBeVisible();

  await open(guest, `/s/${slug}`);
  await expect(cards(guest, body)).toBeVisible();

  // Out again: what was written there is gone for them too.
  await owner.getByRole('button', { name: 'Members', exact: true }).click();
  await owner.getByRole('button', { name: `Remove ${bob.displayName}` }).click();
  await owner.getByRole('alertdialog').getByRole('button', { name: 'Remove' }).click();
  await expect(owner.getByText('Nobody here.')).toBeVisible();
  await expectNotFound(bob.api, post);
});

test('a link lets people into a Space that nobody finds, and its owner can delete and restore it', async ({ as }) => {
  const { alice, bob } = await people();
  const slug = `attic-${suffix()}`;
  await alice.api.ok('POST', '/spaces', { slug, name: `Attic ${slug}`, access: 'invite' }, 201);
  expect((await bob.api.get(`/spaces/${slug}`)).status).toBe(404);

  const owner = await as('alice', `/s/${slug}/about`);
  const link = await owner.getByRole('textbox', { name: 'Link to join' }).inputValue();
  const guest = await as('bob', new URL(link).pathname + new URL(link).hash);
  await expect(guest).toHaveURL(new RegExp(`/s/${slug}$`));
  await guest.getByRole('button', { name: 'Join', exact: true }).click();
  await expect(guest.getByRole('button', { name: 'Leave' })).toBeVisible();

  await owner.getByRole('link', { name: 'Settings', exact: true }).click();
  await owner.getByRole('button', { name: 'Delete', exact: true }).click();
  await owner.getByRole('alertdialog').getByRole('button', { name: 'Delete' }).click();
  await expect(owner).toHaveURL(/\/spaces$/);
  expect((await bob.api.get(`/spaces/${slug}`)).status).toBe(404);
  await owner.getByRole('link', { name: new RegExp(`Attic ${slug}.*Deleted`) }).click();
  await owner.getByRole('button', { name: 'Restore' }).click();
  await expect(owner.getByRole('link', { name: 'Posts' })).toBeVisible();
  expect((await bob.api.get(`/spaces/${slug}`)).status).toBe(200);
});
