import { TestBed } from '@angular/core/testing';
import { signal } from '@angular/core';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { DeviceDrafts } from '@jagveerllc/platform/auth';
import { StubAuthProvider } from '@jagveerllc/platform/testing';
import { Announcer } from '@jagveerllc/platform/ui';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import { WorkspaceService } from '@/core/workspaces';
import {
  personalWorkspace,
  providePageTesting,
  teamWorkspace,
  testPost,
  testProfile,
  testSession,
} from '@/features/testing';
import type { Workspace } from '@/api/types';
import { Composer } from './index';

describe('composer audience and submission', () => {
  const post = vi.fn();
  let workspaces: WorkspaceService;
  let auth: StubAuthProvider;
  beforeEach(() => {
    localStorage.clear();
    post.mockReset().mockResolvedValue({ id: 'created' });
    const setup = providePageTesting({ current: teamWorkspace.slug });
    auth = setup.auth;
    TestBed.configureTestingModule({
      imports: [Composer],
      providers: [
        ...setup.providers,
        { provide: Api, useValue: { post } },
        { provide: Session, useValue: testSession() },
      ],
    });
    workspaces = TestBed.inject(WorkspaceService);
  });
  it('publishes as the selected workspace and says so', async () => {
    const fixture = TestBed.createComponent(Composer);
    fixture.componentInstance.draft().body = 'Hello';
    fixture.detectChanges();
    await fixture.whenStable();
    const identity = (fixture.nativeElement as HTMLElement).querySelector<HTMLSelectElement>(
      '#post-body-as'
    )!;
    expect(identity.labels?.[0].textContent).toBe('Post as');
    expect(identity.selectedOptions[0].textContent?.trim()).toBe('Design studio @studio');
    await fixture.componentInstance.publish();
    expect(post.mock.calls[0][1]).toMatchObject({ authorId: 'team-profile', audience: 'instance' });
  });
  it('posts on Ctrl+Enter and ⌘+Enter, and only what is complete', async () => {
    const fixture = TestBed.createComponent(Composer);
    fixture.detectChanges();
    const box = (fixture.nativeElement as HTMLElement).querySelector('textarea')!;
    const press = async (key: KeyboardEventInit) => {
      box.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, ...key }));
      await fixture.whenStable();
    };
    await press({ ctrlKey: true });
    fixture.componentInstance.draft().body = 'Hello';
    await press({});
    expect(post).not.toHaveBeenCalled();
    await press({ ctrlKey: true });
    fixture.componentInstance.draft().body = 'Again';
    await press({ metaKey: true });
    expect(post.mock.calls.map(([, sent]) => sent.body)).toEqual(['Hello', 'Again']);
  });
  it('carries a draft to the identity picked, unless that one has its own', async () => {
    const fixture = TestBed.createComponent(Composer);
    const composer = fixture.componentInstance;
    fixture.detectChanges();
    composer.draft().body = 'Written as the team';
    composer.postAs(personalWorkspace.id);
    fixture.detectChanges();
    expect(composer.draft().body).toBe('Written as the team');
    await composer.publish();
    expect(post.mock.calls[0][1]).toMatchObject({ authorId: personalWorkspace.externalId });

    composer.draft().body = 'Mine';
    composer.postAs(teamWorkspace.id);
    expect(composer.draft().body).toBe('Mine');
    composer.postAs(personalWorkspace.id);
    composer.draft().body = 'Mine again';
    // The header's switcher decides again, without carrying anything over.
    workspaces.select(personalWorkspace.slug);
    fixture.detectChanges();
    workspaces.select(teamWorkspace.slug);
    fixture.detectChanges();
    composer.draft().body = 'The team’s own';
    composer.postAs(personalWorkspace.id);
    expect(composer.draft().body).toBe('Mine again');
    composer.postAs(teamWorkspace.id);
    expect(composer.draft().body).toBe('The team’s own');
  });
  it('says why a workspace can’t post and offers to post as the person instead', async () => {
    workspaces.setWorkspaces([
      personalWorkspace,
      { ...teamWorkspace, role: 'Viewer', canPublish: false },
    ]);
    workspaces.select(teamWorkspace.slug);
    const fixture = TestBed.createComponent(Composer);
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('form')).toBeNull();
    const refusal = root.querySelector('.composer-refusal')!;
    expect(refusal.querySelector('p')?.textContent).toContain('Design studio');
    const instead = refusal.querySelector('button')!;
    expect(instead.textContent?.trim()).toBe('Post as Alice @alice');
    instead.click();
    fixture.detectChanges();
    expect(root.querySelector('#post-body')).not.toBeNull();
    fixture.componentInstance.draft().body = 'From me';
    await fixture.componentInstance.publish();
    expect(post.mock.calls[0][1]).toMatchObject({ authorId: personalWorkspace.externalId });
  });
  it('sums up who can see, reply and quote', () => {
    const composer = TestBed.createComponent(Composer).componentInstance;
    expect(composer.summary()).toBe('Everyone on this network can see and reply');
    composer.draft().team = teamWorkspace.id;
    expect(composer.summary()).toBe('Only Design studio can see and reply');
    composer.draft().replies = 'humans';
    composer.draft().quotes = 'nobody';
    expect(composer.summary()).toBe(
      'Only Design studio can see it · Replies: People only · Quotes: No one'
    );
  });
  it('labels the correct audience when a post and an inline quote are both open', async () => {
    const composer = TestBed.createComponent(Composer);
    composer.detectChanges();
    const quote = TestBed.createComponent(Composer);
    quote.componentRef.setInput('quoteOf', testPost('p1'));
    quote.detectChanges();
    await quote.whenStable();
    const audience = '[name="audience"]';
    const main = (composer.nativeElement as HTMLElement).querySelector<HTMLSelectElement>(
      audience
    )!;
    const quoted = (quote.nativeElement as HTMLElement).querySelector<HTMLSelectElement>(audience)!;
    expect(quoted.id).not.toBe(main.id);
    expect(quoted.labels?.[0]?.control).toBe(quoted);
    expect(main.labels?.[0]?.control).toBe(main);
  });
  it('announces the published post and keeps the keyboard in the box', async () => {
    const fixture = TestBed.createComponent(Composer);
    fixture.componentInstance.draft().body = 'Hello';
    fixture.detectChanges();
    const box = fixture.nativeElement.querySelector('textarea') as HTMLTextAreaElement;
    expect(box.getAttribute('aria-describedby')).toBe('post-body-count');
    expect(fixture.nativeElement.querySelector('#post-body-count')?.textContent).toContain(
      '5 / 500 characters'
    );
    const announcer = TestBed.inject(Announcer);
    await fixture.componentInstance.publish();
    await vi.waitFor(() => expect(announcer.message()).toBe('Posted.'));
    await vi.waitFor(() => expect(document.activeElement).toBe(box));
  });
  it('never silently widens a team-only draft after switching to personal', async () => {
    const fixture = TestBed.createComponent(Composer);
    const composer = fixture.componentInstance;
    composer.draft().body = 'Private team plans';
    composer.draft().team = teamWorkspace.id;
    fixture.detectChanges();
    workspaces.select(personalWorkspace.slug);
    fixture.detectChanges();
    expect(composer.draft().body).toBe('');
    expect(fixture.nativeElement.querySelector('button[type="submit"]').disabled).toBe(true);
    await composer.publish();
    expect(post).not.toHaveBeenCalled();
    composer.draft().body = 'Personal text';
    workspaces.select(teamWorkspace.slug);
    fixture.detectChanges();
    expect(composer.draft().body).toBe('Private team plans');
    expect(composer.team()).toBe(teamWorkspace.id);
    await composer.publish();
    expect(post.mock.calls[0][1]).toMatchObject({
      authorId: teamWorkspace.externalId,
      audience: 'team',
      teamId: teamWorkspace.id,
    });
    workspaces.select(personalWorkspace.slug);
    expect(composer.draft().body).toBe('Personal text');
  });
  it('isolates drafts, audience, policy and retry keys between two writable teams', async () => {
    const other = { ...teamWorkspace, id: 'other-team', slug: 'other', externalId: 'consulting' };
    workspaces.setWorkspaces([teamWorkspace, other]);
    const fixture = TestBed.createComponent(Composer);
    fixture.detectChanges();
    const composer = fixture.componentInstance;
    const first = composer.draft();
    first.body = 'Studio';
    first.team = teamWorkspace.id;
    first.replies = 'nobody';
    post.mockRejectedValueOnce(new Error('connection lost'));
    await composer.publish();
    workspaces.select(other.slug);
    fixture.detectChanges();
    expect(composer.draft()).toMatchObject({ body: '', team: null, replies: 'anyone' });
    expect(composer.error()).toBe('');
    await composer.publish();
    expect(post).toHaveBeenCalledOnce();
    workspaces.select(teamWorkspace.slug);
    fixture.detectChanges();
    expect(composer.draft()).toBe(first);
    await composer.publish();
    expect(post.mock.calls[0][2]).toEqual(post.mock.calls[1][2]);
  });
  it('keeps posts and replies separate in this tab after navigation', async () => {
    const first = TestBed.createComponent(Composer);
    const draft = first.componentInstance.draft();
    draft.body = 'Team memo';
    draft.team = teamWorkspace.id;
    draft.replies = 'nobody';
    first.destroy();
    const reply = TestBed.createComponent(Composer);
    reply.componentRef.setInput('replyTo', 'post1');
    expect(reply.componentInstance.draft().body).toBe('');
    reply.componentInstance.draft().body = 'Team reply';
    reply.destroy();

    workspaces.select(personalWorkspace.slug);
    const next = TestBed.createComponent(Composer);
    expect(next.componentInstance.draft().body).toBe('');
    workspaces.select(teamWorkspace.slug);
    expect(next.componentInstance.draft()).toBe(draft);
    expect(next.componentInstance.draft()).toMatchObject({
      body: 'Team memo',
      team: teamWorkspace.id,
      replies: 'nobody',
    });
    next.componentRef.setInput('replyTo', 'post2');
    expect(next.componentInstance.draft().body).toBe('');
    next.componentRef.setInput('replyTo', 'post1');
    expect(next.componentInstance.draft().body).toBe('Team reply');
  });

  it('keeps an unsent post on the device for each identity until it is sent, moved or emptied', async () => {
    const device = TestBed.inject(DeviceDrafts);
    const stored = (workspace: Workspace) =>
      device.read<{ body: string }>(`post.new.${workspace.id}`)?.value ?? null;
    device.write(`post.new.${teamWorkspace.id}`, {
      body: 'From before the reload',
      team: teamWorkspace.id,
      replies: 'humans',
      quotes: 'made up',
    });
    const fixture = TestBed.createComponent(Composer);
    const composer = fixture.componentInstance;
    fixture.detectChanges();
    await fixture.whenStable();
    const box = (fixture.nativeElement as HTMLElement).querySelector('textarea')!;
    expect(box.value).toBe('From before the reload');
    expect(composer.draft()).toMatchObject({
      team: teamWorkspace.id,
      replies: 'humans',
      quotes: 'anyone',
    });

    const type = (text: string) => {
      box.value = text;
      box.dispatchEvent(new Event('input', { bubbles: true }));
    };
    type('Changed');
    expect(stored(teamWorkspace)).toMatchObject({ body: 'Changed', team: teamWorkspace.id });
    type(' ');
    expect(stored(teamWorkspace)).toBeNull();

    type('Rather mine');
    composer.draft().team = null;
    composer.postAs(personalWorkspace.id);
    expect([stored(teamWorkspace), stored(personalWorkspace)?.body]).toEqual([null, 'Rather mine']);
    fixture.detectChanges();
    await composer.publish();
    expect(stored(personalWorkspace)).toBeNull();
  });
  it('drops inactive team drafts and images if publishing access is revoked', () => {
    const first = TestBed.createComponent(Composer);
    const draft = first.componentInstance.draft();
    draft.body = 'Team memo';
    const clear = vi.spyOn(draft.images, 'clear');
    first.destroy();
    workspaces.select(personalWorkspace.slug);
    const next = TestBed.createComponent(Composer);
    next.componentInstance.draft().body = 'Personal';
    workspaces.setWorkspaces([
      personalWorkspace,
      { ...teamWorkspace, role: 'Viewer', canPublish: false },
    ]);
    TestBed.tick();
    expect(clear).toHaveBeenCalled();
    expect(draft.body).toBe('');
    expect(next.componentInstance.draft().body).toBe('Personal');
    workspaces.setWorkspaces([personalWorkspace, teamWorkspace]);
    workspaces.select(teamWorkspace.slug);
    expect(next.componentInstance.draft().body).toBe('');
  });

  it('keeps an unfinished quote with its original post across navigation until canceled', () => {
    const first = TestBed.createComponent(Composer);
    first.componentRef.setInput('quoteOf', testPost('first'));
    first.componentInstance.draft().body = 'Thoughts';
    first.destroy();
    const next = TestBed.createComponent(Composer);
    next.componentRef.setInput('quoteOf', testPost('other'));
    expect(next.componentInstance.draft().body).toBe('');
    next.componentRef.setInput('quoteOf', testPost('first'));
    expect(next.componentInstance.draft().body).toBe('Thoughts');
    next.componentInstance.draft().clear();
    next.destroy();
    const reopened = TestBed.createComponent(Composer);
    reopened.componentRef.setInput('quoteOf', testPost('first'));
    expect(reopened.componentInstance.draft().body).toBe('');
  });

  it('clears drafts and image previews on logout', async () => {
    const original = TestBed.createComponent(Composer);
    const buffer = original.componentInstance.draft();
    buffer.body = 'Private memo';
    const clear = vi.spyOn(buffer.images, 'clear');
    original.destroy();
    TestBed.tick();
    await auth.logout();
    TestBed.tick();
    expect(clear).toHaveBeenCalled();
    auth.signIn({ sub: 'alice-sub' });
    TestBed.tick();
    workspaces.setWorkspaces([personalWorkspace, teamWorkspace]);
    workspaces.select(teamWorkspace.slug);
    expect(TestBed.createComponent(Composer).componentInstance.draft().body).toBe('');
  });

  it('clears a post accepted after navigation without emitting on the destroyed composer', async () => {
    let finish!: () => void;
    post.mockImplementationOnce(
      () =>
        new Promise((resolve) => {
          finish = () => resolve(testPost('sent'));
        })
    );
    const fixture = TestBed.createComponent(Composer);
    fixture.componentInstance.draft().body = 'One post';
    const pending = fixture.componentInstance.publish();
    await Promise.resolve();
    fixture.destroy();
    const next = TestBed.createComponent(Composer).componentInstance;
    expect(next.busy()).toBe(true);
    finish();
    await pending;
    expect(next.busy()).toBe(false);
    expect(next.draft().body).toBe('');
    expect(post).toHaveBeenCalledOnce();
  });

  it('answers in a team’s conversation as the person, or as the team when picked', async () => {
    const elsewhere = { ...teamWorkspace, id: 'other-team', slug: 'other', name: 'Consulting' };
    workspaces.setWorkspaces([personalWorkspace, teamWorkspace, elsewhere]);
    workspaces.select(teamWorkspace.slug);
    const fixture = TestBed.createComponent(Composer);
    fixture.componentRef.setInput('replyTo', 'parent');
    fixture.componentRef.setInput('inTeam', teamWorkspace.id);
    const composer = fixture.componentInstance;
    composer.draft().body = 'Under my name';
    fixture.detectChanges();
    await fixture.whenStable();
    const root = fixture.nativeElement as HTMLElement;
    const identity = root.querySelector<HTMLSelectElement>('#reply-body-as')!;
    expect([...identity.options].map((option) => option.textContent?.trim())).toEqual([
      'Alice @alice',
      'Design studio @studio',
    ]);
    expect(identity.selectedOptions[0].textContent?.trim()).toBe('Alice @alice');
    expect(root.querySelector('[name="audience"]')).toBeNull();
    expect(root.textContent).toContain('Only Design studio can see it');
    await composer.publish();
    expect(post.mock.calls[0][1]).toMatchObject({
      authorId: personalWorkspace.externalId,
      audience: 'team',
      teamId: teamWorkspace.id,
      replyToId: 'parent',
    });

    composer.postAs(teamWorkspace.id);
    composer.draft().body = 'As the team';
    await composer.publish();
    expect(post.mock.calls[1][1]).toMatchObject({ authorId: 'team-profile', audience: 'team' });
  });
  it('lets a person post to one of their teams only, whichever identity is current', async () => {
    const viewed: Workspace = {
      ...teamWorkspace,
      id: 'viewed',
      slug: 'viewed',
      name: 'Readers',
      role: 'Viewer',
      canPublish: false,
    };
    workspaces.setWorkspaces([personalWorkspace, teamWorkspace, viewed]);
    workspaces.select(personalWorkspace.slug);
    const fixture = TestBed.createComponent(Composer);
    const composer = fixture.componentInstance;
    fixture.detectChanges();
    await fixture.whenStable();
    const root = fixture.nativeElement as HTMLElement;
    const audience = root.querySelector<HTMLSelectElement>('[name="audience"]')!;
    expect([...audience.options].map((option) => option.textContent?.trim())).toEqual([
      'Entire network',
      'Only Design studio',
    ]);
    audience.value = teamWorkspace.id;
    audience.dispatchEvent(new Event('change'));
    composer.draft().body = 'For us';
    fixture.detectChanges();
    expect(composer.summary()).toBe('Only Design studio can see and reply');
    await composer.publish();
    expect(post.mock.calls[0][1]).toMatchObject({
      authorId: personalWorkspace.externalId,
      audience: 'team',
      teamId: teamWorkspace.id,
    });
  });
  it('lets a Viewer reply under their own name only where the team allows it', () => {
    const viewer: Workspace = { ...teamWorkspace, role: 'Viewer', canPublish: false };
    workspaces.setWorkspaces([personalWorkspace, viewer]);
    const reply = () => {
      const fixture = TestBed.createComponent(Composer);
      fixture.componentRef.setInput('replyTo', 'parent');
      fixture.componentRef.setInput('inTeam', viewer.id);
      fixture.detectChanges();
      return fixture.nativeElement as HTMLElement;
    };
    expect(reply().textContent).toContain(
      'so you can read its conversations but not write in them'
    );
    workspaces.setWorkspaces([personalWorkspace, { ...viewer, viewersCanReply: true }]);
    expect(reply().textContent).toContain('Reply as Alice @alice');

    // Starting one still takes a member who writes.
    const fixture = TestBed.createComponent(Composer);
    fixture.componentRef.setInput('inTeam', viewer.id);
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).querySelector('form')).toBeNull();
  });
  it('refuses a team reply when the person is not a member of that team', async () => {
    const fixture = TestBed.createComponent(Composer);
    fixture.componentRef.setInput('replyTo', 'parent');
    fixture.componentRef.setInput('inTeam', 'someone-elses-team');
    fixture.componentInstance.draft().body = 'Team reply';
    fixture.detectChanges();
    await fixture.componentInstance.publish();
    expect(post).not.toHaveBeenCalled();
  });
  it('blocks viewer submissions even if invoked outside the disabled button', async () => {
    workspaces.setWorkspaces([{ ...teamWorkspace, role: 'Viewer', canPublish: false }]);
    workspaces.select(teamWorkspace.slug);
    const composer = TestBed.createComponent(Composer).componentInstance;
    composer.draft().body = 'Not permitted';
    await composer.publish();
    expect(post).not.toHaveBeenCalled();
  });
  it('enforces the configured limit in user-perceived characters', async () => {
    const composer = TestBed.createComponent(Composer).componentInstance;
    composer.draft().body = '👩🏽‍💻'.repeat(501);
    await composer.publish();
    expect(post).not.toHaveBeenCalled();
    composer.draft().body = '👩🏽‍💻'.repeat(500);
    await composer.publish();
    expect(post).toHaveBeenCalledOnce();
  });
  it('reuses the idempotency key after an uncertain failure and changes it for edited content', async () => {
    const composer = TestBed.createComponent(Composer).componentInstance;
    composer.draft().body = 'A post';
    post.mockRejectedValue(new Error('Connection lost'));
    await composer.publish();
    await composer.publish();
    expect(post.mock.calls[0][2]).toBe(post.mock.calls[1][2]);
    composer.draft().body = 'An edited post';
    await composer.publish();
    expect(post.mock.calls[2][2]).not.toBe(post.mock.calls[1][2]);
    expect(composer.draft().body).toBe('An edited post');
  });
  it('lets a new post say who can reply and quote, and leaves replies and quotes to their post', async () => {
    const fixture = TestBed.createComponent(Composer);
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    const replies = root.querySelector<HTMLSelectElement>('#post-replies')!;
    expect([...replies.options].map((o) => o.value)).toEqual([
      'anyone',
      'following',
      'mentioned',
      'humans',
      'nobody',
    ]);
    const composer = fixture.componentInstance;
    composer.draft().body = 'People only';
    composer.draft().replies = 'humans';
    composer.draft().quotes = 'nobody';
    await composer.publish();
    expect(post.mock.calls[0][1]).toMatchObject({ replies: 'humans', quotes: 'nobody' });
    // The next post starts open again.
    expect([composer.draft().replies, composer.draft().quotes]).toEqual(['anyone', 'anyone']);

    const reply = TestBed.createComponent(Composer);
    reply.componentRef.setInput('replyTo', 'parent');
    reply.detectChanges();
    expect((reply.nativeElement as HTMLElement).querySelector('#post-replies')).toBeNull();
    reply.componentInstance.draft().body = 'A reply';
    await reply.componentInstance.publish();
    expect(post.mock.calls[1][1]).not.toHaveProperty('replies');
  });
});
