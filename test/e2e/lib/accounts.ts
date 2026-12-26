// What people do in Accounts: its stand-in's test API (README.md), and their tokens without the browser.
import type { Json } from './api.ts';
import { ACCOUNTS } from './env.ts';

/** A request to the stand-in's test API that must succeed. */
export async function inAccounts<T = Json>(method: string, path: string, body?: unknown): Promise<T> {
  const res = await fetch(`${ACCOUNTS}/test${path}`, {
    method,
    headers: body === undefined ? {} : { 'content-type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  const text = await res.text();
  if (!res.ok) throw new Error(`Accounts: ${method} ${path} → ${res.status}: ${text}`);
  return (text ? JSON.parse(text) : null) as T;
}

type Tokens = { accessToken: string; until: number };
const cache = new Map<string, Tokens>();

/** A current access token for the person. Their next one, after `renew`, carries their workspaces as they are now. */
export async function accessToken(username: string): Promise<string> {
  let current = cache.get(username);
  if (!current || current.until - Date.now() < 60_000) {
    await inAccounts('POST', '/people', { username });
    const json = await inAccounts<{ access_token: string; expires_in: number }>('POST', `/people/${username}/tokens`);
    current = { accessToken: json.access_token, until: Date.now() + json.expires_in * 1000 };
    cache.set(username, current);
  }
  return current.accessToken;
}

export function renew(username: string): void {
  cache.delete(username);
}

/** The decoded claims of a JWT (no signature check: the API does that; this reads what the token says). */
export function claims(jwt: string): Record<string, unknown> {
  return JSON.parse(Buffer.from(jwt.split('.')[1]!, 'base64url').toString('utf8')) as Record<string, unknown>;
}
