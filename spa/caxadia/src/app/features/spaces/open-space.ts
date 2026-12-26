import { Injectable, computed, inject, signal } from '@angular/core';
import { errorMessage, isNotFound } from '@jagveerllc/platform/http';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import type { Space } from '@/api/types';

/** The Space whose pages are open (`/s/:slug`), which they share. */
@Injectable()
export class OpenSpace {
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  readonly space = signal<Space | null>(null);
  readonly error = signal('');
  readonly notFound = signal(false);
  readonly busy = signal(false);
  /** Whether you are in it. */
  readonly joined = computed(() => isIn(this.space()));
  /** Whether you read what is written there. */
  readonly readable = computed(() => this.joined() || this.space()?.access === 'open');
  private slug = '';
  private invite: string | undefined;

  /** The code belongs to this Space only. Switching tabs in the Space keeps it in memory. */
  visit(slug: string, invite?: string): void {
    if (slug === this.slug && !invite) return;
    this.invite = invite;
    void this.load(slug);
  }

  get invited(): boolean {
    return !!this.invite;
  }

  /** Return to the invitation after signing in. The identity provider gets only the opaque state ID. */
  get signInReturn(): string | undefined {
    return this.invite ? `/s/${encodeURIComponent(this.slug)}#invite=${this.invite}` : undefined;
  }

  async load(slug = this.slug): Promise<void> {
    const invite = this.invite;
    if (slug !== this.slug) this.space.set(null);
    this.slug = slug;
    this.notFound.set(false);
    await this.act(async () => {
      await this.session.init();
      if (slug !== this.slug || invite !== this.invite) return;
      const space = invite
        ? await this.api.get<Space>(this.path(), {}, { 'X-Caxadia-Invite': invite })
        : await this.api.get<Space>(this.path());
      if (slug === this.slug && invite === this.invite) {
        this.space.set(space);
        if (isIn(space)) this.invite = undefined;
      }
    });
  }

  /** `/spaces/{slug}`, and what is below it. */
  path(below = ''): string {
    return `/spaces/${encodeURIComponent(this.slug)}${below}`;
  }

  /** Joins it, or asks to. Answers whether that worked. */
  join(): Promise<boolean> {
    const slug = this.slug;
    return this.act(async () => {
      const space = await this.api.put<Space>(this.path('/membership'), { invite: this.invite });
      if (slug !== this.slug) return;
      this.invite = undefined;
      this.space.set(space);
    });
  }

  leave(): Promise<boolean> {
    return this.act(async () => {
      await this.api.delete(this.path('/membership'));
      this.space.set(await this.api.get<Space>(this.path()));
    });
  }

  restore(): Promise<boolean> {
    return this.act(async () => this.space.set(await this.api.post<Space>(this.path('/restore'))));
  }

  private async act(what: () => Promise<void>): Promise<boolean> {
    this.busy.set(true);
    this.error.set('');
    try {
      await what();
      return true;
    } catch (e) {
      // Whoever leaves one that people join by its link doesn't see it any more.
      this.notFound.set(isNotFound(e));
      if (this.notFound()) this.space.set(null);
      else this.error.set(errorMessage(e));
      return false;
    } finally {
      this.busy.set(false);
    }
  }
}

export function isIn(space: Space | null): boolean {
  return space?.role === 'member' || space?.role === 'moderator';
}

/** Who reads it and how people get in, in one line. */
export function accessText(space: Pick<Space, 'access'>): string {
  switch (space.access) {
    case 'open':
      return 'Everyone can read it and join';
    case 'request':
      return 'Only members read it. A moderator lets people in';
    case 'invite':
      return 'Only members read it. People find it and join only with its link';
  }
}

export function memberText(space: Pick<Space, 'memberCount'>): string {
  return space.memberCount === 1 ? '1 member' : `${space.memberCount} members`;
}
