// Where the stack under test is. run.sh sets these; the defaults are its private-variant ports, so specs can be re-run
// against a stack kept with E2E_KEEP=1.
const env = (name: string, fallback: string) => (process.env[name] || fallback).replace(/\/$/, '');

export type Variant = 'private' | 'public';

/** `private` or `public`: the stack's Instance:Visibility (checked against /api/config by the instance spec). */
export const VARIANT: Variant = process.env['E2E_VARIANT'] === 'public' ? 'public' : 'private';
export const PUBLIC = VARIANT === 'public';
/** The app (the frontend's nginx); the API and /mcp are reached through it, as a browser does. */
export const APP = env('APP', 'http://localhost:17970');
export const API = `${APP}/api`;
/** The stand-in for Accounts (compose.e2e.yaml), which is also the issuer the browser and the API see. */
export const ACCOUNTS = env('ACCOUNTS', 'http://localhost:17972');

/** The people of the specs. */
export const USERS = ['alice', 'bob', 'carol', 'mallory', 'dave'] as const;
export type User = (typeof USERS)[number];
/** What the global setup calls the people. Their handles are their usernames. */
export const DISPLAY_NAMES: Record<User, string> = {
  alice: 'Alice',
  bob: 'Bob',
  carol: 'Carol',
  mallory: 'Mallory',
  dave: 'Dave',
};

for (const url of [APP, ACCOUNTS]) {
  const host = new URL(url).hostname;
  if (host !== 'localhost' && host !== '127.0.0.1') throw new Error(`The e2e suite only targets loopback: ${url}`);
}
