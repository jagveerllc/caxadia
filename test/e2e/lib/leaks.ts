// Assertions shared by the leak specs.
import { expect } from '@playwright/test';
import { problemShape, type Api } from './api.ts';
import type { Post } from './people.ts';

export const MISSING = '00000000-0000-4000-8000-000000000000';

/** None of the posts' text, or their images' ids, appears in `text` (a response body, a page's HTML, a tool result). */
export function expectAbsent(text: string, posts: Post[], where: string): void {
  for (const post of posts) {
    if (post.body) expect(text, `${where} leaked ${post.id}`).not.toContain(post.body);
    for (const media of post.media ?? []) expect(text, `${where} leaked image ${media.id}`).not.toContain(media.id);
  }
}

/**
 * The post is not found for this actor, answered exactly like a post that doesn't exist: the same status and
 * ProblemDetails body (without its traceId), and never cacheable.
 */
export async function expectNotFound(api: Api, post: Post): Promise<void> {
  const [res, missing] = [await api.get(`/posts/${post.id}`), await api.get(`/posts/${MISSING}`)];
  expect(res.status, `${api.label} GET ${post.id}`).toBe(404);
  expect(problemShape(res.body), `${api.label} GET ${post.id}`).toEqual(problemShape(missing.body));
  expect(res.headers.get('cache-control')).toContain('no-store');
  expectAbsent(res.text, [post], `${api.label} GET ${post.id}`);
}

export async function expectReadable(api: Api, post: Post): Promise<Post> {
  const res = await api.get(`/posts/${post.id}`);
  expect(res.status, `${api.label} GET ${post.id}`).toBe(200);
  expect(res.body.post.body).toBe(post.body);
  return res.body.post as Post;
}

/** Every feed and search surface the actor has, as one text: the leak checks look for markers in it. */
export async function feedSurfaces(api: Api, posts: Post[], extra: string[] = []): Promise<string> {
  const paths = [
    '/feed?limit=50',
    '/feed?feed=discover&limit=50',
    '/feed?feed=following&limit=50',
    '/feed?feed=bookmarks&limit=50',
    '/feed?kind=article&limit=50',
    ...posts.map((p) => `/feed?q=${encodeURIComponent(p.body.slice(0, 40))}`),
    ...extra,
  ];
  const texts: string[] = [];
  for (const path of paths) {
    const res = await api.get(path);
    expect([200, 401], `${api.label} ${path}`).toContain(res.status);
    texts.push(res.text);
  }
  return texts.join('\n');
}
