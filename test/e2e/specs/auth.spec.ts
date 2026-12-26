// Sign-in: the app's authorization code + PKCE flow in the browser, signing out, and tokens that aren't Accounts'.
import { createHash } from 'node:crypto';
import { claims } from '../lib/accounts.ts';
import { Api } from '../lib/api.ts';
import { ACCOUNTS, APP, PUBLIC } from '../lib/env.ts';
import { expect, test } from '../lib/fixtures.ts';
import { people } from '../lib/people.ts';

const storedToken = () => {
  for (const key of Object.keys(localStorage))
    if (key.startsWith('oidc.user:'))
      return (JSON.parse(localStorage.getItem(key)!) as { access_token: string }).access_token;
  return null;
};

test('PKCE sign-in in the browser: S256 challenge, verifier on redemption, a human token, back to the page', async ({
  browser,
}) => {
  const { alice } = await people();
  const post = await alice.post(`Sign-in return target ${Date.now()}`);
  const page = await (await browser.newContext()).newPage();

  // Signed out, a private instance sends the visitor to sign in (remembering the page); a public one shows it.
  await page.goto(`${APP}/posts/${post.id}`);
  if (PUBLIC) {
    await expect(page.getByText(post.body)).toBeVisible();
  } else {
    await expect(page).toHaveURL(/\/signin\?returnUrl=/);
    await expect(page.getByText(post.body)).toHaveCount(0);
  }

  const authorizeRequest = page.waitForRequest((r) => r.url().startsWith(`${ACCOUNTS}/authorize?`));
  const tokenRequest = page.waitForRequest((r) => r.url() === `${ACCOUNTS}/token` && r.method() === 'POST');
  await page.getByRole('button', { name: 'Sign in' }).first().click();
  const authorizeUrl = new URL((await authorizeRequest).url());
  expect(authorizeUrl.searchParams.get('client_id')).toBe('caxadia');
  expect(authorizeUrl.searchParams.get('response_type')).toBe('code');
  expect(authorizeUrl.searchParams.get('redirect_uri')).toBe(`${APP}/auth/callback`);
  expect(authorizeUrl.searchParams.get('code_challenge_method')).toBe('S256');
  const challenge = authorizeUrl.searchParams.get('code_challenge')!;
  expect(challenge).toMatch(/^[A-Za-z0-9_-]{43}$/);

  await page.getByLabel('Username').fill('alice');
  await page.getByRole('button', { name: 'Sign in' }).click();

  const redemption = new URLSearchParams((await tokenRequest).postData() ?? '');
  expect(redemption.get('grant_type')).toBe('authorization_code');
  const verifier = redemption.get('code_verifier')!;
  expect(createHash('sha256').update(verifier).digest('base64url')).toBe(challenge);

  await expect(page.getByTestId('user-menu')).toBeVisible();
  await expect(page).toHaveURL(`${APP}/posts/${post.id}`);
  await expect(page.getByText(post.body)).toBeVisible();

  const token = await page.evaluate(storedToken);
  expect(token).toBeTruthy();
  const c = claims(token!);
  expect(c['iss']).toBe(ACCOUNTS);
  expect([c['aud']].flat()).toContain('caxadia');
  expect(c['caxadia_actor']).toBe('human');
  const me = await new Api('alice (browser token)', { bearer: token! }).ok('GET', '/me');
  expect(me.profile.id).toBe(alice.id);

  // Signing out forgets the token; a private instance is back at the sign-in page.
  await page.getByTestId('user-menu').click();
  await page.getByRole('menuitem', { name: 'Sign out' }).click();
  await expect(page.getByRole('button', { name: 'Sign in' }).first()).toBeVisible({ timeout: 30_000 });
  expect(page.url().startsWith(APP)).toBe(true);
  if (!PUBLIC) await expect(page).toHaveURL(/\/signin/);
  expect(await page.evaluate(storedToken)).toBeNull();
  await page.context().close();
});

test('invalid or tampered bearer tokens are 401 on the API and /mcp', async () => {
  const { alice } = await people();
  const real = (await alice.api.authorization())!.slice('Bearer '.length);
  const [header, payload] = real.split('.');
  const forged = `${header}.${payload}.${Buffer.from('not the signature').toString('base64url')}`;
  for (const bearer of ['not-a-token', forged, 'cax_not-a-real-credential']) {
    const api = new Api('forged', { bearer });
    expect((await api.get('/me')).status, bearer.slice(0, 12)).toBe(401);
    expect((await api.get('/feed')).status, bearer.slice(0, 12)).toBe(401);
    const mcp = await api.post(
      '//mcp',
      { jsonrpc: '2.0', id: 1, method: 'tools/list' },
      { accept: 'application/json, text/event-stream' }
    );
    expect(mcp.status, bearer.slice(0, 12)).toBe(401);
  }
});
