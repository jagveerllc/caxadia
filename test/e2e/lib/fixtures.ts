// Browser fixtures: `as(user)` opens a new context signed in through the app's own PKCE flow (the Sign in button,
// the stand-in's form, the callback), `anonymous()` one that never signs in. Each test gets fresh contexts, closed after it.
import { test as base, expect, type Browser, type Page } from '@playwright/test';
import { ACCOUNTS, APP, type User } from './env.ts';

/** The not-found answer as a page shows it (ContentAccess.NotFound): not just any error banner, a 429 is one too. */
export const NOT_FOUND = 'Content was not found or is not available to you.';

/** Signs in from the app's sign-in page, as `username`. */
export async function throughAccounts(page: Page, username: string): Promise<void> {
  await page.getByRole('button', { name: 'Sign in' }).first().click();
  await page.waitForURL((url) => url.href.startsWith(ACCOUNTS));
  await page.getByLabel('Username').fill(username);
  await page.getByRole('button', { name: 'Sign in' }).click();
}

export async function signIn(browser: Browser, user: string, path = '/'): Promise<Page> {
  const context = await browser.newContext();
  const page = await context.newPage();
  await page.goto(`${APP}/signin`);
  await throughAccounts(page, user);
  await page.waitForURL((url) => url.href.startsWith(APP) && !/^\/(auth|signin)\b/.test(url.pathname), {
    timeout: 30_000,
  });
  await expect(page.getByTestId('user-menu')).toBeVisible({ timeout: 30_000 });
  // Settled before the spec acts: a post published while the feed's first load is still in flight is replaced by
  // that (older) page when it arrives (feed.page.ts load()).
  if (path !== '/') await open(page, path);
  else await page.waitForLoadState('networkidle');
  return page;
}

/** Navigates within the app and waits for its requests to settle. */
export async function open(page: Page, path: string): Promise<void> {
  await page.goto(APP + path);
  await page.waitForLoadState('networkidle');
}

/** The page shows the not-found banner (a thread, profile or article this viewer can't read). */
export const expectNotFoundBanner = (page: Page) => expect(page.locator('.banner.error')).toHaveText(NOT_FOUND);

/** The app bar's links to the main pages. */
export const mainNav = (page: Page) => page.getByRole('navigation', { name: 'Main' });

/** The post cards on the page whose text includes `text`. */
export const cards = (page: Page, text: string) => page.locator('app-post-card').filter({ hasText: text });

type Fixtures = {
  as: (user: User, path?: string) => Promise<Page>;
  anonymous: (path?: string) => Promise<Page>;
};

export const test = base.extend<Fixtures>({
  as: async ({ browser }, use) => {
    const pages: Page[] = [];
    await use(async (user, path) => {
      const page = await signIn(browser, user, path);
      pages.push(page);
      return page;
    });
    for (const page of pages) {
      await page.context().close();
    }
  },
  anonymous: async ({ browser }, use) => {
    const pages: Page[] = [];
    await use(async (path = '/') => {
      const context = await browser.newContext();
      const page = await context.newPage();
      pages.push(page);
      await open(page, path);
      return page;
    });
    for (const page of pages) {
      await page.context().close();
    }
  },
});

export { expect };
