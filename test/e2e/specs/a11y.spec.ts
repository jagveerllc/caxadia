// Accessibility: axe on every page of the app, signed in and anonymous, on both variants, plus the open
// dialogs and menus and, on a public instance, the server-rendered reader pages; then keyboard-only walkthroughs of the
// main flows. Serious and critical violations fail the test; every violation, whatever its impact, is attached to the
// report as JSON. A violation caused by a shared frontend package is reported, not fixed here: it is fixed in
// that package.
import AxeBuilder from '@axe-core/playwright';
import type { Locator, Page, TestInfo } from '@playwright/test';
import { ACCOUNTS, APP, PUBLIC } from '../lib/env.ts';
import { expect, mainNav, open, test } from '../lib/fixtures.ts';
import { png } from '../lib/images.ts';
import { createAgent, createTeam, marker, people, type Agent, type Post, type Team } from '../lib/people.ts';

const TAGS = ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa', 'best-practice'];
const BLOCKING = ['serious', 'critical'];

/** Runs axe on the page as it is now; serious or critical violations fail (softly, so every page is reported). */
async function audit(page: Page, label: string, info: TestInfo): Promise<void> {
  // Dialogs and menus fade in: measure colours once they are opaque.
  // (Bounded: an endless animation, a loading dot, never finishes.)
  await page.evaluate(() =>
    Promise.race([
      Promise.all(document.getAnimations().map((a) => a.finished.catch(() => undefined))),
      new Promise((resolve) => setTimeout(resolve, 1_500)),
    ])
  );
  const { violations } = await new AxeBuilder({ page }).withTags(TAGS).analyze();
  if (violations.length)
    await info.attach(`axe ${label}`, {
      body: JSON.stringify(
        violations.map((v) => ({ id: v.id, impact: v.impact, help: v.help, nodes: v.nodes.map((n) => n.target) })),
        null,
        2
      ),
      contentType: 'application/json',
    });
  const blocking = violations
    .filter((v) => BLOCKING.includes(v.impact ?? ''))
    .map((v) => `${v.impact} ${v.id}: ${v.help} at ${v.nodes.map((n) => n.target.join(' ')).join(', ')}`);
  expect.soft(blocking, `${label} (${page.url().replace(APP, '')})`).toEqual([]);
}

/** Opens each path and audits it. */
async function auditPages(page: Page, paths: string[], info: TestInfo): Promise<void> {
  for (const path of paths) {
    await open(page, path);
    await expect(page.locator('h1').first()).toBeAttached({ timeout: 30_000 });
    await audit(page, path, info);
  }
}

/** Presses Tab (Shift+Tab with `back`, or `key`) until `target` has focus; fails if it never does. Keyboard only. */
async function tabTo(
  page: Page,
  target: Locator,
  options: { back?: boolean; key?: string; max?: number } = {}
): Promise<void> {
  const key = options.key ?? (options.back ? 'Shift+Tab' : 'Tab');
  await expect(target).toBeVisible();
  for (let i = 0; i < (options.max ?? 120); i++) {
    if (await target.evaluate((el) => el === document.activeElement, undefined, { timeout: 2_000 })) return;
    await page.keyboard.press(key);
  }
  throw new Error(`${key} never reached ${target}`);
}

/** Focus moved to main after a route change (the shell's focus management), and the new page was announced. */
async function expectNewPage(page: Page, title: RegExp, focused = page.locator('#main-content')): Promise<void> {
  await expect(page).toHaveTitle(title);
  await expect(focused).toBeFocused();
  await expect.poll(async () => (await page.getByTestId('announcer').textContent())?.trim()).toMatch(title);
}

type Fixture = {
  team: Team;
  agent: Agent;
  post: Post;
  article: Post;
  event: Post;
  draft: Post;
  teamDraft: Post;
  search: string;
  space: string;
};

let fixture: Fixture | null = null;

/** One set of content every audit and walkthrough reads (created through the API, once per worker). */
async function content(): Promise<Fixture> {
  if (fixture) return fixture;
  const { alice, bob } = await people();
  const search = marker('a11y');
  const team = await createTeam(alice, 'a11y', [[bob]]);
  const agent = await createAgent(alice, team, 'a11y-bot');
  const upload = await alice.api.upload('POST', '/media', png(64, 40), { altText: 'An orange test card' });
  expect(upload.status).toBe(201);
  const post = await alice.post(`${search} a post with a picture`, { mediaIds: [upload.body.id] });
  const article = await alice.post(
    `An accessible article for @${bob.handle}.\n\n## A section\n\nWith a [link](https://example.org).`,
    {
      kind: 'article',
      title: `Accessible ${search}`,
    }
  );
  const draft = await alice.post('Not yet', { kind: 'article', title: 'A draft', status: 'draft' });
  const teamDraft = await alice.post('Not yet', {
    as: team.externalId,
    kind: 'article',
    title: 'A team draft',
    status: 'draft',
  });
  await alice.api.ok('POST', `/posts/${teamDraft.id}/comments`, { body: `What do you think, @${bob.handle}?` });
  await bob.post(`Replying to @${alice.handle}`, { replyToId: post.id });
  await bob.react(post.id, 'like');
  const startsAt = new Date(Date.now() + 86_400_000).toISOString();
  const event = await bob.post(`${search} an evening`, { event: { startsAt, place: 'https://example.org/room' } });
  await alice.api.ok('PUT', `/posts/${event.id}/coming`);
  await bob.post(`${search} a question`, { poll: { options: ['Yes', 'No'] } });
  await alice.react(article.id, 'bookmark');
  const space = (
    await alice.api.ok('POST', '/spaces', { slug: search, name: `Space ${search}`, access: 'request' }, 201)
  ).slug;
  await bob.api.ok('PUT', `/spaces/${space}/membership`, {});
  fixture = { team, agent, post, article, event, draft, teamDraft, search, space };
  return fixture;
}

/** The article's slug (set at publish). */
const slug = (article: Post) => (article as Post & { slug: string }).slug;

test.describe('axe', () => {
  test.beforeAll(async () => {
    await content();
  });

  test('every page signed in', async ({ as }, info) => {
    const { team, agent, post, article, event, draft, teamDraft, search, space } = await content();
    const { alice } = await people();
    const page = await as('alice');
    await auditPages(
      page,
      [
        '/',
        `/w/${team.slug}`,
        `/w/${team.slug}/conversations`,
        `/w/${team.slug}/members`,
        `/w/${team.slug}/members/${agent.id}`,
        `/w/${team.slug}/members/${agent.id}/keys`,
        `/w/${team.slug}/approvals`,
        `/w/${team.slug}/results`,
        `/w/${team.slug}/activity`,
        `/w/${team.slug}/settings`,
        `/w/${team.slug}/settings/conversations`,
        `/w/${team.slug}/settings/channel`,
        `/w/${team.slug}/settings/files`,
        `/w/${team.slug}/settings/export`,
        '/explore',
        `/explore?q=${search}&since=week`,
        '/people',
        '/spaces',
        '/spaces/new',
        `/s/${space}`,
        `/s/${space}/about`,
        `/s/${space}/members`,
        `/s/${space}/settings`,
        '/bookmarks',
        '/drafts',
        '/tags/a11y',
        `/posts/${post.id}`,
        `/posts/${post.id}/likes`,
        `/posts/${post.id}/quotes`,
        `/posts/${event.id}/coming`,
        `/u/${alice.handle}`,
        `/u/${alice.handle}?tab=replies`,
        `/u/${agent.handle}`,
        `/u/${team.slug}`,
        '/articles',
        '/articles/new',
        `/articles/${draft.id}/edit`,
        `/articles/${teamDraft.id}`,
        `/articles/${teamDraft.id}/edit`,
        `/articles/${article.id}`,
        `/a/${alice.handle}/${slug(article)}`,
        '/teams',
        '/notifications',
        '/settings',
        '/settings/notifications',
        '/settings/feed',
        '/settings/export',
        `/w/${team.slug}/chat`,
        '/connect',
        '/settings/api-keys',
        '/no-such-page',
      ],
      info
    );
  });

  test('dialogs and menus', async ({ as }, info) => {
    const { post } = await content();
    const { alice } = await people();
    const page = await as('alice', `/posts/${post.id}`);
    await page.locator('.media-tile').first().click();
    await expect(page.getByRole('dialog')).toBeVisible();
    await audit(page, 'image viewer', info);
    await page.keyboard.press('Escape');

    await open(page, '/');
    for (const what of ['poll', 'event']) {
      await page.getByRole('button', { name: `Add ${what === 'poll' ? 'a poll' : 'an event'}` }).click();
      await audit(page, `${what} fields`, info);
      await page.getByRole('button', { name: `Remove ${what}` }).click();
    }
    await open(page, `/posts/${post.id}`);

    // Bob's reply: nobody reports their own post.
    const reply = page.locator('app-post-card').filter({ hasText: `Replying to @${alice.handle}` });
    await reply.locator('summary[aria-label="Post actions"]').click();
    await reply.getByRole('button', { name: 'Report post' }).click();
    await expect(page.getByRole('dialog')).toBeVisible();
    await audit(page, 'report dialog', info);
    await page.keyboard.press('Escape');

    await page.getByTestId('user-menu').click();
    await expect(page.getByRole('menu')).toBeVisible();
    await audit(page, 'account menu', info);
    await page.keyboard.press('Escape');

    // The composer with an image attached: the alt text field.
    await open(page, '/');
    const chooser = page.waitForEvent('filechooser');
    await page.getByRole('button', { name: 'Add images' }).click();
    const image = png(32, 20);
    await (await chooser).setFiles({ name: image.name, mimeType: image.type, buffer: image.bytes });
    await expect(page.getByLabel(/Describe image 1/)).toBeVisible();
    await expect(page.locator('app-composer').getByRole('status').filter({ hasText: 'Uploading' })).toHaveCount(0);
    await audit(page, 'composer with an image', info);
    await page.getByLabel('Your post', { exact: true }).pressSequentially('@bo');
    await expect(page.getByRole('listbox', { name: 'People to mention' })).toBeVisible();
    await audit(page, 'composer with people to mention', info);
    await page.keyboard.press('Escape');
    await page.getByLabel(/Describe image 1/).fill('An orange square');
    await page.getByRole('button', { name: 'Add another post' }).click();
    await page.getByRole('button', { name: 'Schedule' }).click();
    await expect(page.getByRole('dialog')).toBeVisible();
    await audit(page, 'a thread and when to publish it', info);
  });

  test('reduced motion turns animation off', async ({ as }) => {
    const { post } = await content();
    const page = await as('alice', `/posts/${post.id}`);
    const animation = () => page.getByRole('dialog').evaluate((el) => getComputedStyle(el).animationName);
    const viewer = page.locator('.media-tile').first();
    await viewer.click();
    expect(await animation()).not.toBe('none');
    await page.keyboard.press('Escape');
    await page.emulateMedia({ reducedMotion: 'reduce' });
    await viewer.click();
    expect(await animation()).toBe('none');
  });

  test('every page anonymous', async ({ anonymous }, info) => {
    const { post, article, space } = await content();
    const { alice } = await people();
    if (!PUBLIC) {
      // A private instance shows anonymous people only the sign-in page, wherever they start.
      for (const path of ['/', '/explore', `/posts/${post.id}`, `/u/${alice.handle}`, '/settings']) {
        const page = await anonymous(path);
        await expect(page).toHaveURL(/\/signin/);
        await audit(page, `${path} (sign in)`, info);
      }
      return;
    }
    const page = await anonymous('/');
    await auditPages(
      page,
      [
        '/',
        '/explore',
        '/people',
        '/spaces',
        `/s/${space}`,
        '/tags/a11y',
        `/posts/${post.id}`,
        `/u/${alice.handle}`,
        '/articles',
        `/articles/${article.id}`,
        '/notifications',
        '/signin',
      ],
      info
    );
  });

  test('reader pages (public instance)', async ({ browser }, info) => {
    test.skip(!PUBLIC, 'a private instance has no reader pages (they redirect to the app)');
    const { article } = await content();
    const { alice } = await people();
    // The reader page's CSP allows no scripts at all; axe is injected past it.
    const context = await browser.newContext({ bypassCSP: true });
    try {
      const page = await context.newPage();
      for (const path of [`/read/${alice.handle}/${slug(article)}`, `/read/${alice.handle}/no-such-article`]) {
        await page.goto(APP + path);
        await audit(page, path, info);
      }
    } finally {
      await context.close();
    }
  });
});

test.describe('keyboard only', () => {
  test.beforeAll(async () => {
    await content();
  });

  test('sign in', async ({ browser }) => {
    const context = await browser.newContext();
    try {
      const page = await context.newPage();
      await page.goto(`${APP}/signin`);
      await tabTo(page, page.getByRole('button', { name: 'Sign in' }).last());
      await page.keyboard.press('Enter');
      await page.waitForURL((url) => url.href.startsWith(ACCOUNTS));
      await tabTo(page, page.getByLabel('Username'));
      await page.keyboard.type('carol');
      await page.keyboard.press('Enter');
      await expect(page.getByTestId('user-menu')).toBeVisible({ timeout: 60_000 });
    } finally {
      await context.close();
    }
  });

  test('post with an image and alt text, reply and quote', async ({ as }) => {
    const page = await as('carol');
    const text = marker('kbd post');
    // On a fresh visit the skip link comes first, then the composer. (Signing in moved the focus to the page.)
    await page.reload();
    await expect(page.locator('#post-body')).toBeVisible();
    await page.keyboard.press('Tab');
    await expect(page.locator('a.skip-link')).toBeFocused();
    await page.keyboard.press('Enter');
    const box = page.locator('#post-body');
    await tabTo(page, box);
    await page.keyboard.type(text);
    // Asked for early: the browser needs a moment before it hands file choosers over.
    const chooser = page.waitForEvent('filechooser');
    await tabTo(page, page.getByRole('button', { name: 'Add images' }));
    await page.keyboard.press('Enter');
    const image = png(40, 24);
    await (await chooser).setFiles({ name: image.name, mimeType: image.type, buffer: image.bytes });
    // The image and its alt text field come before the composer's buttons: back from "Add images", so the walk doesn't
    // depend on how many posts the feed below holds.
    const alt = page.getByLabel(/Describe image 1/);
    await tabTo(page, alt, { back: true });
    await page.keyboard.type('A keyboard-chosen picture');
    await expect(page.locator('app-composer').getByRole('status').filter({ hasText: 'Uploading' })).toHaveCount(0);
    await tabTo(page, page.locator('app-composer').first().getByRole('button', { name: 'Post', exact: true }));
    await page.keyboard.press('Enter');
    // The card by its post's id (a quote of it shows its text too).
    await expect(page.locator('app-post-card').filter({ hasText: text })).toHaveCount(1);
    const href = await page
      .locator('app-post-card')
      .filter({ hasText: text })
      .locator('a.post-date')
      .getAttribute('href');
    const id = href!.split('/').pop()!;
    const card = page.locator('app-post-card').filter({ has: page.locator(`a.post-date[href="/posts/${id}"]`) });
    await expect(card.getByRole('img', { name: 'A keyboard-chosen picture' })).toBeVisible();
    await expect.poll(async () => (await page.getByTestId('announcer').textContent())?.trim()).toBe('Posted.');
    await expect(box).toBeFocused();

    // Quote it, from its card.
    await tabTo(page, card.getByRole('button', { name: /^Quote/ }));
    await page.keyboard.press('Enter');
    const quote = marker('kbd quote');
    await tabTo(page, page.locator(`#quote-body-${id}`));
    await page.keyboard.type(quote);
    await tabTo(page, card.locator('.quote-composer').getByRole('button', { name: 'Quote', exact: true }));
    // Published: the quote composer closes.
    await page.keyboard.press('Enter');
    await expect(page.locator('app-post-card').filter({ hasText: quote }).first()).toBeVisible();
    // The focus is back on the card's Quote button, not lost with the closed composer.
    await expect(card.getByRole('button', { name: /^Quote/ })).toBeFocused();

    // Open its thread by the date link (back from the Quote button), and reply.
    await tabTo(page, card.locator('a.post-date'), { back: true });
    await page.keyboard.press('Enter');
    await expectNewPage(page, /^Post · /);
    const reply = marker('kbd reply');
    await tabTo(page, page.locator('#reply-body'));
    await page.keyboard.type(reply);
    await tabTo(page, page.getByRole('button', { name: 'Reply', exact: true }));
    await page.keyboard.press('Enter');
    await expect(page.locator('app-post-card').filter({ hasText: reply })).toBeVisible();
    await expect.poll(async () => (await page.getByTestId('announcer').textContent())?.trim()).toBe('Reply posted.');
  });

  test('read an article and follow a mention', async ({ as }) => {
    const { article } = await content();
    const { bob } = await people();
    const page = await as('carol', `/explore?q=${encodeURIComponent(article.title!)}`);
    const link = page.locator('app-post-card a.post-body-link').filter({ hasText: article.title! }).first();
    await tabTo(page, link);
    await page.keyboard.press('Enter');
    await expectNewPage(page, /^Article · /);
    await expect(page.getByRole('heading', { level: 1, name: article.title! })).toBeVisible();
    const mention = page.locator('.article-html a.mention', { hasText: `@${bob.handle}` });
    await tabTo(page, mention);
    await page.keyboard.press('Enter');
    await expect(page).toHaveURL(new RegExp(`/u/${bob.handle}$`));
    await expectNewPage(page, /^Bob \(@bob\) · /);
  });

  test('the team page and an agent’s page', async ({ as }) => {
    const { team, agent } = await content();
    const page = await as('alice', '/explore');
    await tabTo(page, page.getByTestId('user-menu'));
    await page.keyboard.press('Enter');
    await tabTo(page, page.getByRole('menuitem', { name: 'Teams & agents' }), { key: 'ArrowDown' });
    await page.keyboard.press('Enter');
    await expectNewPage(page, /^Teams & agents · /);
    await tabTo(page, page.getByTestId(`team-${team.slug}`));
    await page.keyboard.press('Enter');
    await expectNewPage(page, /^Team conversations · /);
    // The sections stay where they are, and with them the focus.
    const section = page
      .getByRole('navigation', { name: 'Team sections' })
      .getByRole('link', { name: 'People & agents' });
    await tabTo(page, section);
    await page.keyboard.press('Enter');
    await expectNewPage(page, /^People & agents · /, section);
    const row = page.getByTestId(`member-${agent.handle}`);
    await tabTo(page, row.getByLabel(`Actions for ${agent.name}`));
    await page.keyboard.press('Enter');
    await tabTo(page, row.getByRole('link', { name: 'Settings' }));
    await page.keyboard.press('Enter');
    await expectNewPage(page, /^Agent · /);
    await tabTo(page, page.getByRole('link', { name: 'its profile' }));
    await tabTo(page, page.getByLabel('What a person has to publish'));
    await tabTo(page, page.getByRole('link', { name: 'Manage API keys' }));
    await page.keyboard.press('Enter');
    await expectNewPage(page, /^API keys of an agent · /);
  });

  test('notifications', async ({ as }) => {
    const page = await as('alice', '/explore');
    await tabTo(page, mainNav(page).getByRole('link', { name: /^Notifications/ }));
    await page.keyboard.press('Enter');
    await expectNewPage(page, /^Notifications · /);
    // The list comes after the page, and with it the button.
    const entries = page.getByTestId('notifications').getByRole('listitem');
    await expect(entries.or(page.locator('.empty-state')).first()).toBeVisible();
    if (await entries.count()) {
      await tabTo(page, page.getByTestId('notifications-read-all'));
      await page.keyboard.press('Enter');
      await expect(entries.getByText('New: ')).toHaveCount(0);
    }
  });

  test('the settings from the account menu, and their pages from one to the next', async ({ as }) => {
    const page = await as('carol', '/explore');
    const menu = page.getByTestId('user-menu');
    // The list of pages stays, and so does the focus on the one that was chosen.
    const choose = async (name: string, options = {}) => {
      const link = page.getByTestId('settings-nav').getByRole('link', { name });
      await tabTo(page, link, options);
      await page.keyboard.press('Enter');
      await expectNewPage(page, new RegExp(`^${name} · `), link);
    };
    await tabTo(page, menu);
    await page.keyboard.press('Enter');
    await expect(page.getByRole('menuitem').first()).toBeFocused();
    await tabTo(page, page.getByRole('menuitem', { name: 'Settings' }), { key: 'ArrowDown' });
    await page.keyboard.press('Enter');
    await expectNewPage(page, /^Settings · /);
    await choose('Connect an assistant');
    await choose('API keys', { back: true });
    const name = marker('kbd key');
    await tabTo(page, page.getByTestId('new-api-key'));
    await page.keyboard.press('Enter');
    await tabTo(page, page.getByTestId('api-key-name'));
    await page.keyboard.type(name);
    await tabTo(page, page.getByTestId('create-api-key'));
    await page.keyboard.press('Enter');
    await expect(page.getByTestId('api-key-value')).toBeVisible();
    await tabTo(page, page.getByTestId('done-api-key'));
    await page.keyboard.press('Enter');
    const row = page.getByTestId('api-key-row').filter({ hasText: name });
    await tabTo(page, row.getByTestId('revoke-api-key'));
    await page.keyboard.press('Enter');
    await tabTo(page, page.getByTestId('confirm'));
    await page.keyboard.press('Enter');
    await expect(row).toHaveCount(0);
  });
});
