import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { StubAuthProvider, provideTestApp } from '@jagveerllc/platform/testing';
import { Api } from './api';
import type { Me } from '@/api/types';
import { refusal } from '@/features/testing';
import { Session } from './session';

const alice: Me = {
  profile: {
    id: 'alice',
    handle: 'alice',
    name: 'Alice',
    picture: null,
    bio: null,
    kind: 'person',
    paidBadge: null,
    following: false,
  },
  workspaces: [],
  followingCount: 0,
};

describe('Session (the signed-in profile)', () => {
  const get = vi.fn();
  let auth: StubAuthProvider;
  beforeEach(() => {
    get.mockReset().mockResolvedValue(alice);
    auth = new StubAuthProvider().signIn();
    TestBed.configureTestingModule({
      providers: [provideTestApp({ auth }), { provide: Api, useValue: { get } }],
    });
  });

  it('loads the profile once for everyone who asks', async () => {
    const session = TestBed.inject(Session);
    await Promise.all([session.init(), session.init()]);
    expect(get).toHaveBeenCalledExactlyOnceWith('/me');
    expect(session.profile()?.handle).toBe('alice');
    expect(session.loading()).toBe(false);
  });

  it('forgets a cached profile when a new identity arrives without a sign-out event', async () => {
    const session = TestBed.inject(Session);
    await session.init();
    auth.signIn({ sub: 'someone-else' });
    TestBed.tick();
    expect(session.me()).toBeNull();
    await session.init();
    expect(get).toHaveBeenCalledTimes(2);
  });

  it('asks for nothing when nobody is signed in', async () => {
    auth.logout();
    const session = TestBed.inject(Session);
    await session.refresh();
    expect(get).not.toHaveBeenCalled();
    expect(session.me()).toBeNull();
    expect(session.loading()).toBe(false);
  });

  it('clears a stale profile on a failed refresh', async () => {
    const session = TestBed.inject(Session);
    await session.refresh();
    get.mockRejectedValueOnce(refusal('Session expired', 401));
    await session.refresh();
    expect(session.me()).toBeNull();
    expect(session.error()).toBe('Session expired');
    await session.refresh();
    expect(session.me()?.profile.id).toBe('alice');
    expect(session.error()).toBe('');
  });

  it('leaves setup to workspace home and still reports other conflicts', async () => {
    const session = TestBed.inject(Session);
    get.mockRejectedValueOnce(
      new HttpErrorResponse({ status: 409, error: { type: 'account-not-ready' } })
    );
    await session.init();
    expect(session.error()).toBe('');
    expect(session.loading()).toBe(false);
    expect(session.me()).toBeNull();
    await session.refresh();
    expect(session.me()?.profile.id).toBe('alice');

    get.mockRejectedValueOnce(
      new HttpErrorResponse({ status: 409, error: { type: 'other', detail: 'Another conflict' } })
    );
    await session.refresh();
    expect(session.error()).toBe('Another conflict');
  });

  it('drops the profile when the person signs out and stays in the app', async () => {
    const session = TestBed.inject(Session);
    await session.refresh();
    auth.logout();
    TestBed.tick();
    expect(session.me()).toBeNull();
    expect(session.loading()).toBe(false);
  });

  it('ignores an older failed refresh after a newer one succeeds', async () => {
    let fail!: (reason: Error) => void;
    get.mockImplementationOnce(
      () =>
        new Promise((_, reject) => {
          fail = reject;
        })
    );
    const session = TestBed.inject(Session);
    const old = session.refresh();
    await Promise.resolve();
    await session.refresh();
    fail(new Error('Old request failed'));
    await old;
    expect(session.me()?.profile.id).toBe('alice');
    expect(session.error()).toBe('');
    expect(session.loading()).toBe(false);
  });

  it('cannot restore a signed-out session from a late response', async () => {
    let resolve!: (value: Me) => void;
    get.mockImplementationOnce(
      () =>
        new Promise<Me>((done) => {
          resolve = done;
        })
    );
    const session = TestBed.inject(Session);
    const pending = session.refresh();
    await Promise.resolve();
    auth.logout();
    await session.refresh();
    resolve(alice);
    await pending;
    expect(session.me()).toBeNull();
  });
});
