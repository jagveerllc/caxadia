import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { HttpTestingController } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { describe, expect, it, vi } from 'vitest';
import type { Me } from '@/api/types';
import { Session } from '@/core/session';
import { WorkspaceService } from '@/core/workspaces';
import { Notifications } from '@jagveerllc/platform/notifications';
import { SingleKeys } from '@jagveerllc/platform/palette';
import {
  type PageTestingOptions,
  personalWorkspace,
  providePageTesting,
  settle,
  teamWorkspace,
  testProfile,
  testSession,
} from '@/features/testing';
import { AccountNotices } from './account-notices';
import { MainLayout } from './main-layout';

@Component({ template: '' })
class Blank {}

@Component({ template: '<label>Text<textarea id="post-body"></textarea></label>' })
class Home {}

@Component({
  template: `
    <label>Search<input id="explore-search" /></label>
    @for (id of ['1', '2', '3']; track id) {
      <article class="post-card"><a class="post-date" href="#" [id]="'post-' + id">Now</a></article>
    }
  `,
})
class Explore {}

async function render(options: PageTestingOptions & { me?: Me | null } = {}) {
  const session = testSession(options.me);
  TestBed.configureTestingModule({
    providers: [
      ...providePageTesting(options).providers,
      provideRouter([
        {
          path: '',
          component: AccountNotices,
          children: [
            { path: 'explore', component: Explore },
            { path: 'w/:slug', component: Home },
            { path: '**', component: Blank },
          ],
        },
      ]),
      { provide: Session, useValue: session },
      { provide: Notifications, useValue: { count: signal(3), watch: vi.fn() } },
    ],
  });
  const fixture = TestBed.createComponent(MainLayout);
  document.body.append(fixture.nativeElement);
  const open = async (url: string) => {
    await TestBed.inject(Router).navigateByUrl(url);
    fixture.detectChanges();
  };
  await open('/settings');
  return { fixture, session, open, page: fixture.nativeElement as HTMLElement };
}

const links = (page: HTMLElement) =>
  [...page.querySelectorAll<HTMLAnchorElement>('nav[aria-label="Main"] a')].map((link) => [
    link.textContent.replace(/\s+/g, ' ').trim(),
    link.getAttribute('href'),
  ]);

async function press(fixture: ComponentFixture<unknown>, testId: string) {
  const page = fixture.nativeElement as HTMLElement;
  page.querySelector<HTMLButtonElement>(`[data-testid="${testId}"]`)!.click();
  await fixture.whenStable();
}

describe('the page frame', () => {
  it('leads to the current workspace’s feed and says how much is new', async () => {
    const { page } = await render({ current: teamWorkspace.slug });
    expect(links(page)).toEqual([
      ['Home', '/w/studio'],
      ['Explore', '/explore'],
      ['Spaces', '/spaces'],
      ['Articles', '/articles'],
      ['Chat', '/w/studio/chat'],
      ['Notifications 3(3 new)', '/notifications'],
    ]);
  });

  it('gives someone who isn’t signed in Explore, and nothing to write with', async () => {
    const { page, session } = await render({
      signedIn: false,
      me: null,
      config: { settings: { visibility: 'public' } },
    });
    expect(links(page)[0]).toEqual(['Explore', '/explore']);
    expect(page.querySelector('[data-testid="sign-in"]')).not.toBeNull();
    expect(page.querySelector('[data-testid="write"]')).toBeNull();
    expect(session.init).not.toHaveBeenCalled();
    TestBed.inject(HttpTestingController).expectNone('/api/workspaces');
  });

  it('puts the focus on the post for Write, from any page and again on the same one', async () => {
    const { fixture, page } = await render();
    await press(fixture, 'write');
    expect(TestBed.inject(Router).url).toBe('/w/alice');
    const field = page.querySelector('#post-body');
    await vi.waitFor(() => expect(document.activeElement).toBe(field));
    (document.activeElement as HTMLElement).blur();
    await press(fixture, 'write');
    expect(document.activeElement).toBe(field);
  });

  it('puts the focus on Explore’s field for Search when nobody is signed in', async () => {
    const { fixture, page } = await render({ signedIn: false, me: null });
    await press(fixture, 'search');
    expect(TestBed.inject(Router).url).toBe('/explore');
    await vi.waitFor(() =>
      expect(document.activeElement).toBe(page.querySelector('#explore-search'))
    );
  });

  it('opens the search box with its commands for someone who is signed in', async () => {
    const { fixture, page } = await render();
    expect(page.querySelector('[data-testid="search"]')).toBeNull();
    await press(fixture, 'open-palette');
    const names = [...page.querySelectorAll('[role="option"]')].map((option) =>
      option.textContent.trim()
    );
    expect(names).toEqual(expect.arrayContaining(['Write a post', 'Explore', 'Bookmarks']));
  });

  describe('keys on their own', () => {
    const key = (name: string, target: Element = document.body, init: KeyboardEventInit = {}) => {
      const event = new KeyboardEvent('keydown', {
        key: name,
        bubbles: true,
        cancelable: true,
        ...init,
      });
      target.dispatchEvent(event);
      return event.defaultPrevented;
    };
    const focused = () => document.activeElement?.id;

    it('write, search and go through the posts', async () => {
      const { open } = await render();
      expect(key('n')).toBe(true);
      await vi.waitFor(() => expect(focused()).toBe('post-body'));
      expect(key('/', document.activeElement!)).toBe(false);
      expect(key('/')).toBe(true);
      await vi.waitFor(() => expect(focused()).toBe('explore-search'));
      await open('/explore');
      expect(key('j')).toBe(true);
      expect(focused()).toBe('post-1');
      key('j', document.activeElement!);
      key('j', document.activeElement!);
      expect(focused()).toBe('post-3');
      key('j', document.activeElement!);
      expect(focused()).toBe('post-3');
      key('k', document.activeElement!);
      expect(focused()).toBe('post-2');
    });

    it('do nothing with Ctrl, in a dialog, turned off, or for someone who isn’t signed in', async () => {
      const { open } = await render();
      await open('/explore');
      expect(key('j', document.body, { ctrlKey: true })).toBe(false);
      const dialog = document.body.appendChild(document.createElement('div'));
      dialog.setAttribute('aria-modal', 'true');
      expect(key('j')).toBe(false);
      dialog.remove();
      TestBed.inject(SingleKeys).turn(false);
      expect(key('j')).toBe(false);
      TestBed.inject(SingleKeys).turn(true);
      expect(key('j')).toBe(true);

      TestBed.resetTestingModule();
      await render({ signedIn: false, me: null });
      expect(key('/')).toBe(false);
    });
  });

  it('waits for a new account’s workspaces before loading its profile', async () => {
    const { fixture, session } = await render();
    session.init.mockClear();
    const workspaces = TestBed.inject(WorkspaceService);
    workspaces.markNotReady();
    fixture.detectChanges();
    await settle();
    expect(session.init).not.toHaveBeenCalled();
    workspaces.setWorkspaces([personalWorkspace]);
    fixture.detectChanges();
    expect(session.init).toHaveBeenCalled();
  });
});

describe('account notices', () => {
  it('tells a suspended person above every page, with the way to the decision', async () => {
    const { page } = await render({
      me: {
        profile: testProfile({ suspended: true }),
        workspaces: [personalWorkspace],
        followingCount: 0,
      },
      config: { account: { decisions: 'https://account.example.org/decisions' } },
    });
    const notice = page.querySelector('main [role="status"]')!;
    expect(notice.textContent).toContain('Your account is suspended');
    expect(notice.querySelector('a')?.href).toContain('https://account.example.org/decisions');
    expect(page.querySelector('[data-testid="write"]')).toBeNull();
  });

  it('says why the profile did not load, and tries again', async () => {
    const { fixture, page, session } = await render({ me: null });
    session.error.set('Could not reach the server.');
    fixture.detectChanges();
    const alert = page.querySelector('main [role="alert"]')!;
    expect(alert.textContent).toContain('Could not reach the server.');
    alert.querySelector('button')!.click();
    expect(session.refresh).toHaveBeenCalledOnce();
  });
});
