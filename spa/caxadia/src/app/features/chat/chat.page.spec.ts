import { HttpEventType } from '@angular/common/http';
import { HttpTestingController, type TestRequest } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter, withComponentInputBinding } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { ChatAction, ChatConfig, ChatConversation, ChatResponse } from '@/api/types';
import { type TestConfig, personalWorkspace, providePageTesting, settle } from '@/features/testing';
import { ChatPage } from './chat.page';

const proposal: ChatAction = {
  id: 'proposal-1',
  token: 'confirmation-secret',
  name: 'create_post',
  summary: 'Publish as Alice.',
  expiresAt: '2026-12-22T12:05:00Z',
  state: 'pending',
  arguments: {
    authorId: 'alice-profile-id',
    idempotencyKey: 'internal-key',
    title: null,
    body: 'A useful post',
    audience: 'instance',
    status: 'published',
  },
};
const answer: ChatResponse = {
  message: 'Here is a **proposal**.',
  tools: [
    { name: 'read_feed', summary: 'Read your feed.', failed: false },
    { name: 'read_post', summary: 'Read a post.', failed: true },
  ],
  actions: [proposal],
  conversationId: 'chat-1',
};
const summary = {
  id: 'chat-1',
  title: 'Plan the week',
  messageCount: 2,
  createdAt: '2026-12-18T10:00:00Z',
  updatedAt: '2026-12-18T10:00:00Z',
};
function conversation(actions: ChatAction[]): ChatConversation {
  const message = { model: null, tools: [], actions: [], createdAt: summary.createdAt };
  return {
    ...summary,
    workspaceId: personalWorkspace.id,
    messages: [
      { ...message, id: 'm1', role: 'user', content: 'Plan the week' },
      { ...message, id: 'm2', role: 'assistant', content: 'Here are three posts.', actions },
    ],
  };
}

const refused = {
  type: 'usage-limit',
  status: 402,
  detail: 'This workspace has used its allowance.',
  links: { usage: 'https://account.example/usage' },
};

describe('Chat', () => {
  let http: HttpTestingController;
  let harness: RouterTestingHarness;
  let root: HTMLElement;
  const account = {
    usage: 'https://account.example/usage',
    upgrade: 'https://account.example/billing',
    manageWorkspace: 'https://account.example/members',
  };

  beforeEach(() => localStorage.clear());
  afterEach(() => http.verify());

  const show = async () => {
    await harness.fixture.whenStable();
    harness.detectChanges();
  };
  const get = (path: string) => http.expectOne((request) => request.url === `/api/chat${path}`);
  const find = <T extends HTMLElement = HTMLElement>(id: string) =>
    root.querySelector<T>(`[data-testid="${id}"]`);
  const button = (label: string) =>
    [...root.querySelectorAll('button')].find((item) => item.textContent?.trim() === label)!;

  async function open(
    options: { config?: Partial<ChatConfig>; chats?: (typeof summary)[]; url?: string } = {},
    app: TestConfig = {}
  ) {
    TestBed.configureTestingModule({
      providers: [
        ...providePageTesting({ config: { account, ...app } }).providers,
        provideRouter([{ path: 'w/:slug/chat', component: ChatPage }], withComponentInputBinding()),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(options.url ?? '/w/alice/chat', ChatPage);
    root = harness.routeNativeElement!;
    get('/config').flush({ enabled: true, unavailableReason: null, ...options.config });
    get('/conversations').flush({ items: options.chats ?? [], nextCursor: null });
    await show();
  }

  async function ask(question: string): Promise<TestRequest> {
    const box = find<HTMLTextAreaElement>('assistant-input')!;
    box.value = question;
    box.dispatchEvent(new Event('input'));
    harness.detectChanges();
    find('assistant-send')!.click();
    harness.detectChanges();
    return get('');
  }

  const event = (name: string, data: unknown) =>
    `event: ${name}\ndata: ${JSON.stringify(data)}\n\n`;

  async function answered(request: TestRequest, response = answer) {
    request.flush(event('answer', response) + event('end', {}));
    await show();
    get('/conversations').flush({ items: [summary], nextCursor: null });
    await show();
  }

  it('sends a question alone, and keeps the conversation at the page’s address', async () => {
    await open();
    expect(root.textContent).toContain('It asks before it changes anything');
    const first = await ask('Draft a post');
    expect(first.request.headers.get('Accept')).toBe('text/event-stream');
    expect(first.request.body).toEqual({
      workspaceId: 'personal',
      conversationId: null,
      message: 'Draft a post',
      model: null,
    });
    await answered(first);
    expect(find('assistant-answer')!.querySelector('strong')!.textContent).toBe('proposal');
    expect(find('assistant-steps')!.textContent).toContain('Read your feed.');
    expect(find('assistant-steps')!.textContent).toContain('Not finished: Read a post.');
    // Its own address: nothing is loaded again.
    expect(TestBed.inject(Router).url).toBe('/w/alice/chat?c=chat-1');

    const second = await ask('Make it shorter');
    expect(second.request.body).toMatchObject({
      conversationId: 'chat-1',
      message: 'Make it shorter',
    });
    await answered(second);
    expect(root.querySelectorAll('[data-testid="assistant-turn"]')).toHaveLength(2);
  });

  it('says that only its members read what is written in a Space', async () => {
    await open();
    const action = {
      ...proposal,
      summary: 'Publish as Alice in Garden.',
      arguments: { body: 'Seeds arrived', audience: 'space', spaceId: 'garden-id' },
    };
    await answered(await ask('Post it in Garden'), { ...answer, actions: [action] });
    const card = find('chat-proposal')!;
    for (const text of ['Publish as Alice in Garden.', 'Only the members of its Space'])
      expect(card.textContent).toContain(text);
    expect(card.textContent).not.toContain('garden-id');
  });

  it('shows everything a proposal does, and applies it only when it is confirmed', async () => {
    await open();
    await answered(await ask('Draft a post'));
    const card = find('chat-proposal')!;
    for (const text of ['Create post', 'Publish as Alice.', 'A useful post', 'Everyone here'])
      expect(card.textContent).toContain(text);
    for (const secret of ['confirmation-secret', 'internal-key', 'alice-profile-id'])
      expect(root.textContent).not.toContain(secret);

    find('chat-confirm')!.click();
    harness.detectChanges();
    expect(button('Dismiss').disabled).toBe(true);
    const failing = get('/actions');
    expect(failing.request.body).toEqual({
      workspaceId: 'personal',
      token: 'confirmation-secret',
    });
    failing.flush({ detail: 'The post changed.' }, { status: 409, statusText: 'Conflict' });
    await show();
    expect(card.querySelector('[role="alert"]')!.textContent).toContain('The post changed.');

    find('chat-confirm')!.click();
    get('/actions').flush({ message: 'Publish as Alice.' });
    await show();
    expect(card.textContent).toContain('Done');
    expect(card.querySelector('button')).toBeNull();
  });

  it('offers the purchase link if the plan changes before confirmation', async () => {
    await open();
    await answered(await ask('Draft a post'));
    find('chat-confirm')!.click();
    get('/actions').flush(
      { ...refused, type: 'purchase-required', links: { upgrade: account.upgrade } },
      { status: 402, statusText: 'Payment Required' }
    );
    await show();
    expect(find('chat-proposal')!.querySelector('a[href*="/billing"]')).not.toBeNull();
  });

  it('dismisses a proposal without applying it', async () => {
    await open();
    await answered(await ask('Draft a post'));
    button('Dismiss').click();
    get('/actions/dismiss').flush(null);
    await show();
    expect(find('chat-proposal')!.textContent).toContain('Nothing was changed');
  });

  it.each(['replyToId', 'quoteOfId', 'postId'])('links the post that %s names', async (name) => {
    await open();
    const actions = [{ ...proposal, arguments: { ...proposal.arguments, [name]: 'original' } }];
    await answered(await ask('Answer it'), { ...answer, actions });
    const link = root.querySelector<HTMLAnchorElement>('a[href="/posts/original"]')!;
    expect(link.target).toBe('_blank');
    expect(find('chat-proposal')!.textContent).not.toContain('original');
  });

  it('opens a saved conversation with each proposal as it stands, and continues it', async () => {
    await open({ chats: [summary] });
    find('conversation')!.click();
    await show();
    const load = get('/conversations/chat-1');
    expect(load.request.params.get('workspaceId')).toBe('personal');
    load.flush(
      conversation([
        { ...proposal, id: 'a', token: null, state: 'done' },
        { ...proposal, id: 'b', token: null, state: 'expired' },
        { ...proposal, id: 'c' },
      ])
    );
    await show();
    expect(TestBed.inject(Router).url).toBe('/w/alice/chat?c=chat-1');
    expect(find('conversation')!.getAttribute('aria-current')).toBe('true');
    expect(find('assistant-answer')!.textContent).toContain('Here are three posts.');
    expect(root.textContent).toContain('Expired. Nothing was changed.');
    expect(root.querySelectorAll('[data-testid="chat-confirm"]')).toHaveLength(1);
    const next = await ask('Thanks');
    expect(next.request.body).toMatchObject({ conversationId: 'chat-1' });
    await answered(next);

    button('New conversation').click();
    await show();
    expect(TestBed.inject(Router).url).toBe('/w/alice/chat');
    expect(find('assistant-turn')).toBeNull();
  });

  it('forgets an address that names no conversation of this workspace', async () => {
    await open({ url: '/w/alice/chat?c=elsewhere' });
    get('/conversations/elsewhere').flush(null, { status: 404, statusText: 'Not Found' });
    await show();
    expect(root.querySelector('[role="alert"]')!.textContent).toContain('isn’t available');
    expect(TestBed.inject(Router).url).toBe('/w/alice/chat');
    expect(find('assistant-input')).not.toBeNull();
  });

  it('deletes a saved conversation after asking, and closes it when it is open', async () => {
    await open({ chats: [summary], url: '/w/alice/chat?c=chat-1' });
    get('/conversations/chat-1').flush(conversation([]));
    await show();
    find('conversation-delete')!.click();
    harness.detectChanges();
    expect(root.querySelector('[role="alertdialog"]')!.textContent).toContain('Plan the week');
    find('confirm')!.click();
    const removal = get('/conversations/chat-1');
    expect(removal.request.method).toBe('DELETE');
    removal.flush(null);
    await show();
    expect(find('conversation')).toBeNull();
    expect(find('assistant-turn')).toBeNull();
    expect(TestBed.inject(Router).url).toBe('/w/alice/chat');
  });

  it('shows each step as it ends, before the answer', async () => {
    await open();
    const request = await ask('Catch me up');
    const [first, second] = answer.tools.map((tool) => event('step', tool));
    const arrive = async (partialText: string) => {
      request.event({ type: HttpEventType.DownloadProgress, loaded: 1, partialText });
      await show();
      return find('assistant-steps')?.textContent;
    };
    expect(await arrive(first.slice(0, -5))).toBeUndefined();
    expect(await arrive(first)).toContain('Read your feed.');
    expect(await arrive(first + second)).toContain('Not finished: Read a post.');
    expect(find('assistant-answer')).toBeNull();
    expect(find('assistant-stop')).not.toBeNull();
    request.flush(first + second + event('answer', answer) + event('end', {}));
    await show();
    get('/conversations').flush({ items: [summary], nextCursor: null });
    await show();
    expect(find('assistant-answer')).not.toBeNull();
  });

  it('says what stopped an answer that had begun, also when the connection was cut', async () => {
    await open();
    const [step] = answer.tools.map((tool) => event('step', tool));
    (await ask('Catch me up')).flush(step + event('problem', refused));
    await show();
    const alert = root.querySelector('[role="alert"]')!;
    expect(alert.textContent).toContain('used its allowance');
    expect(alert.querySelector('a')!.href).toContain('https://account.example/usage');
    (await ask('And now?')).flush(step);
    await show();
    expect(root.querySelectorAll('[role="alert"]')).toHaveLength(2);
    expect(find('assistant-stop')).toBeNull();
  });

  it('stops a question, and asks a failed one again', async () => {
    await open();
    const stopped = await ask('Never mind');
    find('assistant-stop')!.click();
    harness.detectChanges();
    expect(stopped.cancelled).toBe(true);
    expect(root.textContent).toContain('Stopped.');
    // Nothing was saved, so the page's address stays as it is.
    button('New conversation').click();
    await show();
    expect(find('assistant-turn')).toBeNull();

    const failing = await ask('Catch me up');
    failing.flush(JSON.stringify(refused), {
      status: 402,
      statusText: 'Payment Required',
      headers: { 'Content-Type': 'application/problem+json' },
    });
    const alert = await vi.waitFor(async () => {
      await show();
      return find('assistant-turn')!.querySelector('[role="alert"]') ?? Promise.reject();
    });
    expect(alert.textContent).toContain('used its allowance');
    expect(alert.querySelector('a')!.href).toContain('https://account.example/usage');
    find('assistant-retry')!.click();
    harness.detectChanges();
    const again = get('');
    expect(again.request.body).toEqual(failing.request.body);
    await answered(again);
    expect(root.querySelectorAll('[data-testid="assistant-turn"]')).toHaveLength(1);
  });

  it.each([
    ['role-not-allowed', 'You’re a Viewer in Alice', 'https://account.example/members'],
    ['feature-not-included', 'doesn’t include Chat', 'https://account.example/billing'],
    ['purchase-required', 'separate purchase', 'https://account.example/chat'],
    ['accounts-unavailable', 'Try again shortly', null],
    [null, 'Chat is off on this network', null],
  ] as const)('says why Chat can’t be used: %s', async (unavailableReason, text, href) => {
    await open({
      config: { enabled: false, unavailableReason, marketplace: 'https://account.example/chat' },
      chats: [summary],
      url: '/w/alice/chat?c=chat-1',
    });
    get('/conversations/chat-1').flush(conversation([proposal]));
    await show();
    const refusal = find('chat-refusal')!;
    expect(refusal.textContent).toContain(text);
    if (href) expect(refusal.querySelector('a')!.href).toContain(href);
    // What was saved can still be read and deleted, not continued or confirmed.
    expect(find('assistant-answer')!.textContent).toContain('Here are three posts.');
    expect(find('conversation-delete')).not.toBeNull();
    expect(find('assistant-input')).toBeNull();
    expect(find('chat-confirm')).toBeNull();

    button('Check again').click();
    TestBed.tick();
    get('/config').flush({ enabled: true, unavailableReason: null });
    await show();
    expect(find('assistant-input')).not.toBeNull();
  });

  it('asks the model the person chose', async () => {
    const model = (id: string, usageMultiplier: number) => ({ id, name: id, usageMultiplier });
    await open(
      {},
      { settings: { ai: { models: [{ ...model('plain', 1), default: true }, model('big', 2)] } } }
    );
    const select = find<HTMLSelectElement>('ai-model')!;
    expect(select.options[1].textContent?.trim()).toBe('big (2x usage)');
    select.value = 'big';
    select.dispatchEvent(new Event('change'));
    await settle();
    http.expectOne('/api/settings/aiModel').flush(null);
    const request = await ask('Hello');
    expect(request.request.body).toMatchObject({ model: 'big' });
    await answered(request);
  });
});
