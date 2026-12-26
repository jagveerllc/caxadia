import type { Audience, Post } from '@/api/types';

/** Only server responses decide publication state. Draft text may still have local edits. */
export function editorState(post: Post) {
  const published = post.status === 'published';
  return {
    published,
    waiting: post.status === 'waiting',
    audienceLocked: published || !!post.publishedAt,
    publishAt: published ? null : (post.publishAt ?? null),
    scheduleProblem: published ? null : (post.scheduleProblem ?? null),
    version: post.updatedAt,
    audience: (post.audience === 'team' ? 'team' : 'instance') as Audience, // Never in a Space
    title: post.title ?? '',
    body: post.body,
    images: post.media ?? [],
  };
}
