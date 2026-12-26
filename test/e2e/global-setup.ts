// Once per run: every person gets a plain name in Accounts, signs in and posts something, without which nobody else could
// see their profile. Any block or mute that an interrupted earlier run left on a kept stack is removed.
import { expect } from '@playwright/test';
import { inAccounts } from './lib/accounts.ts';
import { DISPLAY_NAMES, USERS } from './lib/env.ts';
import { marker, Person, type Profile } from './lib/people.ts';

/** The app hears of a change in Accounts within half a minute. */
const HEARD = { timeout: 60_000 };

export default async function globalSetup(): Promise<void> {
  const people = await Promise.all(
    USERS.map(async (username) => {
      await inAccounts('POST', '/people', { username });
      await inAccounts('PATCH', `/profiles/${username}`, { name: DISPLAY_NAMES[username] });
      for (const other of USERS)
        if (other !== username) await inAccounts('DELETE', `/profiles/${username}/blocks/${other}`);
      const person = new Person(username);
      await expect.poll(async () => (await person.load()).displayName, HEARD).toBe(DISPLAY_NAMES[username]);
      await person.post(marker('hello'));
      return person;
    })
  );
  for (const person of people) {
    for (const other of people)
      await expect.poll(async () => (await person.api.get(`/profiles/${other.handle}`)).status, HEARD).toBe(200);
    const muted = await person.api.ok<{ items: Profile[] }>('GET', '/me/muted');
    for (const { handle } of muted.items) await person.relate(handle, 'mute', false);
  }
}
