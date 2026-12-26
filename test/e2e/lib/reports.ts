// Reports go to Accounts, where moderators decide. These do both sides: a person's report through the API, and a
// moderator's decision, which the app reads from Accounts within half a minute.
import { expect } from '@playwright/test';
import { inAccounts } from './accounts.ts';
import type { Person, Post, Team } from './people.ts';

export type Decision = { kind: 'post' | 'profile' | 'agent'; itemId: string };

/** Files a report (204). `kind` is `profile` for people, teams and agents alike. */
export const report = (reporter: Person, kind: 'post' | 'profile', id: string, reason?: string) =>
  reporter.api.post('/reports', { kind, id, category: 'spam', reason });

export const aPost = (post: Post): Decision => ({ kind: 'post', itemId: post.id });
export const aPerson = (person: Person): Decision => ({
  kind: 'profile',
  itemId: person.workspaces.find((w) => w.kind === 'Personal')!.externalId,
});
export const aTeam = (team: Team): Decision => ({ kind: 'profile', itemId: team.externalId });

/** A moderator hides the items, or shows them again. Returns when the app has read the decision about the last one. */
export async function decide(items: Decision[], hidden: boolean, applied: () => Promise<boolean>): Promise<void> {
  for (const item of items) await inAccounts('POST', '/decisions', { ...item, hidden });
  await expect.poll(applied, { timeout: 60_000, intervals: [1_000] }).toBe(true);
}
