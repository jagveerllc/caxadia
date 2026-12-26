// Data lifecycle: exports and their downloads, and what disappears when Accounts says that a person or a team is gone.
import { inflateRawSync } from 'node:zlib';
import { inAccounts } from '../lib/accounts.ts';
import { Api, appFetch, sleep } from '../lib/api.ts';
import { APP, PUBLIC } from '../lib/env.ts';
import { expect, test } from '../lib/fixtures.ts';
import { expectAbsent, expectNotFound, expectReadable, feedSurfaces } from '../lib/leaks.ts';
import { createAgent, createTeam, credential, marker, people, Person, suffix, type Post } from '../lib/people.ts';

const anonymous = Api.anonymous();
type Export = { id: string; kind: string; state: string; workspaceId: string | null; downloadUrl: string | null };

/** The export once the export job (every minute) has built it. */
async function built(person: Person, id: string): Promise<Export> {
  for (let attempt = 0; attempt < 45; attempt++) {
    const found = (await person.api.ok<{ items: Export[] }>('GET', '/me/exports')).items.find((e) => e.id === id);
    if (found && found.state !== 'pending') return found;
    await sleep(4_000);
  }
  throw new Error(`export ${id} is still pending`);
}

/** A download's raw bytes, as the requester (or someone else, or nobody) fetches it. */
async function download(person: Person | null, path: string) {
  const api = person?.api ?? anonymous;
  const authorization = await api.authorization();
  const res = await appFetch(APP + path, { headers: authorization ? { authorization } : {} });
  return { status: res.status, headers: res.headers, bytes: Buffer.from(await res.arrayBuffer()) };
}

/** The files of a ZIP (stored or deflated entries), by name, as text. */
function unzip(zip: Buffer): Map<string, string> {
  const end = zip.lastIndexOf(Buffer.from([0x50, 0x4b, 0x05, 0x06]));
  const count = zip.readUInt16LE(end + 10);
  let at = zip.readUInt32LE(end + 16);
  const files = new Map<string, string>();
  for (let i = 0; i < count; i++) {
    const method = zip.readUInt16LE(at + 10);
    const size = zip.readUInt32LE(at + 20);
    const [nameLength, extraLength, commentLength] = [
      zip.readUInt16LE(at + 28),
      zip.readUInt16LE(at + 30),
      zip.readUInt16LE(at + 32),
    ];
    const local = zip.readUInt32LE(at + 42);
    const name = zip.toString('utf8', at + 46, at + 46 + nameLength);
    const start = local + 30 + zip.readUInt16LE(local + 26) + zip.readUInt16LE(local + 28);
    const raw = zip.subarray(start, start + size);
    files.set(name, (method === 8 ? inflateRawSync(raw) : raw).toString('utf8'));
    at += 46 + nameLength + extraLength + commentLength;
  }
  return files;
}

// The server asks about teams every five minutes, so the team goes first and is looked at last.
let deletedTeam: Awaited<ReturnType<typeof deleteTeam>>;

test.beforeAll(async () => {
  deletedTeam = await deleteTeam();
});

async function deleteTeam() {
  const { alice, bob, mallory } = await people();
  const team = await createTeam(alice, 'deletedteam', [[bob]]);
  const agent = await createAgent(alice, team);
  const agentCredential = await credential(alice, team, agent, ['read', 'post']);
  const teamOnly = await bob.post(marker('teamonlygone'), { as: team.externalId, audience: 'team' });
  const teamPublic = await bob.post(marker('teampublicgone'), { as: team.externalId });
  const agentPost: Post = await agentCredential.api.ok(
    'POST',
    '/posts',
    { authorId: agent.id, body: marker('agentgone') },
    201
  );
  await expectReadable(bob.api, teamOnly);
  await expectReadable(mallory.api, teamPublic);
  await expectReadable(mallory.api, agentPost);

  await inAccounts('DELETE', `/workspaces/${team.externalId}`);
  await bob.refresh();
  expect(bob.workspaces.map((w) => w.id)).not.toContain(team.id);
  await expectNotFound(bob.api, teamOnly);
  return { team, agent, agentCredential, teamOnly, teamPublic, agentPost };
}

const allText = (files: Map<string, string>) =>
  [...files.entries()]
    .filter(([n]) => n.endsWith('.json'))
    .map(([, t]) => t)
    .join('\n');

test('exports: the account and team ZIPs hold what their requester may read, downloaded only by them', async ({
  as,
}) => {
  test.setTimeout(360_000);
  const { alice, bob, mallory } = await people();
  const team = await createTeam(alice, 'exported', [[bob]]);
  const own = await alice.post(marker('exportmine'));
  const teamOnly = await bob.post(marker('exportteam'), { as: team.externalId, audience: 'team' });
  const bobs = await bob.post(marker('exportbobs'));
  await alice.react(bobs.id, 'bookmark');
  await bob.react(own.id, 'bookmark');

  const account = await alice.api.ok<Export>('POST', '/me/exports', undefined, 202);
  expect((await alice.api.post('/me/exports')).status).toBe(409); // one at a time
  expect((await download(alice, `/api/me/exports/${account.id}/download`)).status).toBe(409); // not ready yet
  const ready = await built(alice, account.id);
  expect(ready.state).toBe('ready');
  const file = await download(alice, ready.downloadUrl!);
  expect(file.status).toBe(200);
  expect(file.headers.get('content-type')).toBe('application/zip');
  expect(file.headers.get('content-disposition')).toContain('attachment');
  expect(file.headers.get('cache-control')).toBe('no-store');
  const mine = unzip(file.bytes);
  expect(mine.get('posts.json')).toContain(own.body);
  expect(mine.get('reactions.json')).toContain(bobs.id);
  // Team-only content is only ever in the team's export, and bob's own post and bookmarks aren't alice's data.
  expect(allText(mine)).not.toContain(teamOnly.body);
  expect(allText(mine)).not.toContain(bobs.body);
  expect(mine.get('reactions.json')).not.toContain(own.id);

  // Nobody else downloads it: another person gets the not-found answer, and anonymous needs to sign in.
  expect((await download(bob, ready.downloadUrl!)).status).toBe(404);
  expect((await download(null, ready.downloadUrl!)).status).toBe(401);
  expect((await bob.api.ok<{ items: Export[] }>('GET', '/me/exports')).items.map((e) => e.id)).not.toContain(
    account.id
  );
  expect((await alice.notifications({ limit: 50 })).items.some((n) => n.kind === 'export_ready')).toBe(true);

  // The team's export is its Owners'.
  expect((await bob.api.post(`/workspaces/${team.slug}/exports`)).status).toBe(403);
  expect((await mallory.api.post(`/workspaces/${team.slug}/exports`)).status).toBe(404);
  const teamExport = await alice.api.ok<Export>('POST', `/workspaces/${team.slug}/exports`, undefined, 202);
  const teamReady = await built(alice, teamExport.id);
  const teams = unzip((await download(alice, teamReady.downloadUrl!)).bytes);
  expect(teams.get('posts.json')).toContain(teamOnly.body);
  expect(teams.get('members.json')).toContain(bob.handle);
  expect(allText(teams)).not.toContain(own.body);
  expect((await download(bob, teamReady.downloadUrl!)).status).toBe(404);

  // The settings pages list them, each with its download.
  const page = await as('alice', '/settings/export');
  await expect(
    page.getByRole('list', { name: 'Exports' }).getByRole('button', { name: 'Download' }).first()
  ).toBeVisible();
  await page.goto(`${APP}/w/${team.slug}/settings/export`);
  await expect(page.getByText(`A copy of ${team.name}, to keep.`)).toBeVisible();
  await expect(page.getByRole('list', { name: 'Exports' }).getByRole('button', { name: 'Download' })).toHaveCount(1);
});

/** Waits for the server to hear from Accounts: about people every half minute, about teams every five. */
const eventually = (done: () => Promise<unknown>) => expect(done).toPass({ timeout: 360_000, intervals: [5_000] });

test('an account deleted in Accounts: the person is refused at once, and what they wrote is erased', async () => {
  test.setTimeout(300_000);
  const { bob } = await people();
  const leaver = await new Person(`leaver-${suffix(5)}`).load();
  const post = await leaver.post(marker('deletedaccount'));
  await expectReadable(bob.api, post);
  await inAccounts('DELETE', `/people/${leaver.name}`);

  await eventually(() => expectNotFound(bob.api, post));
  expect((await bob.api.get(`/profiles/${leaver.handle}`)).status).toBe(404);
  expectAbsent(await feedSurfaces(bob.api, [post]), [post], 'bob after the account was deleted');
  if (PUBLIC) await expectNotFound(anonymous, post);
  // Their last token hasn't expired, and gets them nowhere.
  for (const path of ['/me', '/feed', '/workspaces']) {
    const res = await leaver.api.get(path);
    expect(res.status, path).toBe(403);
    expect(res.body.type, path).toBe('account-deleted');
  }
});

test('a team deleted in Accounts: its posts and its agent vanish, and its credentials stop', async () => {
  test.setTimeout(400_000);
  const { alice, bob, mallory } = await people();
  const { team, agent, agentCredential, teamOnly, teamPublic, agentPost } = deletedTeam;
  await eventually(() => expectNotFound(mallory.api, teamPublic));
  await expectNotFound(bob.api, teamOnly);
  await expectNotFound(mallory.api, agentPost);
  for (const handle of [team.slug, agent.handle])
    expect((await mallory.api.get(`/profiles/${handle}`)).status, handle).toBe(404);
  // The profiles go first, and the team's data with its agents' credentials a moment later.
  await eventually(async () => expect((await agentCredential.api.get('/feed')).status).toBe(401));
  await alice.refresh();
});
