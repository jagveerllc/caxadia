import { Injectable, inject } from '@angular/core';
import { APP_CONFIG } from '@/core/config';
import type { Post } from '@/api/types';

/** The address to pass on for a post: its page for anyone where there is one, which link previews read, else the app's. */
@Injectable({ providedIn: 'root' })
export class PostLinks {
  private readonly open = inject(APP_CONFIG).settings.visibility === 'public';

  for(post: Post): string {
    const page = `/${post.kind === 'article' ? 'articles' : 'posts'}/${post.id}`;
    return (this.open && post.readUrl) || new URL(page, location.origin).href;
  }
}
