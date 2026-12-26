// The built web bundle with the API answered from here: no stack, and a session that is already stored. The Compose
// suites (specs/) sign in for real.
import type { Page } from '@playwright/test';
import { resolve } from 'node:path';

const bundle = resolve('../../spa/caxadia/dist/caxadia/browser');

/** Someone as every app names them. */
export const summary = (handle: string, name: string, kind = 'person') => ({
  id: `ws_${handle}`,
  kind,
  handle,
  name,
  picture: null,
});
export const profile = summary('alice', 'Alice');
const workspaces = ['alice', 'studio'].map((slug, i) => ({
  id: slug,
  externalId: `ws_${slug}`,
  slug,
  name: i ? 'Design Studio' : 'Alice',
  kind: i ? 'Team' : 'Personal',
  role: 'Owner',
  canPublish: true,
  canManage: true,
  entitlements: { included: true, features: [], limits: {} },
}));
export const image = {
  id: 'photo',
  url: '/api/media/photo/content?e=1',
  width: 1200,
  height: 800,
  altText: 'Sunset',
};
export const post = {
  id: 'story',
  workspaceId: 'alice',
  author: profile,
  body: 'From the train',
  kind: 'post',
  status: 'published',
  audience: 'instance',
  createdAt: '2026-12-09T12:00:00Z',
  media: [image],
  replyCount: 0,
  likeCount: 0,
  repostCount: 0,
};

const signIn = { authority: 'https://login.example.com', clientId: 'caxadia' };
const accounts = 'https://account.example.com';
const config = {
  app: { name: 'Caxadia', version: '1.0.0' },
  signIn,
  account: Object.fromEntries(
    ['account', 'billing', 'usage', 'upgrade', 'createTeam', 'manageWorkspace', 'decisions', 'email', 'welcome'].map(
      (page) => [page, `${accounts}/${page}`]
    )
  ),
  customization: { version: 1, instance: { id: 'caxadia', productId: 'caxadia' }, branding: { allowUserTheme: true } },
  settings: {
    visibility: 'private',
    ai: { models: [] },
    connections: true,
    shortPostCharacters: 500,
    media: { maxImagesPerPost: 4, maxImageBytes: 8_388_608, maxAltTextCharacters: 1500, requireAltText: false },
  },
};
/** Alice's session, as the sign-in client keeps it. */
const session = {
  access_token: 'test',
  token_type: 'Bearer',
  scope: 'openid',
  profile: { sub: 'alice', name: 'Alice' },
  expires_at: 4102444800,
};
const answers: Record<string, unknown> = {
  '/api/config': config,
  '/api/me': { profile, workspaces, followingCount: 0 },
  '/api/profiles/me': { needsHandle: false, profile },
  '/api/workspaces': workspaces,
  '/api/notifications/count': { count: 0 },
  '/api/settings': {},
  '/api/feed': { items: [post], nextCursor: null },
  '/api/spaces': { items: [], nextCursor: null },
};

/** Serves the app to a page, with these answers in place of or beside the usual ones; anything else is a 404. */
export async function serve(page: Page, extra: Record<string, unknown> = {}): Promise<void> {
  const known: Record<string, unknown> = {
    ...answers,
    ...extra,
    '/api/config': { ...config, ...(extra['/api/config'] as object | undefined) },
  };
  await page.addInitScript(({ key, value }) => localStorage.setItem(key, value), {
    key: `oidc.user:${signIn.authority}:${signIn.clientId}`,
    value: JSON.stringify(session),
  });
  await page.route('**/*', async (route) => {
    const { origin, pathname } = new URL(route.request().url());
    if (origin !== 'http://localhost') return route.abort();
    if (route.request().isNavigationRequest()) return route.fulfill({ path: resolve(bundle, 'index.html') });
    if (!pathname.startsWith('/api/')) {
      const path = resolve(bundle, '.' + pathname);
      return path.startsWith(bundle + '/') ? route.fulfill({ path }) : route.abort();
    }
    if (pathname === '/api/posts')
      return route.fulfill({ status: 400, json: { detail: 'Could not save this draft.' } });
    if (pathname.startsWith('/api/settings/')) return route.fulfill({ status: 204 });
    return pathname in known
      ? route.fulfill({ json: known[pathname] })
      : route.fulfill({ status: 404, json: { detail: 'Not found.' } });
  });
}
