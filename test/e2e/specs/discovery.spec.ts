// Discovery: #tags and their pages, trending tags, muted words and tags, Explore's Posts / Posts & replies
// switch and the "new posts" pill, through the API and the app.
import { Api } from '../lib/api.ts';
import { PUBLIC } from '../lib/env.ts';
import { cards, expect, open, test } from '../lib/fixtures.ts';
import { expectAbsent } from '../lib/leaks.ts';
import { createTeam, marker, people, suffix, type Feed, type Person, type Profile } from '../lib/people.ts';

type MutedWord = { id: string; value: string; createdAt: string; expiresAt: string | null };
type Tagged = { mutedWords?: string[] | null };

const tagged = (person: Person | Api, tag: string) =>
  (person instanceof Api ? person : person.api).get<Feed>('/feed', { feed: 'discover', tag, limit: 50 });
const ids = (feed: Feed) => feed.items.map((p) => p.id);
/** A fresh tag: letters first, so it is a tag, and unique to this run. */
const newTag = (label: string) => `${label}${suffix(8)}`;

async function mute(person: Person, value: string): Promise<MutedWord> {
  return person.api.ok<MutedWord>('POST', '/me/muted-words', { value }, 201);
}
async function unmuteAll(person: Person, values: string[]): Promise<void> {
  const { items } = await person.api.ok<{ items: MutedWord[] }>('GET', '/me/muted-words');
  for (const word of items.filter((w) => values.includes(w.value)))
    await person.api.ok('DELETE', `/me/muted-words/${word.id}`, undefined, 204);
}

test.describe('1. Tags', () => {
  test('a tag page lists what each reader may read, and post text links to it', async ({ as, anonymous }) => {
    const { alice, bob, mallory } = await people();
    const tag = newTag('tagpage');
    const research = await createTeam(alice, 'tags', [[bob]]);
    const open1 = await bob.post(`Hello #${tag.toUpperCase()} world`);
    const secret = await alice.post(`${marker('team only')} #${tag}`, { as: research.externalId, audience: 'team' });
    // Not tags: inside a word, a URL's fragment, digits only.
    await bob.post(`x#${tag} https://example.com/#${tag} #12345`);

    expect(ids((await tagged(bob, tag)).body)).toEqual([secret.id, open1.id]);
    expect(ids((await tagged(bob, `#${tag.toUpperCase()}`)).body)).toEqual([secret.id, open1.id]);
    const mallorys = await tagged(mallory, tag);
    expect(ids(mallorys.body)).toEqual([open1.id]);
    expectAbsent(mallorys.text, [secret], 'mallory tag feed');
    const anon = await tagged(Api.anonymous(), tag);
    if (PUBLIC) expect(ids(anon.body)).toEqual([open1.id]);
    else expect(anon.status).toBe(401);
    expect((await bob.api.get('/feed', { tag: '123' })).status).toBe(400);

    const page = await as('mallory', '/explore');
    await cards(page, open1.body)
      .getByRole('link', { name: `#${tag.toUpperCase()}` })
      .click();
    await expect(page).toHaveURL(new RegExp(`/tags/${tag}$`));
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(`#${tag}`);
    await expect(page).toHaveTitle(new RegExp(`^#${tag} · `));
    await expect(cards(page, open1.body)).toHaveCount(1);
    expectAbsent(await page.content(), [secret], 'mallory tag page');

    // The address is normalized.
    await open(page, `/tags/${tag.toUpperCase()}`);
    await expect(page).toHaveURL(new RegExp(`/tags/${tag}$`));

    if (PUBLIC) {
      const reader = await anonymous(`/tags/${tag}`);
      await expect(cards(reader, open1.body)).toHaveCount(1);
      await expect(reader.getByRole('button', { name: /mute/i })).toHaveCount(0);
    }
  });

  test('trending counts instance-wide posts by distinct authors, never a team’s own', async ({ as }) => {
    const { alice, bob, carol, mallory } = await people();
    const open1 = newTag('trend');
    const hidden = newTag('trendteam');
    for (const person of [bob, carol, mallory]) await person.post(`On #${open1} today`);
    await bob.post(`Again #${open1}`);
    // Two teams use a tag only in team posts: it never trends, for anyone.
    const one = await createTeam(alice, 'trendone', [[bob]]);
    const two = await createTeam(carol, 'trendtwo');
    await alice.post(`Ours #${hidden}`, { as: one.externalId, audience: 'team' });
    await bob.post(`Ours too #${hidden}`, { as: one.externalId, audience: 'team' });
    await carol.post(`Also #${hidden}`, { as: two.externalId, audience: 'team' });

    // Each process recomputes the list at most once a minute.
    await expect
      .poll(
        async () =>
          (await mallory.api.ok<{ items: { tag: string }[] }>('GET', '/tags/trending')).items.map((t) => t.tag),
        {
          timeout: 90_000,
          intervals: [5_000],
        }
      )
      .toContain(open1);
    for (const person of [alice, bob, carol, mallory]) {
      const trending = await person.api.ok<{ items: { tag: string; authors: number; posts: number }[] }>(
        'GET',
        '/tags/trending'
      );
      expect(trending.items.find((t) => t.tag === open1)).toEqual({ tag: open1, authors: 3, posts: 4 });
      expect(trending.items.map((t) => t.tag)).not.toContain(hidden);
    }

    const page = await as('alice', '/explore');
    const card = page.locator('.trending-card');
    await expect(card.getByRole('heading', { name: 'Trending tags' })).toBeVisible();
    await expect(card.getByRole('link', { name: `#${open1}` })).toBeVisible();
    await expect(card.getByRole('link', { name: `#${hidden}` })).toHaveCount(0);
  });
});

test.describe('2. Muted words and tags', () => {
  test('a muted word folds posts in feeds and search, shows on request, and is a person’s own', async ({ as }) => {
    const { bob, carol } = await people();
    const word = marker('spoiler');
    const tag = newTag('mutetag');
    try {
      const muted = await mute(carol, word.toUpperCase());
      expect(muted.value).toBe(word);
      await mute(carol, `#${tag}`);
      const post = await bob.post(`The ending: ${word} revealed`);
      const tagPost = await bob.post(`Read this #${tag}`);
      const plain = await bob.post(marker('nothing muted'));

      const feed = (await carol.feed({ feed: 'discover', limit: 50 })).items as (Feed['items'][number] & Tagged)[];
      expect(feed.find((p) => p.id === post.id)?.mutedWords).toEqual([word]);
      expect(feed.find((p) => p.id === tagPost.id)?.mutedWords).toEqual([`#${tag}`]);
      expect(feed.find((p) => p.id === plain.id)?.mutedWords ?? null).toBeNull();
      // Bob's own feed and his own posts are untouched.
      const bobs = (await bob.feed({ feed: 'discover', limit: 50 })).items as Tagged[];
      expect(bobs.every((p) => !p.mutedWords)).toBe(true);

      const page = await as('carol', '/explore');
      const notice = page.locator('.muted-post').filter({ hasText: `“${word}”` });
      await expect(notice).toHaveText(/This post by .+ contains “.+”, which you muted\./);
      await expect(cards(page, post.body)).toBeHidden();
      await notice.getByRole('button', { name: 'Show post' }).click();
      await expect(cards(page, post.body)).toBeVisible();
      await expect(page.locator('.muted-post').filter({ hasText: `#${tag}` })).toHaveCount(1);

      // Search folds them too.
      await open(page, `/explore?q=${word}`);
      await expect(page.locator('.muted-post')).toHaveCount(1);

      // The tag's own page says it is muted, and unmutes it.
      await open(page, `/tags/${tag}`);
      await expect(page.locator('p.banner')).toContainText(`You muted #${tag}`);
      await page.getByRole('button', { name: `Unmute #${tag}` }).click();
      await expect(page.getByRole('button', { name: `Mute #${tag}` })).toBeVisible();
      await expect(cards(page, tagPost.body)).toBeVisible();

      // Settings lists the word and unmutes it.
      await open(page, '/settings/feed');
      const list = page.getByTestId('muted-words');
      await expect(list).toContainText(word);
      await list.getByRole('button', { name: `Unmute ${word}` }).click();
      await expect(page.getByText(word, { exact: true })).toHaveCount(0);
      const after = (await carol.feed({ feed: 'discover', limit: 50 })).items as (Feed['items'][number] & Tagged)[];
      expect(after.find((p) => p.id === post.id)?.mutedWords ?? null).toBeNull();
    } finally {
      await unmuteAll(carol, [word, `#${tag}`]);
    }
  });

  test('muting from settings takes a word, a phrase or a tag', async ({ as }) => {
    const { carol } = await people();
    const phrase = `${marker('new')} phone`;
    try {
      const page = await as('carol', '/settings/feed');
      await page.getByLabel('Word, phrase or #tag').fill(`  ${phrase.toUpperCase()} `);
      await page.getByLabel('For', { exact: true }).selectOption('week');
      await page.getByRole('button', { name: 'Mute', exact: true }).click();
      await expect(page.getByTestId('muted-words')).toContainText(phrase);
      const { items } = await carol.api.ok<{ items: MutedWord[] }>('GET', '/me/muted-words');
      expect(items.find((w) => w.value === phrase)?.expiresAt).toBeTruthy();
    } finally {
      await unmuteAll(carol, [phrase]);
    }
  });
});

test.describe('3. Explore', () => {
  test('shows top-level posts unless the reader asks for replies too', async ({ as }) => {
    const { bob, mallory } = await people();
    const root = await bob.post(marker('question'));
    const reply = await mallory.post(marker('answer'), { replyToId: root.id });

    const exclude = await bob.feed({ feed: 'discover', replies: 'exclude', limit: 50 });
    expect(ids(exclude)).toContain(root.id);
    expect(ids(exclude)).not.toContain(reply.id);
    expect(ids(await bob.feed({ feed: 'discover', replies: 'only', limit: 50 }))).toContain(reply.id);
    expect(ids(await bob.feed({ feed: 'discover', replies: 'only', limit: 50 }))).not.toContain(root.id);

    const page = await as('carol', '/explore');
    await expect(page.getByRole('button', { name: 'Posts', exact: true })).toHaveAttribute('aria-pressed', 'true');
    await expect(cards(page, root.body)).toHaveCount(1);
    await expect(cards(page, reply.body)).toHaveCount(0);
    await page.getByRole('button', { name: 'Posts & replies' }).click();
    await expect(cards(page, reply.body)).toHaveCount(1);
    // Remembered on this device.
    await open(page, '/explore');
    await expect(page.getByRole('button', { name: 'Posts & replies' })).toHaveAttribute('aria-pressed', 'true');
    await expect(cards(page, reply.body)).toHaveCount(1);
  });

  test('a search narrows by author, person and time, and its address opens it again', async ({ as }) => {
    const { bob, mallory } = await people();
    const word = marker('narrow').replace(/\W/g, '');
    const bobs = await bob.post(`${word} by Bob`);
    const mallorys = await mallory.post(`${word} by Mallory`, { replyToId: bobs.id });

    const page = await as('carol', '/explore');
    await page.getByLabel('Search posts and people').fill(word);
    await page.keyboard.press('Enter');
    await expect(cards(page, bobs.body)).toHaveCount(1);
    await expect(cards(page, mallorys.body)).toHaveCount(1);
    await page.getByLabel('From', { exact: true }).fill(`@${mallory.handle}`);
    await page.keyboard.press('Enter');
    await expect(cards(page, bobs.body)).toHaveCount(0);
    await expect(cards(page, mallorys.body)).toHaveCount(1);
    await page.getByLabel('When').selectOption('Past day');
    await expect(page).toHaveURL(new RegExp(`from=${mallory.handle}.*since=`));
    await page.reload();
    await expect(cards(page, mallorys.body)).toHaveCount(1);
    await page.getByRole('button', { name: 'Clear filters' }).click();
    await expect(cards(page, bobs.body)).toHaveCount(1);
  });

  test('someone who follows nobody is welcomed with people to follow, and finds more', async ({ as }) => {
    const { bob, dave } = await people();
    const { items } = await dave.api.ok<{ items: Profile[] }>('GET', `/profiles/${dave.handle}/following`);
    for (const { handle } of items) await dave.relate(handle, 'follow', false);
    const post = await bob.post(marker('newest'));

    const page = await as('dave', '/');
    const welcome = page.getByRole('region', { name: 'Make this page yours' });
    await expect(cards(page, post.body)).toHaveCount(1);
    await welcome.getByRole('button', { name: `Follow ${bob.displayName}`, exact: true }).click();
    await expect(welcome.getByRole('button', { name: `Following ${bob.displayName}` })).toBeVisible();
    await welcome.getByRole('button', { name: 'Show my feed' }).click();
    await expect(welcome).toBeHidden();
    await expect(cards(page, post.body)).toHaveCount(1);

    await open(page, '/people');
    await page.getByLabel('Search people, teams and agents').fill('@carol');
    await page.keyboard.press('Enter');
    await expect(page.getByRole('button', { name: 'Follow Carol', exact: true })).toBeVisible();
  });

  test('Home offers newer posts in a pill and shows them on request', async ({ as }) => {
    const { alice, carol } = await people();
    await alice.relate(carol.handle, 'follow');
    const page = await as('alice');
    await page.clock.install();
    await open(page, '/');
    const fresh = await carol.post(marker('fresh'));
    await expect(cards(page, fresh.body)).toHaveCount(0);
    await page.clock.fastForward('01:05');
    const pill = page.getByRole('button', { name: /new posts?$/ });
    await expect(pill).toBeVisible({ timeout: 20_000 });
    await pill.click();
    await expect(cards(page, fresh.body)).toHaveCount(1);
    await expect(pill).toHaveCount(0);
    await expect(page.getByRole('heading', { level: 1 })).toBeFocused();
  });
});
