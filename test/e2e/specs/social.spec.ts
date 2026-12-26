// Social: reposts in Following, team-only reposts, quote embeds, team-only quotes,
// mentions and notifications, through the API and the app. Scenario 7 (MCP) is in mcp.spec.ts.
import AxeBuilder from '@axe-core/playwright';
import { Api } from '../lib/api.ts';
import { PUBLIC } from '../lib/env.ts';
import { cards, expect, mainNav, open, test } from '../lib/fixtures.ts';
import { expectAbsent, expectNotFound, expectReadable } from '../lib/leaks.ts';
import { createTeam, marker, people, removeMember, type Post, type Team } from '../lib/people.ts';

const anonymous = Api.anonymous();
const ids = (posts: { id: string }[]) => posts.map((p) => p.id);

test('the counts under an open post lead to who liked, reposted and quoted it', async ({ as }) => {
  const { alice, bob, carol } = await people();
  const post = await alice.post(marker('counted'));
  await bob.react(post.id, 'like');
  await carol.react(post.id, 'like');
  await carol.react(post.id, 'repost');
  const quote = await bob.post(marker('quoting'), { quoteOfId: post.id });

  const page = await as('alice', `/posts/${post.id}`);
  await page.getByRole('link', { name: '2 likes' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Likes' })).toBeVisible();
  const rows = page.locator('.profile-row');
  await expect(rows).toHaveText([/Carol/, /Bob/]);
  const tabs = page.getByRole('navigation', { name: 'Reactions to the post' });
  await tabs.getByRole('link', { name: 'Reposts' }).click();
  await expect(rows).toHaveText([/Carol/]);
  await tabs.getByRole('link', { name: 'Quotes' }).click();
  await expect(cards(page, quote.body)).toHaveCount(1);
  await page.getByRole('link', { name: 'Back to the post' }).click();
  await expect(page).toHaveURL(new RegExp(`/posts/${post.id}$`));
});

test('a post shows the page that its link leads to, once the server has read it', async ({ as }) => {
  const { alice } = await people();
  const words = marker('linked');
  const page = await as('alice', '/');
  await page.getByLabel('Your post', { exact: true }).fill(`${words} http://frontend:8080/signin.`);
  await page.getByRole('button', { name: 'Post', exact: true }).click();
  const card = cards(page, words).locator('.link-card');
  await expect(card).toHaveText(/frontend\s*Caxadia/, { timeout: 30_000 });
  await expect(card).toHaveAttribute('href', 'http://frontend:8080/signin');

  const [post] = (await alice.feed({ feed: 'discover', q: words })).items;
  const edited = await alice.api.ok('PATCH', `/posts/${post!.id}`, { body: words });
  expect(edited.link).toBeNull();
});

test('Home lists what others liked and discussed most since the last visit', async ({ as }) => {
  const { alice, bob, carol } = await people();
  await alice.relate(bob.handle, 'follow');
  const before = await bob.post(marker('seen'));
  const post = await bob.post(marker('missed'));
  await carol.react(post.id, 'like');
  const since = encodeURIComponent(post.publishedAt!);
  const missed = await alice.api.ok<{ items: Post[] }>('GET', `/feed/highlights?since=${since}`);
  expect(ids(missed.items)).toContain(post.id);
  expect(ids(missed.items)).not.toContain(before.id);

  const page = await as('alice', '/');
  await expect(page.locator('.post-card').first()).toBeVisible();
  const list = page.getByRole('region', { name: 'Since you were last here' });
  await expect(list).toHaveCount(0);
  const nineHoursAgo = Date.now() - 9 * 60 * 60 * 1000;
  await page.evaluate((at) => localStorage.setItem('caxadia.home.visited', String(at)), nineHoursAgo);
  await page.reload();
  await expect(list.getByRole('listitem').first()).toHaveText(/\d+ (reply|replies|likes?|reposts?)/);
  expect((await new AxeBuilder({ page }).include('.missed-posts').analyze()).violations).toEqual([]);
  // Back from one of them, the others are still there.
  await list.getByRole('link').first().click();
  await expect(page).toHaveURL(/\/(posts|articles)\//);
  await page.goBack();
  await expect(list).toBeVisible();
});

test.describe('1. Following feed with reposts', () => {
  test('a followed profile’s repost is one "reposted" entry in Home; Explore shows the original plainly', async ({
    as,
  }) => {
    const { bob, carol, mallory } = await people();
    await bob.relate(carol.handle, 'follow');
    const post = await mallory.post(marker('reposted'));
    await carol.react(post.id, 'repost');

    const following = await bob.feed({ feed: 'following', limit: 50 });
    const entries = following.items.filter((p) => p.id === post.id);
    expect(entries).toHaveLength(1);
    expect(entries[0]!.repostedBy?.id).toBe(carol.id);
    expect(entries[0]!.repostedAt).toBeTruthy();
    const discover = await bob.feed({ feed: 'discover', limit: 50 });
    expect(discover.items.filter((p) => p.id === post.id).map((p) => p.repostedBy)).toEqual([null]);

    const page = await as('bob', '/');
    await expect(cards(page, post.body)).toHaveCount(1);
    await expect(cards(page, post.body).locator('.repost-header')).toHaveText(/Carol\s+reposted/);
    await open(page, '/explore');
    await expect(cards(page, post.body)).toHaveCount(1);
    await expect(cards(page, post.body).locator('.repost-header')).toHaveCount(0);
  });

  test('paging the Following feed while new reposts arrive gives no duplicates', async () => {
    const { bob, carol, dave } = await people();
    await bob.relate(carol.handle, 'follow');
    await bob.relate(dave.handle, 'follow');
    const posts: Post[] = [];
    for (let i = 1; i <= 5; i++) posts.push(await carol.post(marker(`page${i}`)));
    const [c1, c2, c3, c4, c5] = posts as [Post, Post, Post, Post, Post];
    const first = await bob.feed({ feed: 'following', limit: 2 });
    expect(ids(first.items)).toEqual([c5.id, c4.id]);
    // New reposts arrive between pages: one of a post already seen, one of a post not reached yet.
    await dave.react(c4.id, 'repost');
    await dave.react(c2.id, 'repost');
    const seen = [...ids(first.items)];
    let cursor = first.nextCursor;
    while (cursor && !seen.includes(c1.id)) {
      const next = await bob.feed({ feed: 'following', limit: 2, cursor });
      seen.push(...ids(next.items));
      cursor = next.nextCursor;
    }
    expect(new Set(seen).size, `duplicates in ${seen.join(', ')}`).toBe(seen.length);
    expect(seen).toEqual(expect.arrayContaining([c5.id, c4.id, c3.id, c1.id]));
    // A fresh first page has both reposted posts on top, named as the dave's reposts.
    const fresh = await bob.feed({ feed: 'following', limit: 2 });
    expect(ids(fresh.items)).toEqual([c2.id, c4.id]);
    expect(fresh.items.map((p) => p.repostedBy?.id)).toEqual([dave.id, dave.id]);
  });
});

test.describe('2. A team-only repost never leaks', () => {
  test('a member’s repost of team-only content reaches members only, and stops when one is removed', async ({ as }) => {
    const { alice, bob, carol, mallory } = await people();
    const research = await createTeam(alice, 'research', [[bob], [carol]]);
    const secret = await alice.post(marker('teamrepost'), { as: research.externalId, audience: 'team' });
    const canary = await bob.post(marker('bobcanary'));
    await bob.react(secret.id, 'repost');
    await mallory.relate(bob.handle, 'follow');
    await carol.relate(bob.handle, 'follow');

    const mallorys = await mallory.api.get('/feed', { feed: 'following', limit: 50 });
    expect(ids(mallorys.body.items)).toContain(canary.id);
    expectAbsent(mallorys.text, [secret], 'mallory following');
    const malloryPage = await as('mallory', '/');
    await expect(cards(malloryPage, canary.body)).toHaveCount(1);
    expectAbsent(await malloryPage.content(), [secret], 'mallory home');

    const carols = await carol.feed({ feed: 'following', limit: 50 });
    expect(carols.items.find((p) => p.id === secret.id)?.repostedBy?.id).toBe(bob.id);
    const carolPage = await as('carol', '/');
    await expect(cards(carolPage, secret.body).locator('.repost-header')).toHaveText(/Bob\s+reposted/);

    await removeMember(research, carol);
    expect(ids((await carol.feed({ feed: 'following', limit: 50 })).items)).not.toContain(secret.id);
    await open(carolPage, '/');
    await expect(cards(carolPage, canary.body)).toHaveCount(1);
    await expect(cards(carolPage, secret.body)).toHaveCount(0);
  });
});

test.describe('3. Quote embeds', () => {
  test('the quoted author is notified; a deleted original is "unavailable" for everyone', async ({ as }) => {
    const { alice, bob, carol } = await people();
    const original = await alice.post(marker('quoted'));
    const quote = await bob.post(marker('quoting'), { quoteOfId: original.id });
    expect(quote.quote?.post?.id).toBe(original.id);
    const notification = (await alice.notifications({ limit: 50 })).items.find(
      (n) => n.kind === 'quote' && n.postId === quote.id
    );
    expect(notification?.actor.id).toBe(bob.id);
    const alicePage = await as('alice', '/notifications');
    await expect(
      alicePage.getByTestId('notifications').getByRole('listitem').filter({ hasText: quote.body })
    ).toContainText(`${bob.displayName} quoted your post.`);

    await alice.api.ok('DELETE', `/posts/${original.id}`, undefined, 204);
    for (const api of [bob.api, carol.api, alice.api, ...(PUBLIC ? [anonymous] : [])]) {
      const res = await api.get(`/posts/${quote.id}`);
      expect(res.status, api.label).toBe(200);
      expect(res.body.post.quote, api.label).toEqual({ id: original.id, post: null });
      expectAbsent(res.text, [original], api.label);
    }
    const bobPage = await as('bob', `/posts/${quote.id}`);
    await expect(cards(bobPage, quote.body).locator('app-quote-embed')).toHaveText('This post is unavailable.');
  });

  test('a viewer alice blocked, or who blocked her, gets the "unavailable" embed too', async ({ as }) => {
    const { alice, bob, carol, mallory } = await people();
    const original = await alice.post(marker('blockedquoted'));
    const quote = await bob.post(marker('blockedquoting'), { quoteOfId: original.id });
    await alice.relate(carol.handle, 'block');
    await mallory.relate(alice.handle, 'block');
    try {
      for (const viewer of [carol, mallory]) {
        const res = await viewer.api.get(`/posts/${quote.id}`);
        expect(res.body.post.quote, viewer.name).toEqual({ id: original.id, post: null });
        expectAbsent(res.text, [original], viewer.name);
      }
      expect((await bob.api.ok('GET', `/posts/${quote.id}`)).post.quote.post.body).toBe(original.body);
      const page = await as('carol', `/posts/${quote.id}`);
      await expect(cards(page, quote.body).locator('app-quote-embed')).toHaveText('This post is unavailable.');
    } finally {
      await alice.relate(carol.handle, 'block', false);
      await mallory.relate(alice.handle, 'block', false);
    }
  });

  test('a quote of a quote nests one level', async ({ as }) => {
    const { alice, bob, carol } = await people();
    const original = await alice.post(marker('nest0'));
    const first = await bob.post(marker('nest1'), { quoteOfId: original.id });
    const second = await carol.post(marker('nest2'), { quoteOfId: first.id });
    const view = (await alice.api.ok('GET', `/posts/${second.id}`)).post as Post;
    expect(view.quote?.post?.id).toBe(first.id);
    expect(view.quote?.post?.quote).toEqual({ id: original.id, post: null });
    expect((await alice.api.ok('GET', `/posts/${first.id}`)).post.quoteCount).toBe(1);
    const page = await as('alice', `/posts/${second.id}`);
    const card = cards(page, second.body);
    await expect(card.locator('app-quote-embed')).toHaveCount(1);
    await expect(card.locator('app-quote-embed')).toContainText(first.body);
    await expect(card).not.toContainText(original.body);
  });
});

test.describe('4. Team-only quotes', () => {
  test('a member’s quote of team-only content is team-only, whoever they quote as; outsiders get not-found', async () => {
    const { alice, bob, mallory } = await people();
    const research = await createTeam(alice, 'quotes', [[bob]]);
    const teamOnly = await alice.post(marker('tq'), { as: research.externalId, audience: 'team' });
    const own = await bob.post(marker('tqself'), { quoteOfId: teamOnly.id, audience: 'instance' });
    expect(own).toMatchObject({ audience: 'team', workspaceId: research.id });
    await expectNotFound(mallory.api, own);
    const quote = await bob.post(marker('tqteam'), {
      as: research.externalId,
      quoteOfId: teamOnly.id,
      audience: 'instance',
    });
    expect(quote.audience).toBe('team');
    await expectNotFound(mallory.api, quote);
    expect((await mallory.tryPost(marker('tqout'), { quoteOfId: teamOnly.id })).status).toBe(404);
    const anon = await anonymous.get(`/posts/${quote.id}`);
    expect(anon.status).toBe(PUBLIC ? 404 : 401);
    expectAbsent(anon.text, [quote, teamOnly], 'anonymous');
    if (PUBLIC) expectAbsent((await anonymous.get('/feed', { limit: 50 })).text, [quote, teamOnly], 'anonymous feed');
  });
});

test('a conversation shows the replies below each reply, and those to a deleted post stay together', async ({ as }) => {
  const { alice, bob, carol } = await people();
  const root = await alice.post(marker('root'));
  const question = await bob.post(marker('question'), { replyToId: root.id });
  const other = await carol.post(marker('other'), { replyToId: root.id });
  const answer = () => alice.post(marker('answer'), { replyToId: question.id });
  const answers = [await answer(), await answer(), await answer(), await answer()] as const;
  const thanks = await bob.post(marker('thanks'), { replyToId: answers[0].id });
  await alice.post(marker('deepest'), { replyToId: thanks.id });

  const page = await as('carol', `/posts/${root.id}`);
  const below = page.getByRole('list', { name: 'Replies to Bob' }).first();
  await expect(below.locator('.post-body')).toHaveText([answers[0].body, thanks.body, answers[1].body]);
  await below.getByRole('link', { name: 'Show 1 reply' }).click();
  await expect(page).toHaveURL(new RegExp(`/posts/${thanks.id}$`));
  await page.goBack();
  await page.getByRole('button', { name: 'Show 2 more replies' }).click();
  await expect(below.locator('.post-body')).toHaveCount(5);

  await alice.api.ok('DELETE', `/posts/${root.id}`, undefined, 204);
  await open(page, `/posts/${other.id}`);
  await page.getByRole('link', { name: 'Replying to a deleted post' }).click();
  await expect(page.getByRole('heading', { name: 'Post deleted' })).toBeVisible();
  await expect(cards(page, question.body)).toBeVisible();
  await expect(cards(page, other.body)).toBeVisible();
});

test.describe('5. Mentions', () => {
  test('a mention reaches readers only: not someone who blocked the author', async ({ as }) => {
    const { alice, bob, mallory } = await people();
    await mallory.relate(alice.handle, 'block');
    try {
      const post = await alice.post(`${marker('mention')} hi @bob and @mallory`);
      expect(post.mentions).toEqual(['bob']);
      expect(
        (await bob.notifications({ limit: 50 })).items.some((n) => n.kind === 'mention' && n.postId === post.id)
      ).toBe(true);
      expect((await mallory.notifications({ limit: 100 })).items.some((n) => n.postId === post.id)).toBe(false);
      const page = await as('bob', `/posts/${post.id}`);
      const links = cards(page, post.body.slice(0, 20)).locator('a.mention');
      await expect(links).toHaveText(['@bob']);
      await expect(cards(page, post.body.slice(0, 20))).toContainText('@mallory');
    } finally {
      await mallory.relate(alice.handle, 'block', false);
    }
  });

  test('typing @ offers people who can read the post, and says when a handle mentions nobody', async ({ as }) => {
    const { alice, bob, mallory } = await people();
    await mallory.relate(alice.handle, 'block');
    try {
      const page = await as('alice', '/');
      const box = page.getByLabel('Your post', { exact: true });
      const list = page.getByRole('listbox', { name: 'People to mention' });
      const text = marker('typed');
      await box.click();
      await box.pressSequentially(`${text} hi @mallor`);
      await expect(list).toBeHidden(); // Blocked: not offered.
      await box.pressSequentially('y and @bo');
      await expect(list.getByRole('option', { name: '@bob' })).toBeVisible();
      await page.keyboard.press('Escape');
      await expect(list).toBeHidden();
      await box.pressSequentially('b');
      await expect(list.getByRole('option', { name: '@bob' })).toHaveAttribute('aria-selected', 'true');
      await page.keyboard.press('Enter');
      await expect(box).toHaveValue(`${text} hi @mallory and @bob `);
      await expect(page.getByText('@mallory isn’t anyone who can read this, so nobody is notified.')).toBeVisible();
      await page.getByRole('button', { name: 'Post', exact: true }).click();
      await expect(cards(page, text).locator('a.mention')).toHaveText(['@bob']);
      expect((await bob.notifications({ limit: 50 })).items.some((n) => n.kind === 'mention')).toBe(true);
    } finally {
      await mallory.relate(alice.handle, 'block', false);
    }
  });

  test('in a team-only post an outsider’s handle is no mention, no notification and no link', async ({ as }) => {
    const { alice, carol, mallory } = await people();
    const research = await createTeam(alice, 'mentions', [[carol]]);
    const post = await alice.post(`${marker('teammention')} ping @carol and @mallory`, {
      as: research.externalId,
      audience: 'team',
    });
    expect(post.mentions).toEqual(['carol']);
    expect(
      (await carol.notifications({ limit: 50 })).items.some((n) => n.kind === 'mention' && n.postId === post.id)
    ).toBe(true);
    expect((await mallory.notifications({ limit: 100 })).items.some((n) => n.postId === post.id)).toBe(false);
    const page = await as('carol', `/posts/${post.id}`);
    await expect(cards(page, post.body.slice(0, 20)).locator('a.mention')).toHaveText(['@carol']);
  });
});

test.describe('6. Notifications', () => {
  let research: Team;

  test.beforeAll(async () => {
    const { alice, bob, carol } = await people();
    research = await createTeam(alice, 'notify', [[bob], [carol]]);
  });

  test('a like on a team post reaches every human member except the one who acted', async () => {
    const { alice, bob, carol } = await people();
    const post = await alice.post(marker('teamlike'), { as: research.externalId });
    await bob.react(post.id, 'like');
    for (const member of [alice, carol]) {
      const likes = (await member.notifications({ limit: 50 })).items.filter(
        (n) => n.postId === post.id && n.kind === 'like'
      );
      expect(likes, member.name).toHaveLength(1);
      expect(likes[0]!.workspaceId).toBe(research.id);
      expect(likes[0]!.addresseeId).toBe(research.externalId);
      expect(likes[0]!.actor.id).toBe(bob.id);
    }
    expect((await bob.notifications({ limit: 50 })).items.some((n) => n.postId === post.id)).toBe(false);
  });

  test('a reply published as the team names the team, never the member', async ({ as }) => {
    const { alice, mallory } = await people();
    const original = await mallory.post(marker('replyto'));
    const reply = await alice.post(marker('teamreply'), { as: research.externalId, replyToId: original.id });
    const notification = (await mallory.notifications({ limit: 50 })).items.find(
      (n) => n.kind === 'reply' && n.postId === reply.id
    );
    expect(notification?.actor.id).toBe(research.externalId);
    expect(notification?.actor.name).toBe(research.name);
    expect(JSON.stringify(notification)).not.toContain(alice.id);
    const page = await as('mallory', '/notifications');
    const row = page
      .getByTestId('notifications')
      .getByRole('listitem')
      .filter({ hasText: `${research.name} replied to your post.` })
      .filter({ hasText: reply.body });
    await expect(row).toBeVisible();
    await expect(row).not.toContainText('Alice');
  });

  test('a removed member’s team notifications leave the list and the count', async () => {
    const { alice, bob, carol } = await people();
    const extra = await createTeam(alice, 'leaving', [[carol]]);
    const post = await alice.post(marker('leaving'), { as: extra.externalId });
    // From nothing new: the count stops at 100.
    await carol.api.ok('POST', '/notifications/read', undefined, 204);
    await bob.react(post.id, 'like');
    await bob.react(post.id, 'repost');
    const before = await carol.news();
    const teamItems = (await carol.notifications({ limit: 100 })).items.filter((n) => n.workspaceId === extra.id);
    expect(teamItems.map((n) => n.kind).sort()).toEqual(['like', 'repost']);
    await removeMember(extra, carol);
    expect((await carol.notifications({ limit: 100 })).items.filter((n) => n.workspaceId === extra.id)).toEqual([]);
    expect(await carol.news()).toBe(before - teamItems.filter((n) => !n.readAt).length);
  });

  test('mark one read (someone else’s id marks nothing), then mark all read', async () => {
    const { alice, bob, carol } = await people();
    const post = await alice.post(marker('markread'));
    // From nothing new: the count stops at 100.
    await alice.api.ok('POST', '/notifications/read', undefined, 204);
    await bob.react(post.id, 'like');
    await carol.react(post.id, 'repost');
    const unread = (await alice.notifications({ limit: 100, unread: 'true' })).items;
    expect(unread.map((n) => n.kind)).toEqual(['repost', 'like']);
    expect(await alice.news()).toBe(2);
    const read = { ids: [unread[0]!.id] };
    await bob.api.ok('POST', '/notifications/read', read, 204);
    expect(await alice.news()).toBe(2);
    await alice.api.ok('POST', '/notifications/read', read, 204);
    expect(await alice.news()).toBe(1);
    const marked = (await alice.notifications({ limit: 100 })).items.find((n) => n.id === unread[0]!.id);
    expect(marked?.readAt).toBeTruthy();
    await alice.api.ok('POST', '/notifications/read', undefined, 204);
    expect(await alice.news()).toBe(0);
    expect((await alice.notifications({ limit: 100, unread: 'true' })).items).toEqual([]);
  });

  test('paging past 30, in the API and on the page', async ({ as }) => {
    const { alice, bob, carol, mallory, dave } = await people();
    // Replies are never one entry, as likes are, so these are 32.
    for (let i = 0; i < 8; i++) {
      const post = await dave.post(marker(`many${i}`));
      for (const person of [alice, bob, carol, mallory]) await person.post(marker(`reply${i}`), { replyToId: post.id });
    }
    const first = await dave.notifications();
    expect(first.items).toHaveLength(30);
    expect(first.nextCursor).toBeTruthy();
    const second = await dave.notifications({ cursor: first.nextCursor! });
    expect(second.items.length).toBeGreaterThanOrEqual(2);
    expect(ids(second.items).filter((id) => ids(first.items).includes(id))).toEqual([]);
    expect(new Date(second.items[0]!.createdAt) <= new Date(first.items.at(-1)!.createdAt)).toBe(true);
    expect((await dave.api.get('/notifications', { limit: 101 })).status).toBe(400);

    const page = await as('dave', '/notifications');
    const rows = page.getByTestId('notifications').getByRole('listitem');
    await expect(rows).toHaveCount(30);
    await page.getByRole('button', { name: 'Load more' }).click();
    await expect(rows).toHaveCount(30 + second.items.length);
  });

  test('the number in the bar grows with news and starts over when the list is open', async ({ as }) => {
    const { alice, bob } = await people();
    const post = await alice.post(marker('badge'));
    await alice.api.ok('POST', '/notifications/read', undefined, 204);
    const page = await as('alice', '/explore');
    const nav = mainNav(page).getByRole('link', { name: /^Notifications/ });
    await expect(nav).toHaveAccessibleName('Notifications');
    await bob.react(post.id, 'like');
    await mainNav(page).getByRole('link', { name: 'Home' }).click();
    await expect(nav).toHaveAccessibleName('Notifications (1 new)');

    // The entry itself stays marked until it is opened.
    await nav.click();
    const entry = page.getByTestId('notifications').getByRole('listitem').filter({ hasText: post.body });
    await expect(entry).toContainText('New: ');
    await expect(nav).toHaveAccessibleName('Notifications');
    await expect.poll(() => alice.news()).toBe(0);
    await page.reload();
    await expect(entry).toContainText('New: ');
    await expect(nav).toHaveAccessibleName('Notifications');
  });
});

test('a repost by a followed profile the reader muted is no entry', async () => {
  const { bob, carol, dave } = await people();
  await bob.relate(dave.handle, 'follow', false);
  const post = await dave.post(marker('mutedrepost'));
  await bob.relate(carol.handle, 'follow');
  await carol.react(post.id, 'repost');
  expect(ids((await bob.feed({ feed: 'following', limit: 50 })).items)).toContain(post.id);
  await bob.relate(carol.handle, 'mute');
  try {
    expect(ids((await bob.feed({ feed: 'following', limit: 50 })).items)).not.toContain(post.id);
  } finally {
    await bob.relate(carol.handle, 'mute', false);
  }
  await expectReadable(bob.api, post);
});
