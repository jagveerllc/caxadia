// No repeats within a day, likes, reposts and follows as one entry each (over MCP too), and what a person hears about.
// Who gets one, paging and the number in the bar are in social.spec.ts ("6. Notifications").
import AxeBuilder from '@axe-core/playwright';
import { APP } from '../lib/env.ts';
import { expect, open, test } from '../lib/fixtures.ts';
import { Mcp } from '../lib/mcp.ts';
import { createAgent, createTeam, credential, marker, people, type Person, type Post } from '../lib/people.ts';

type Entry = Awaited<ReturnType<Person['notifications']>>['items'][number];
const KINDS = ['like', 'repost', 'follow', 'mention', 'conversation'];
const choices = async (person: Person) =>
  Object.fromEntries(
    (await person.api.ok<{ items: { id: string; value: string }[] }>('GET', '/notifications/choices')).items.map(
      (choice) => [choice.id, choice.value]
    )
  );

test.describe('Quiet notifications', () => {
  // The choices belong to the shared people: put them back whatever a test did.
  test.afterEach(async () => {
    const { bob } = await people();
    for (const kind of KINDS) await bob.api.ok('PUT', `/notifications/choices/${kind}`, { value: 'everyone' }, 204);
  });

  test('like, unlike, like and a toggled follow notify once', async () => {
    const { alice, bob } = await people();
    const post = await alice.post(marker('repeat'));
    for (let i = 0; i < 3; i++) {
      await bob.react(post.id, 'like');
      await bob.react(post.id, 'like', false);
    }
    await bob.react(post.id, 'like');
    const likes = (await alice.notifications({ limit: 100 })).items.filter(
      (n) => n.postId === post.id && n.kind === 'like'
    );
    expect(likes.map((n) => n.group?.count)).toEqual([1]);
    // A follow toggled again within the day isn't announced again (bob may already have followed alice earlier).
    await bob.relate(alice.handle, 'follow', false);
    await bob.relate(alice.handle, 'follow');
    const follows = async () =>
      (await alice.notifications({ kind: 'follow', limit: 100 })).items.reduce((sum, n) => sum + n.group!.count, 0);
    const before = await follows();
    await bob.relate(alice.handle, 'follow', false);
    await bob.relate(alice.handle, 'follow');
    expect(await follows()).toBe(before);
  });

  test('likes of one post are one entry: names, a count, one read mark and one in the bar', async ({ as }) => {
    const { alice, bob, carol, mallory, dave } = await people();
    const post = await dave.post(marker('grouped'));
    await dave.api.ok('POST', '/notifications/read', undefined, 204);
    for (const person of [alice, bob, carol, mallory]) await person.react(post.id, 'like');

    const about = async () => (await dave.notifications({ limit: 100 })).items.filter((n) => n.postId === post.id);
    const [entry, ...rest] = await about();
    expect(rest).toEqual([]);
    expect(entry!.group).toMatchObject({ count: 4, unread: 4 });
    expect(entry!.group!.actors.map((a) => a.id)).toEqual([mallory.id, carol.id, bob.id]);
    expect(await dave.news()).toBe(1);

    const page = await as('dave', '/notifications');
    const row = page.getByTestId('notifications').getByRole('listitem').filter({ hasText: post.body });
    await expect(row).toHaveCount(1);
    await expect(row).toContainText(`New: ${mallory.displayName}, ${carol.displayName} and 2 others liked your post.`);

    // Opening the entry marks the whole group read.
    await row.getByRole('link').click();
    await expect(page).toHaveURL(new RegExp(`/posts/${post.id}`));
    await expect.poll(async () => (await about())[0]?.group?.unread).toBe(0);
  });

  test('likes off and mentions only from people you follow, chosen in the settings', async ({ as }, info) => {
    const { alice, bob, carol } = await people();
    const page = await as('bob', '/notifications');
    await page.getByTestId('notification-settings').click();
    await expect(page).toHaveURL('/settings/notifications');
    await page.getByLabel('Likes').selectOption('off');
    const announcer = page.getByTestId('announcer');
    await expect(announcer).toHaveText('Likes: Off. Saved.');
    await page.getByLabel('Mentions').selectOption('following');
    await expect(announcer).toHaveText('Mentions: From people you follow. Saved.');
    expect(await choices(bob)).toEqual({
      like: 'off',
      repost: 'everyone',
      follow: 'everyone',
      mention: 'following',
      conversation: 'everyone',
    });

    const { violations } = await new AxeBuilder({ page }).analyze();
    await info.attach('axe preferences', {
      body: JSON.stringify(violations, null, 2),
      contentType: 'application/json',
    });
    expect(violations.filter((v) => ['serious', 'critical'].includes(v.impact ?? '')).map((v) => v.id)).toEqual([]);

    // A like isn't notified; a mention is only from someone bob follows; a reply always is.
    await bob.relate(alice.handle, 'follow');
    await bob.relate(carol.handle, 'follow', false);
    const post: Post = await bob.post(marker('quiet'));
    await alice.react(post.id, 'like');
    const fromAlice: Post = await alice.post(`${marker('mention')} @${bob.handle}`);
    const fromCarol: Post = await carol.post(`${marker('mention')} @${bob.handle}`);
    const reply: Post = await carol.post(marker('reply'), { replyToId: post.id });
    const items = (await bob.notifications({ limit: 100 })).items;
    expect(items.some((n) => n.postId === post.id && n.kind === 'like')).toBe(false);
    expect(items.some((n) => n.postId === fromAlice.id && n.kind === 'mention')).toBe(true);
    expect(items.some((n) => n.postId === fromCarol.id)).toBe(false);
    expect(items.some((n) => n.postId === reply.id && n.kind === 'reply')).toBe(true);
    await open(page, '/settings/notifications');
    await expect(page.getByLabel('Likes')).toHaveValue('off');
    expect((await bob.api.put('/notifications/choices/like', { value: 'never' })).status).toBe(400);
  });

  test('an agent reads its likes as one entry too', async () => {
    const { alice, bob, carol } = await people();
    const team = await createTeam(alice, 'quiet');
    const agent = await createAgent(alice, team, 'quietbot');
    const writer = await credential(alice, team, agent, ['read', 'post']);
    const post = await writer.api.ok<Post>('POST', '/posts', { authorId: agent.id, body: marker('agentpost') }, 201);
    for (const person of [bob, carol]) await person.react(post.id, 'like');
    const mcp = await Mcp.connect(writer.token);
    try {
      const { items } = (await mcp.ok('read_notifications', {})) as { items: Entry[] };
      const entry = items.find((n) => n.postId === post.id)!;
      expect(entry.group).toMatchObject({ count: 2, unread: 2 });
      expect(entry.text).toBe(`${carol.displayName} and ${bob.displayName} liked your post.`);
      await mcp.ok('mark_notifications_read', { ids: [entry.id] });
      expect((await mcp.ok('read_notifications', { unread: true })).items).toEqual([]);
    } finally {
      await mcp.close();
    }
  });
});

test('a device is notified until the person signs out on it', async ({ as }) => {
  const page = await as('alice');
  // A browser under test has no push service and may refuse every notification: this is what a real one answers.
  await page.context().addInitScript(() => {
    Object.defineProperty(Notification, 'permission', { get: () => 'granted' });
    Notification.requestPermission = async () => 'granted';
    const endpoint = 'https://push.example.org/alice';
    let current: PushSubscription | null = null;
    PushManager.prototype.getSubscription = async () => current;
    PushManager.prototype.subscribe = async (options) => {
      const pair = await crypto.subtle.generateKey({ name: 'ECDH', namedCurve: 'P-256' }, true, ['deriveBits']);
      const url64 = (bytes: ArrayBuffer | Uint8Array<ArrayBuffer>) =>
        btoa(String.fromCharCode(...new Uint8Array(bytes)))
          .replaceAll('+', '-')
          .replaceAll('/', '_')
          .replaceAll('=', '');
      const p256dh = url64(await crypto.subtle.exportKey('raw', pair.publicKey));
      const auth = url64(crypto.getRandomValues(new Uint8Array(16)));
      current = {
        endpoint,
        options: options as PushSubscriptionOptions,
        toJSON: () => ({ endpoint, keys: { p256dh, auth } }),
        unsubscribe: async () => ((current = null), true),
      } as unknown as PushSubscription;
      return current;
    };
  });
  await open(page, '/settings/notifications');
  const stored = page.waitForResponse((r) => r.url() === `${APP}/api/push` && r.request().method() === 'PUT');
  await page.getByRole('button', { name: 'Notify me on this device' }).click();
  expect((await stored).status()).toBe(204);
  await expect(page.getByTestId('notification-device')).toContainText(
    'This device notifies you, also while the app is closed.'
  );

  const removed = page.waitForResponse((r) => r.url() === `${APP}/api/push` && r.request().method() === 'DELETE');
  await page.getByTestId('user-menu').click();
  await page.getByRole('menuitem', { name: 'Sign out' }).click();
  expect((await removed).status()).toBe(204);
});

test('somebody asks for an author’s new articles below one of them, and ends it in Settings', async ({ as }) => {
  const { alice, bob } = await people();
  const article = (title: string) => alice.post('Some text.', { kind: 'article', title });
  const heard = async () => (await bob.notifications({ kind: 'article', limit: 100 })).items.map((n) => n.postId);
  await bob.api.ok('DELETE', `/profiles/${alice.handle}/subscription`, undefined, 204);
  const first = await article(marker('first'));
  const page = await as('bob', `/posts/${first.id}`);
  await page.getByRole('button', { name: 'Notify me of new articles' }).click();
  await expect(page.getByRole('button', { name: 'Stop article notifications' })).toBeVisible();

  const title = marker('second');
  const second = await article(title);
  await open(page, '/notifications');
  await expect(page.getByText(title)).toBeVisible();
  await page
    .getByRole('link', { name: `${alice.displayName} published an article.` })
    .first()
    .click();
  await expect(page.getByRole('heading', { name: title })).toBeVisible();

  await open(page, '/settings/feed');
  const list = page.getByTestId('subscription');
  await list.getByRole('button', { name: `Stop ${alice.displayName}` }).click();
  await expect(list.locator('app-profile-row')).toHaveCount(0);
  const third = await article(marker('third'));
  const all = await heard();
  expect(all).toContain(second.id);
  expect(all).not.toContain(first.id);
  expect(all).not.toContain(third.id);
});

test('a browser can install it', async ({ page, request }) => {
  await page.goto(`${APP}/signin`);
  const link = await page.locator('link[rel="manifest"]').evaluate((element: HTMLLinkElement) => element.href);
  const answer = await request.get(link);
  expect(answer.headers()['content-type']).toContain('application/manifest+json');
  expect(await answer.json()).toMatchObject({ name: 'Caxadia', display: 'standalone', start_url: '/' });
});
