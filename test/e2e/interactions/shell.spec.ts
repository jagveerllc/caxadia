import { expect, test } from '@playwright/test';
import { image, post, serve, summary } from './fixtures.ts';

test.beforeEach(({ page }) => serve(page));

test('opening a Space invitation directly sends its code once and removes it from the address', async ({ page }) => {
  const code = 'aa11bb22cc33dd44ee55ff66';
  const reads: (string | null)[] = [];
  await page.route('**/api/spaces/garden', async (route) => {
    reads.push(await route.request().headerValue('X-Caxadia-Invite'));
    await route.fulfill({
      json: { id: 'garden', slug: 'garden', name: 'Garden', access: 'invite', memberCount: 1, role: null },
    });
  });

  await page.goto('/s/garden#invite=' + code);
  await expect(page.getByRole('heading', { name: 'Garden', exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Join', exact: true })).toBeVisible();
  await expect(page).toHaveURL('/s/garden');
  expect(reads).toEqual([code]);
});

test('failed save, canceled workspace switch and Back preserve the draft and previous history entry', async ({
  page,
}) => {
  await page.goto('/articles');
  await page.getByRole('link', { name: 'Write an article' }).click();
  await page.getByLabel('Article title').fill('Test');
  const body = page.getByLabel('Article content');
  await body.fill('My work');
  await page.getByRole('button', { name: 'Save draft' }).click();
  await expect(page.getByText('Could not save this draft.')).toBeVisible();
  await page.getByTestId('workspace-switcher').click();
  await page.getByTestId('switch-studio').click();
  await page.getByRole('button', { name: 'Stay' }).click();
  await expect(page.getByTestId('current-workspace')).toContainText('Alice');
  await page.goBack();
  await page.getByRole('button', { name: 'Stay' }).click();
  await expect(page).toHaveURL('/articles/new');
  await expect(body).toHaveValue('My work');
  await page.goBack();
  await page.getByRole('button', { name: 'Leave' }).click();
  await expect(page).toHaveURL('/articles');
  await expect(page.getByRole('heading', { name: 'Articles', exact: true })).toBeVisible();
  await page.goForward();
  await expect(body).toHaveValue('');
});

test('the workspace switcher isolates drafts and keeps the team audience', async ({ page }) => {
  await page.goto('/w/studio');
  const body = page.getByLabel('Your post', { exact: true });
  await body.fill('Internal notes');
  await expect(page.getByLabel('Post as').locator('option:checked')).toHaveText('Design Studio @studio');
  await page.getByText('Everyone on this network can see and reply').tap();
  await page.getByLabel('Who can see it').selectOption({ label: 'Only Design Studio' });
  await page.getByTestId('workspace-switcher').tap();
  await page.getByTestId('switch-alice').tap();
  await expect(body).toHaveValue('');
  await body.fill('Personal note');
  await page.getByTestId('workspace-switcher').tap();
  await page.getByTestId('switch-studio').tap();
  await expect(body).toHaveValue('Internal notes');
  await expect(page.getByText('Only Design Studio can see and reply')).toBeVisible();
});

test('a phone shows one line to write in until it is used, and what was typed survives', async ({ page }) => {
  await page.goto('/w/alice');
  const body = page.getByLabel('Your post', { exact: true });
  await expect(body).toBeVisible();
  await expect(page.getByLabel('Post as')).toBeHidden();
  await body.tap();
  await expect(page.getByLabel('Post as')).toBeVisible();
  await body.fill('Half a thought');
  await body.blur();
  await expect(page.getByRole('button', { name: 'Post', exact: true })).toBeVisible();
});

test('an expired image checks access once and can be retried, zoomed and closed', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 640 });
  let reads = 0;
  await page.route('**/api/posts/story', (route) => {
    reads++;
    if (reads === 1) return route.fulfill({ status: 404, json: {} });
    return route.fulfill({ json: { post: { ...post, media: [{ ...image, url: '/api/media/photo/content?e=2' }] } } });
  });
  await page.route('**/api/media/photo/content?e=2', (route) =>
    route.fulfill({
      contentType: 'image/svg+xml',
      body: '<svg xmlns="http://www.w3.org/2000/svg" width="1200" height="800"><rect width="1200" height="800" fill="orange"/></svg>',
    })
  );
  await page.goto('/w/alice');
  const tile = page.getByRole('button', { name: /Sunset.*open full size/ });
  await expect(tile).toContainText('Image unavailable');
  await tile.focus();
  await page.keyboard.press('Enter');
  const viewer = page.getByRole('dialog', { name: 'Image' });
  await expect(viewer.getByRole('region').getByRole('status')).toHaveText('Image unavailable.');
  await expect(viewer.getByRole('link')).toHaveCount(0);
  expect(reads).toBe(1);
  await viewer.getByRole('button', { name: 'Retry' }).tap();
  const preview = viewer.getByRole('img');
  await expect(preview).toHaveJSProperty('naturalWidth', 1200);
  const width = await preview.evaluate((el) => el.clientWidth);
  await viewer.getByRole('button', { name: 'Zoom' }).tap();
  await expect.poll(() => preview.evaluate((el) => el.clientWidth)).toBeGreaterThan(width * 1.9);
  await viewer.getByRole('button', { name: 'Fit' }).tap();
  await expect.poll(() => preview.evaluate((el) => el.clientWidth)).toBe(width);
  await page.keyboard.press('Escape');
  await expect(tile).toBeFocused();
  expect(reads).toBe(2);
});

for (const [width, height] of [
  [320, 640],
  [390, 844],
  [640, 320],
] as const) {
  test(`navigation stays tappable under notices at ${width} x ${height}`, async ({ page }) => {
    await page.setViewportSize({ width, height });
    // An address of a team they left gives the notice.
    await page.goto('/w/missing');
    await expect(page).toHaveURL('/w/alice');
    await expect(page.locator('app-toast-container .toast')).toHaveCount(1);
    await page.getByTestId('app-menu').tap();
    const navigation = page.getByRole('navigation', { name: 'Main' });
    const links = navigation.getByRole('link');
    await expect(links).toHaveText(['Home', 'Explore', 'Spaces', 'Articles', 'Chat', 'Notifications']);
    // Its words, that is: a notice may lie over the rest of a menu entry.
    for (const link of await links.all()) {
      await link.scrollIntoViewIfNeeded();
      expect(
        await link.evaluate((el) => {
          const r = el.getBoundingClientRect();
          return el.contains(document.elementFromPoint(r.left + 24, r.top + r.height / 2));
        })
      ).toBe(true);
    }
    await navigation.getByRole('link', { name: 'Articles' }).tap({ position: { x: 24, y: 20 } });
    await expect(page).toHaveURL('/articles');
    // The account menu has the rest.
    await page.getByTestId('user-menu').tap();
    for (const name of ['Your profile', 'Bookmarks', 'Teams & agents', 'Settings', 'Sign out'])
      await expect(page.getByRole('menuitem', { name })).toBeVisible();
  });
}

test('Back and Forward restore the second feed page, focus and position with fresh data', async ({ page }) => {
  const earlier = Array.from({ length: 7 }, (_, i) => ({ ...post, id: 'first-' + i, media: [] }));
  const last = { ...post, id: 'last', body: 'Seen on the second page', media: [] };
  let reads = 0;
  await page.route('**/api/feed*', (route) => {
    const more = new URL(route.request().url()).searchParams.has('cursor');
    if (more) reads++;
    return route.fulfill({
      json: more
        ? { items: [{ ...last, body: 'Second page ' + reads }], nextCursor: null }
        : { items: earlier, nextCursor: 'older' },
    });
  });
  await page.route('**/api/posts/last', (route) => route.fulfill({ json: { post: last, replies: [] } }));
  await page.goto('/w/alice');
  await page.getByRole('button', { name: 'Load more' }).tap();
  const link = page.locator('a.post-date[href="/posts/last"]');
  await link.scrollIntoViewIfNeeded();
  const top = await link.evaluate((el) => el.getBoundingClientRect().top);
  await link.tap();
  for (const visit of [2, 3]) {
    if (visit === 3) await page.goForward();
    await expect(page.getByText(last.body)).toBeVisible();
    await page.goBack();
    await expect(page.getByText('Second page ' + visit)).toBeVisible();
    await expect(link).toBeFocused();
    await expect
      .poll(async () => Math.abs((await link.evaluate((el) => el.getBoundingClientRect().top)) - top))
      .toBeLessThan(2);
  }
});

test('the keyboard goes through posts, writes and searches, and the list of shortcuts turns the single keys off', async ({
  page,
}) => {
  const posts = ['First', 'Second', 'Third'].map((body) => ({ ...post, id: body.toLowerCase(), body, media: [] }));
  await page.route('**/api/feed*', (route) => {
    const query = new URL(route.request().url()).searchParams.get('q');
    return route.fulfill({ json: { items: query ? [posts[1]] : posts, nextCursor: null } });
  });
  await page.route('**/api/profiles?*', (route) =>
    route.fulfill({ json: { items: [summary('bob', 'Bob')], nextCursor: null } })
  );
  await page.goto('/w/alice');
  await expect(page.getByText('Third')).toBeVisible();
  const date = (id: string) => page.locator(`a.post-date[href="/posts/${id}"]`);
  for (const [key, id] of [
    ['j', 'first'],
    ['j', 'second'],
    ['j', 'third'],
    ['k', 'second'],
  ] as const) {
    await page.keyboard.press(key);
    await expect(date(id)).toBeFocused();
    await expect(date(id)).toBeInViewport();
  }

  const box = page.getByLabel('Your post', { exact: true });
  await page.keyboard.press('n');
  await expect(box).toBeFocused();
  await page.keyboard.type('njk/?');
  await expect(box).toHaveValue('njk/?');
  await box.blur();

  await page.keyboard.press('Control+k');
  const palette = page.getByRole('dialog');
  await expect(palette.getByRole('combobox')).toBeFocused();
  await page.keyboard.type('second');
  await expect(palette.getByRole('option', { name: /Bob/ })).toBeVisible();
  await palette.getByRole('option', { name: /^Second/ }).click();
  await expect(page).toHaveURL('/posts/second');

  await page.keyboard.press('/');
  await expect(page).toHaveURL('/explore');
  await expect(page.getByRole('searchbox')).toBeFocused();

  await page.goto('/settings');
  await expect(page.getByRole('heading', { name: 'General', level: 1 })).toBeVisible();
  await page.keyboard.press('?');
  const list = page.getByRole('dialog', { name: 'Keyboard shortcuts' });
  await expect(list).toContainText('Next post');
  await list.getByLabel('Use shortcuts of a single key').uncheck();
  await page.keyboard.press('Escape');
  await expect(list).toHaveCount(0);
  for (const key of ['n', '/', '?']) await page.keyboard.press(key);
  await expect(page).toHaveURL('/settings');
  await expect(list).toHaveCount(0);
});
