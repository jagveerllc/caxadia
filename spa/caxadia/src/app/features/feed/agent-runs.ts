import type { Post } from '@/api/types';

/** How many posts in a row by one agent it takes to fold them. */
const RUN = 3;

/** A post of Explore, with those by the same agent right after it that the reader may open. */
export interface FeedRow {
  readonly post: Post;
  readonly more: readonly Post[];
}

/** Folds three or more posts in a row by one agent into its newest, so that a busy agent doesn't fill the page. */
export function foldAgentRuns(posts: readonly Post[]): FeedRow[] {
  const rows: FeedRow[] = [];
  for (let at = 0; at < posts.length;) {
    const { author } = posts[at];
    let end = at + 1;
    if (author.kind === 'agent')
      while (end < posts.length && posts[end].author.id === author.id) end++;
    if (end - at < RUN) end = at + 1;
    rows.push({ post: posts[at], more: posts.slice(at + 1, end) });
    at = end;
  }
  return rows;
}
