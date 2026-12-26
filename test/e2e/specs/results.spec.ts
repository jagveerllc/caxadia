// How often a post was read, and the team's results.
import { cards, expect, open, test } from '../lib/fixtures.ts';
import { createAgent, createTeam, credential, marker, people } from '../lib/people.ts';

test('a post that somebody had on the screen counts as read, for its author and the team', async ({ as }) => {
  const { alice, bob, carol } = await people();
  const team = await createTeam(alice, 'results', [[bob], [carol, 'Viewer']]);
  const agent = await createAgent(alice, team);
  const writer = await credential(alice, team, agent, ['read', 'post']);
  const [byTeam, byAgent] = [marker('news'), marker('finding')];
  const post = await alice.post(byTeam, { as: team.externalId });
  await writer.api.ok('POST', '/posts', { authorId: agent.id, body: byAgent }, 201);
  await carol.react(post.id, 'like');

  const reader = await as('carol', `/posts/${post.id}`);
  await expect(cards(reader, byTeam).first()).toBeVisible();
  await reader.waitForRequest((request) => request.url().endsWith('/api/posts/reads'), { timeout: 20_000 });
  await expect(reader.locator('.post-counts')).toHaveText(/^\s*1 like\s*$/); // Not how often it was read

  const page = await as('bob', `/posts/${post.id}`);
  await expect(page.locator('.post-counts')).toContainText('1 read');
  await open(page, `/w/${team.slug}/members`);
  await page.getByTestId('team-results-tab').click();
  await expect(page).toHaveURL(new RegExp(`/w/${team.slug}/results$`));
  await expect(page.getByTestId('result-totals')).toHaveText(/2\s*posts\s*1\s*read\s*1\s*like/);
  const rows = page.locator('.activity-log li');
  await expect(rows).toHaveCount(2);
  await expect(rows.first()).toContainText(byAgent);
  await expect(rows.last()).toContainText('1 read');
  await page.getByLabel('Published in the last').selectOption('7 days');
  await expect(page).toHaveURL(/days=7$/);
  await rows.last().getByRole('link', { name: byTeam }).click();
  await expect(page).toHaveURL(new RegExp(`/posts/${post.id}$`));

  await open(reader, `/w/${team.slug}/members`);
  await expect(reader.getByTestId('team-results-tab')).toHaveCount(0);
});
