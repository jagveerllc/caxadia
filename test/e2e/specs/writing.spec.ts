// Editing a short post in the app (text, images, alt text) and its edit history, who can reply or quote after publishing,
// deleting a post to write it again, reactions sent twice, drafts, threads and schedules (the composer, the drafts page, the
// job), comments on a team's draft, and the article editor's unsaved-changes prompt and recovery copy.
import { type Page } from '@playwright/test';
import { sleep } from '../lib/api.ts';
import { localTime } from '../lib/dates.ts';
import { cards, expect, open, test } from '../lib/fixtures.ts';
import { png } from '../lib/images.ts';
import { createTeam, marker, people, type Feed, type Post } from '../lib/people.ts';

type Version = { number: number; actor: { handle: string } | null; body: string; imageCount: number };
type Threaded = Post & { thread: Post[] };
type Post2 = Post & { publishAt?: string | null; scheduleProblem?: string | null; editedAt?: string | null };

async function menu(page: Page, text: string, item: string): Promise<void> {
  const card = cards(page, text).first();
  await card.locator('summary[aria-label="Post actions"]').click();
  await card.locator('.menu-panel').getByRole('button', { name: item }).click();
}

test('an author edits a post’s text and alt text in place; readers open its history from "Edited"', async ({ as }) => {
  const { alice, bob } = await people();
  const media = await alice.api.upload('POST', '/media', png(40, 20), { altText: 'A first description' });
  const first = marker('first');
  const post = await alice.post(`Before ${first}`, { mediaIds: [media.body.id] });

  const page = await as('alice', `/posts/${post.id}`);
  await menu(page, first, 'Edit post');
  const field = page.locator(`#edit-body-${post.id}`);
  await expect(field).toBeFocused();
  await expect(field).toHaveValue(`Before ${first}`);
  const second = marker('second');
  await field.fill(`After ${second}`);
  await page.getByLabel('Describe image 1').fill('A better description');
  await page.locator('app-post-editor').getByRole('button', { name: 'Save' }).click();
  const card = cards(page, second).first();
  await expect(card.locator('.post-body')).toContainText(`After ${second}`);
  await expect(card.getByRole('button', { name: 'Edited', exact: true })).toBeVisible();
  await expect(card.locator('app-media-grid img')).toHaveAttribute('alt', 'A better description');

  // The API keeps both versions; who saved them only for the post's editors.
  const mine = await alice.api.ok<{ items: Version[] }>('GET', `/posts/${post.id}/revisions`);
  expect(mine.items.map((v) => [v.number, v.body, v.imageCount, v.actor?.handle])).toEqual([
    [2, `After ${second}`, 1, 'alice'],
    [1, `Before ${first}`, 1, 'alice'],
  ]);
  const theirs = await bob.api.ok<{ items: Version[] }>('GET', `/posts/${post.id}/revisions`);
  expect(theirs.items.map((v) => v.actor)).toEqual([null, null]);

  const reader = await as('bob', `/posts/${post.id}`);
  await cards(reader, second).first().getByRole('button', { name: 'Edited', exact: true }).click();
  const dialog = reader.getByRole('dialog', { name: 'Edit history' });
  await expect(dialog.locator('li')).toHaveCount(2);
  await expect(dialog.locator('li').first()).toContainText('Current version');
  await expect(dialog.locator('li').nth(1)).toContainText(`Before ${first}`);
  await expect(dialog.getByText(/^by /)).toHaveCount(0);
  await reader.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
});

test('an unsent post survives a reload until it is sent', async ({ as }) => {
  const page = await as('alice', '/');
  const box = page.getByLabel('Your post', { exact: true });
  const text = marker('unsent');
  await box.fill(text);
  await page.reload();
  await expect(box).toHaveValue(text);
  await page.getByRole('button', { name: 'Post', exact: true }).click();
  await expect(cards(page, text)).toHaveCount(1);
  await page.reload();
  await expect(cards(page, text)).toHaveCount(1);
  await expect(box).toHaveValue('');
});

test('a post to the wrong audience is deleted and written again', async ({ as }) => {
  const { alice, bob, mallory } = await people();
  const team = await createTeam(alice, 'rewrite', [[bob]]);
  const text = marker('wrong audience');
  const { id } = await alice.post(text, { audience: 'team', teamId: team.id });
  const page = await as('alice', '/');
  await menu(page, text, 'Delete and rewrite');
  await cards(page, text).getByRole('button', { name: 'Delete and rewrite' }).last().click();
  const box = page.getByLabel('Your post', { exact: true });
  await expect(box).toBeFocused();
  await expect(box).toHaveValue(text);
  await expect(cards(page, text)).toHaveCount(0);
  await page.getByText(/can see and reply/).click();
  await expect(page.getByLabel('Who can see it').locator('option:checked')).toContainText(team.name);
  await page.getByLabel('Who can see it').selectOption('');
  await box.press('Control+Enter');
  await expect(cards(page, text)).toHaveCount(1);

  expect((await alice.api.get(`/posts/${id}`)).status).toBe(404);
  const found = await mallory.api.ok<Feed>('GET', `/feed?q=${encodeURIComponent(text)}`);
  expect(found.items.map((p) => [p.body, p.audience])).toEqual([[text, 'instance']]);
});

test('a post on a team page is written again on the Home of whoever wrote it', async ({ as }) => {
  const { alice, bob } = await people();
  const team = await createTeam(alice, 'rewrite-there', [[bob]]);
  const text = marker('wrong place');
  await alice.post(text, { audience: 'team', teamId: team.id });
  const page = await as('alice', `/w/${team.slug}/conversations`);
  await menu(page, text, 'Delete and rewrite');
  await cards(page, text).getByRole('button', { name: 'Delete and rewrite' }).last().click();
  const box = page.getByLabel('Your post', { exact: true });
  await expect(page).toHaveURL(new RegExp(`/w/(?!${team.slug})[^/]+$`));
  await expect(box).toBeFocused();
  await expect(box).toHaveValue(text);
});

test('an author turns replies off after publishing; a reply is then refused', async ({ as }) => {
  const { alice, bob } = await people();
  const text = marker('policies');
  const post = await alice.post(text);
  const page = await as('alice', `/posts/${post.id}`);
  await menu(page, text, 'Who can reply or quote');
  const dialog = page.getByRole('dialog', { name: 'Who can reply or quote' });
  await dialog.getByLabel('Who can reply').selectOption('nobody');
  await dialog.getByLabel('Who can quote').selectOption('nobody');
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(dialog).toBeHidden();
  await expect(page.getByText('Replies to this conversation are turned off.')).toBeVisible();

  const reply = await bob.tryPost(marker('reply'), { replyToId: post.id });
  expect(reply.status).toBe(403);
  const quote = await bob.tryPost(marker('quote'), { quoteOfId: post.id });
  expect(quote.status).toBe(403);
  // The content didn't change, so it isn't "Edited".
  const after = await alice.api.ok<{ post: Post2 }>('GET', `/posts/${post.id}`);
  expect(after.post.editedAt ?? null).toBeNull();
});

test('a reaction sent twice at once is one reaction and one notification', async () => {
  const { alice, carol } = await people();
  const post = await alice.post(marker('double'));
  const [a, b] = await Promise.all([
    carol.api.request('PUT', `/posts/${post.id}/like`),
    carol.api.request('PUT', `/posts/${post.id}/like`),
  ]);
  expect([a.status, b.status]).toEqual([204, 204]);
  const { post: liked } = await alice.api.ok<{ post: Post }>('GET', `/posts/${post.id}`);
  expect(liked.likeCount).toBe(1);
  const notes = await alice.notifications({ kind: 'like', limit: 50 });
  expect(notes.items.filter((n) => n.postId === post.id).map((n) => n.group?.count)).toEqual([1]);
  // Taking it back twice is fine too.
  await carol.react(post.id, 'like', false);
  await carol.react(post.id, 'like', false);
});

test('an article draft scheduled from the editor shows in the drafts list; cancelling keeps it a draft', async ({
  as,
}) => {
  const { alice } = await people();
  const title = `Scheduled ${marker('t')}`;
  const draft = await alice.post(marker('body'), { kind: 'article', title, status: 'draft' });
  const page = await as('alice', `/articles/${draft.id}/edit`);
  await page.locator('.editor-actions').getByRole('button', { name: 'Schedule' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Date and time').fill('2099-01-01T09:00');
  // The server refuses more than a year ahead, and the page says so.
  await dialog.getByRole('button', { name: 'Schedule' }).click();
  await expect(page.locator('.banner.error')).toContainText('at most a year ahead');
  const soon = new Date(Date.now() + 3 * 24 * 60 * 60 * 1000);
  await page.locator('.editor-actions').getByRole('button', { name: 'Schedule' }).click();
  await dialog.getByLabel('Date and time').fill(localTime(soon));
  await dialog.getByRole('button', { name: 'Schedule' }).click();
  await expect(page.locator('.schedule-banner')).toContainText('Scheduled to publish');
  const { post: scheduled } = await alice.api.ok<{ post: Post2 }>('GET', `/posts/${draft.id}`);
  expect(scheduled.status).toBe('draft');
  expect(Math.abs(Date.parse(scheduled.publishAt!) - soon.getTime())).toBeLessThan(60_000);

  await open(page, '/articles');
  await page.getByRole('link', { name: 'Drafts', exact: true }).click();
  await expect(cards(page, title).first().locator('.draft-label')).toContainText('Scheduled for');

  await open(page, `/articles/${draft.id}/edit`);
  await page.locator('.schedule-banner').getByRole('button', { name: 'Cancel schedule' }).click();
  await expect(page.locator('.schedule-banner')).toBeHidden();
  const { post: unscheduled } = await alice.api.ok<{ post: Post2 }>('GET', `/posts/${draft.id}`);
  expect(unscheduled.status).toBe('draft');
  expect(unscheduled.publishAt ?? null).toBeNull();
});

test('a thread is saved as a draft, changed, scheduled and published in one go', async ({ as }) => {
  const { alice, bob } = await people();
  const [first, second, third] = [marker('one'), marker('two'), marker('three')];
  const page = await as('alice', '/');
  const composer = page.locator('app-composer').first();
  await composer.getByLabel('Your post', { exact: true }).fill(first);
  await composer.getByRole('button', { name: 'Add another post' }).click();
  await expect(composer.getByLabel('Post 2 of the thread')).toBeFocused();
  await page.keyboard.type(second);
  await composer.getByRole('button', { name: 'Save draft' }).click();
  await composer.getByRole('link', { name: 'See your drafts' }).click();

  const draft = cards(page, first).first();
  await expect(draft.locator('.draft-label')).toHaveText('Draft');
  await expect(draft).toContainText(second);
  await menu(page, first, 'Edit post');
  const editor = page.locator('app-post-editor');
  await editor.getByRole('button', { name: 'Add another post' }).click();
  await editor.getByLabel('Post 3 of the thread').fill(third);
  await editor.getByRole('button', { name: 'Schedule' }).click();
  const soon = new Date(Date.now() + 3 * 24 * 60 * 60 * 1000);
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Date and time').fill(localTime(soon));
  await dialog.getByRole('button', { name: 'Schedule' }).click();
  await expect(draft.locator('.draft-label')).toContainText('Scheduled for');
  await expect(draft).toContainText(third);
  // Nobody else has any of it.
  const drafts = await alice.api.ok<Feed>('GET', '/drafts');
  const saved = drafts.items.find((post) => post.body === first) as Threaded;
  expect(saved.thread.map((post) => post.body)).toEqual([second, third]);
  for (const post of [saved, ...saved.thread])
    expect((await bob.api.request('GET', `/posts/${post.id}`)).status).toBe(404);

  await menu(page, first, 'Edit post');
  await editor.getByRole('button', { name: 'Post', exact: true }).click();
  await expect(cards(page, first)).toHaveCount(0);

  // A reader's feed has the first post, which leads to the others.
  const reader = await as('bob', '/explore');
  await expect(cards(reader, second)).toHaveCount(0);
  await cards(reader, first).first().getByRole('link', { name: 'Show all 3 posts' }).click();
  const rest = reader.getByRole('list', { name: 'The rest of this thread' });
  await expect(rest.locator('app-post-card')).toHaveCount(2);
  await expect(rest).toContainText(third);
});

test('a scheduled article is published when its time comes', async () => {
  test.setTimeout(240_000);
  const { alice, bob } = await people();
  const title = `Due ${marker('t')}`;
  const publishAt = new Date(Date.now() + 5_000).toISOString();
  const created = await alice.api.ok<Post2>(
    'POST',
    '/posts',
    { authorId: alice.id, kind: 'article', title, body: marker('due'), status: 'draft', publishAt },
    201
  );
  expect(created.status).toBe('draft');
  // Readers don't see the schedule, or the draft.
  expect((await bob.api.request('GET', `/posts/${created.id}`)).status).toBe(404);

  let post: Post2 | null = null;
  for (let i = 0; i < 40; i++) {
    post = (await alice.api.ok<{ post: Post2 }>('GET', `/posts/${created.id}`)).post;
    if (post.status === 'published') break;
    await sleep(5_000);
  }
  expect(post?.status).toBe('published');
  expect(post?.publishAt ?? null).toBeNull();
  expect(post?.scheduleProblem ?? null).toBeNull();
  expect((await bob.api.request('GET', `/posts/${created.id}`)).status).toBe(200);
});

test('the article editor asks before a reload loses changes and offers them back after it', async ({ as }) => {
  const { alice } = await people();
  const title = `Recover ${marker('t')}`;
  const draft = await alice.post('Saved words', { kind: 'article', title, status: 'draft' });
  const page = await as('alice', `/articles/${draft.id}/edit`);
  const unsaved = marker('unsaved');
  await page.locator('#article-body').fill(`Saved words and ${unsaved}`);
  // The copy is kept a second after typing stops.
  await page.waitForTimeout(1_500);

  const prompts: string[] = [];
  page.on('dialog', (dialog) => {
    prompts.push(dialog.type());
    void dialog.accept();
  });
  await page.reload();
  expect(prompts).toEqual(['beforeunload']);

  const banner = page.locator('.recovery-banner');
  await expect(banner).toContainText('weren’t saved');
  await expect(page.locator('#article-body')).toHaveValue('Saved words');
  await banner.getByRole('button', { name: 'Restore them' }).click();
  await expect(page.locator('#article-body')).toHaveValue(`Saved words and ${unsaved}`);
  await page.getByRole('button', { name: 'Save draft' }).click();
  await expect(page.getByText('Draft saved.')).toBeVisible();

  // Saved: nothing is offered next time.
  await open(page, `/articles/${draft.id}/edit`);
  await expect(page.locator('#article-body')).toHaveValue(`Saved words and ${unsaved}`);
  await expect(page.locator('.recovery-banner')).toBeHidden();
});

test('a team talks about a draft before it is published', async ({ as }) => {
  const { alice, bob } = await people();
  const team = await createTeam(alice, 'drafting', [[bob]]);
  const words = marker('plan');
  const draft = await alice.post(words, { as: team.externalId, status: 'draft' });

  const page = await as('alice', '/drafts');
  await cards(page, words).first().getByRole('link', { name: 'Comment' }).click();
  await expect(page).toHaveURL(new RegExp(`/posts/${draft.id}$`));
  const comments = page.locator('app-draft-comments');
  await comments.getByLabel('Your comment').pressSequentially(`Ready, @${bob.handle.slice(0, 5)}`);
  await page.getByRole('option').filter({ hasText: bob.handle }).click();
  await comments.getByRole('button', { name: 'Comment', exact: true }).click();
  await expect(comments.locator('li')).toContainText(`Ready, @${bob.handle}`);

  const reader = await as('bob', '/notifications');
  await reader
    .getByRole('link', { name: `${alice.displayName} commented on a draft.` })
    .first()
    .click();
  await expect(reader).toHaveURL(new RegExp(`/posts/${draft.id}$`));
  const answers = reader.locator('app-draft-comments');
  await answers.getByLabel('Your comment').fill('Nearly');
  await answers.getByRole('button', { name: 'Comment', exact: true }).click();
  await expect(answers.locator('li')).toHaveCount(2);
  await expect(answers.locator('li').first().getByRole('button')).toHaveCount(0);
  await open(reader, '/drafts');
  await expect(cards(reader, words).first().getByRole('link', { name: '2 comments' })).toBeVisible();

  await bob.api.ok('PATCH', `/posts/${draft.id}`, { status: 'published' });
  await open(page, `/posts/${draft.id}`);
  await expect(page.getByRole('heading', { name: 'Replies' })).toBeVisible();
  await expect(comments).toHaveCount(0);
});
