/**
 * Test helpers for Caxadia's pages. Not imported by application code.
 */
import { HttpErrorResponse } from '@angular/common/http';
import {
  EnvironmentProviders,
  Provider,
  WritableSignal,
  computed,
  inject,
  isSignal,
  provideEnvironmentInitializer,
  signal,
} from '@angular/core';
import { Workspaces } from '@jagveerllc/platform/shell';
import {
  StubAuthProvider,
  type TestSettings,
  provideTestApp,
  testWorkspace as sharedTestWorkspace,
} from '@jagveerllc/platform/testing';
import { vi } from 'vitest';
import type { Me, Post, Profile, Workspace } from '@/api/types';
import type { Settings } from '@/core/config';
import { WorkspaceService } from '@/core/workspaces';

// jsdom draws nothing, so it has none: here no post is ever on the screen. count-read.spec.ts has its own.
globalThis.IntersectionObserver ??= class {
  observe() {}
  disconnect() {}
} as unknown as typeof IntersectionObserver;

export type TestConfig = Omit<TestSettings, 'settings'> & {
  settings?: Partial<Omit<Settings, 'media'>> & { media?: Partial<Settings['media']> };
};

/** A private instance with everything on, and what the test changes. */
export function testConfig(config: TestConfig = {}): TestSettings {
  const settings: Settings = {
    visibility: 'private',
    ai: { models: [{ id: 'model-a', name: 'Model A', usageMultiplier: 1, default: true }] },
    connections: true,
    shortPostCharacters: 500,
    ...config.settings,
    media: {
      maxImagesPerPost: 4,
      maxImageBytes: 10_485_760,
      maxAltTextCharacters: 1000,
      requireAltText: false,
      ...config.settings?.media,
    },
  };
  return { app: { name: 'Caxadia', version: '1.0.0' }, ...config, settings };
}

/** A team workspace where the user is Owner, with no features and no limits. */
export function testWorkspace(overrides: Partial<Workspace> = {}): Workspace {
  const slug = overrides.slug ?? 'acme';
  return sharedTestWorkspace<Workspace>({
    name: 'Acme',
    kind: 'Team',
    createdAtUtc: '2026-10-31T00:00:00Z',
    externalId: `${slug}-profile`,
    canPublish: true,
    canManage: true,
    ...overrides,
    slug,
  });
}

export function testProfile(overrides: Partial<Profile> = {}): Profile {
  const id = overrides.id ?? 'alice';
  return {
    id,
    kind: 'person',
    handle: id,
    name: 'Alice',
    picture: null,
    bio: null,
    paidBadge: null,
    following: false,
    ...overrides,
  };
}

/** Alice's personal workspace: she publishes as herself. */
export const personalWorkspace: Workspace = testWorkspace({
  id: 'personal',
  slug: 'alice',
  name: 'Alice',
  kind: 'Personal',
  externalId: 'alice',
});

/** A team Alice owns: she publishes as its team profile. */
export const teamWorkspace: Workspace = testWorkspace({
  id: 'team',
  slug: 'studio',
  name: 'Design studio',
  externalId: 'team-profile',
});

export function testPost(id: string, overrides: Partial<Post> = {}): Post {
  return {
    id,
    author: testProfile(),
    workspaceId: personalWorkspace.id,
    body: `Body ${id}`,
    title: `Title ${id}`,
    kind: 'article',
    audience: 'instance',
    status: 'published',
    replyToId: null,
    createdAt: '2026-11-06T12:00:00Z',
    updatedAt: '2026-11-06T12:00:00Z',
    likeCount: 0,
    repostCount: 0,
    replyCount: 0,
    liked: false,
    reposted: false,
    bookmarked: false,
    canEdit: true,
    canDelete: overrides.canEdit ?? true,
    ...overrides,
  };
}

/** `Session` without its requests: Alice with her two workspaces, someone else, or nobody. */
export function testSession(
  me: Me | null | WritableSignal<Me | null> = {
    profile: testProfile(),
    workspaces: [personalWorkspace, teamWorkspace],
    followingCount: 1,
  }
) {
  const current = isSignal(me) ? me : signal(me);
  return {
    me: current,
    profile: computed(() => current()?.profile ?? null),
    loading: signal(false),
    error: signal(''),
    init: vi.fn().mockResolvedValue(undefined),
    refresh: vi.fn().mockResolvedValue(undefined),
    countFollow: vi.fn(),
    auth: {
      isAuthenticated: () => current() !== null,
      login: vi.fn().mockResolvedValue(undefined),
    },
  };
}

export interface PageTestingOptions {
  config?: TestConfig;
  workspaces?: Workspace[];
  current?: string;
  /** Signed in (the default) or an anonymous reader. */
  signedIn?: boolean;
}

/**
 * The real configuration, sign-in and workspaces around a page: someone signed in as Alice unless
 * `signedIn` is false, Alice's personal and team workspaces with the personal one current, and an
 * API the test controls.
 */
export function providePageTesting(options: PageTestingOptions = {}): {
  providers: (Provider | EnvironmentProviders)[];
  auth: StubAuthProvider;
} {
  const auth = new StubAuthProvider();
  if (options.signedIn !== false) auth.signIn({ sub: 'alice-sub', name: 'Alice' });
  const workspaces = options.workspaces ?? [personalWorkspace, teamWorkspace];
  const current = options.current ?? workspaces[0]?.slug;
  return {
    auth,
    providers: [
      provideTestApp({ auth, config: testConfig(options.config) }),
      { provide: Workspaces, useExisting: WorkspaceService },
      provideEnvironmentInitializer(() => {
        if (options.signedIn === false) return;
        const service = inject(WorkspaceService);
        service.setWorkspaces(workspaces);
        if (current) service.select(current);
      }),
    ],
  };
}

/** The API's refusal of a request, with what it tells the person. */
export function refusal(detail: string, status = 400): HttpErrorResponse {
  return new HttpErrorResponse({ status, error: { detail } });
}

/** Lets pending promise callbacks run. */
export async function settle(): Promise<void> {
  for (let i = 0; i < 5; i++) await Promise.resolve();
}

export function deferred<T>() {
  let resolve!: (value: T) => void;
  let reject!: (reason: unknown) => void;
  const promise = new Promise<T>((yes, no) => {
    resolve = yes;
    reject = no;
  });
  return { promise, resolve, reject };
}
