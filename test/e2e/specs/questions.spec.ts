// Polls and events: written in the composer, answered by readers, moved by their author.
import { readFile } from 'node:fs/promises';
import type { Api } from '../lib/api.ts';
import { localTime } from '../lib/dates.ts';
import { cards, expect, open, test } from '../lib/fixtures.ts';
import { marker, people, type Notification, type Post } from '../lib/people.ts';

type Asking = Post & {
  poll?: { options: { text: string; voteCount: number | null }[]; voteCount: number; choice: number | null };
  event?: { startsAt: string; place: string; comingCount: number; coming: boolean };
};
const read = async (api: Api, id: string) => (await api.ok<{ post: Asking }>('GET', `/posts/${id}`)).post;

test('a poll is posted and voted in once; the votes show only to who voted and to its author', async ({ as }) => {
  const { alice, bob } = await people();
  const text = marker('drinks');
  const page = await as('alice', '/');
  await page.getByLabel('Your post', { exact: true }).fill(text);
  await page.getByRole('button', { name: 'Add a poll' }).click();
  await expect(page.getByLabel('Option 1')).toBeFocused();
  await page.getByLabel('Option 1').fill('Tea');
  await page.reload(); // What was written is still there
  await expect(page.getByLabel('Option 1')).toHaveValue('Tea');
  await page.getByLabel('Option 2').fill('Coffee');
  await page.getByLabel('Open for').selectOption({ label: '3 days' });
  await page.locator('app-composer').getByRole('button', { name: 'Post', exact: true }).click();
  const mine = cards(page, text).first();
  await expect(mine.locator('.poll-foot')).toContainText('0 votes');

  const { items } = await alice.api.ok<{ items: Asking[] }>('GET', '/feed?limit=30');
  const { id } = items.find((post) => post.body === text)!;
  const reader = await as('bob', `/posts/${id}`);
  const card = cards(reader, text).first();
  await expect(card.locator('.poll-share')).toHaveCount(0);
  await expect(card.getByRole('button', { name: 'Vote' })).toBeDisabled();
  await card.getByRole('radio', { name: 'Coffee' }).check();
  await card.getByRole('button', { name: 'Vote' }).click();
  await expect(card.locator('.poll-share')).toHaveText(['0%', '100%']);
  await expect(card.locator('.chosen')).toContainText('Coffee');
  await expect(card.getByRole('radio')).toHaveCount(0);

  const again = await bob.api.request('PUT', `/posts/${id}/vote`, { choice: 0 });
  expect(again.status).toBe(409);
  expect((await read(alice.api, id)).poll!.options.map((option) => option.voteCount)).toEqual([0, 1]);
});

test('people say that they come to an event, take it into their calendar and hear when it moves', async ({ as }) => {
  const { alice, bob } = await people();
  const text = marker('evening');
  const start = new Date(Date.now() + 3 * 86_400_000);
  start.setSeconds(0, 0);
  const page = await as('alice', '/');
  await page.getByLabel('Your post', { exact: true }).fill(text);
  await page.getByRole('button', { name: 'Add an event' }).click();
  await page.getByLabel('Starts').fill(localTime(start));
  await page.getByLabel('Where').fill('The library, room 2');
  await page.locator('app-composer').getByRole('button', { name: 'Post', exact: true }).click();
  await expect(cards(page, text).first().locator('.event')).toContainText('The library, room 2');

  const { items } = await alice.api.ok<{ items: Asking[] }>('GET', '/feed?limit=30');
  const { id, event } = items.find((post) => post.body === text)!;
  expect(event!.startsAt).toBe(start.toISOString().replace('.000Z', '+00:00'));

  const reader = await as('bob', `/posts/${id}`);
  const card = cards(reader, text).first();
  const coming = card.getByRole('button', { name: 'I’m coming' });
  await coming.click();
  await expect(coming).toHaveAttribute('aria-pressed', 'true');
  const download = reader.waitForEvent('download');
  await card.getByRole('button', { name: 'Add to calendar' }).click();
  const file = await readFile(await (await download).path(), 'utf8');
  expect(file).toContain('LOCATION:The library\\, room 2\r\n');
  expect(file).toContain(`DTSTART:${start.toISOString().replace(/[-:]|\.\d+/g, '')}\r\n`);
  await card.getByRole('link', { name: '1 coming' }).click();
  await expect(reader.getByRole('heading', { level: 1, name: 'Who is coming' })).toBeVisible();
  await expect(reader.locator('.profile-row')).toContainText('@bob');

  // Its author moves it, and bob hears of it.
  await open(page, `/posts/${id}`);
  const own = cards(page, text).first();
  await own.locator('summary[aria-label="Post actions"]').click();
  await own.getByRole('button', { name: 'Edit post' }).click();
  await page.getByLabel('Where').fill('The café next door');
  await page.locator('app-post-editor').getByRole('button', { name: 'Save' }).click();
  await expect(own.locator('.event')).toContainText('The café next door');
  await expect
    .poll(async () => {
      const news = await bob.api.ok<{ items: Notification[] }>('GET', '/notifications');
      return news.items.find((item) => item.kind === 'event_changed' && item.postId === id)?.text;
    })
    .toContain('changed the time or place of an event');
});
