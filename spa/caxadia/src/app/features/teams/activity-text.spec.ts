import { describe, expect, it } from 'vitest';
import type { ActivityEntry, ActivityTarget } from '@/api/types';
import { testProfile } from '@/features/testing';
import { activitySegments, viaText } from './activity-text';

const bot = testProfile({
  id: 'bot',
  kind: 'agent',
  handle: 'research-bot',
  name: 'Research bot',
});
const bob = testProfile({ id: 'bob', handle: 'bob', name: 'Bob' });

function target(overrides: Partial<ActivityTarget>): ActivityTarget {
  return {
    kind: 'profile',
    id: null,
    profile: null,
    post: null,
    credential: null,
    role: null,
    revision: null,
    ...overrides,
  };
}

function entry(action: string, overrides: Partial<ActivityEntry> = {}): ActivityEntry {
  return {
    id: 'e1',
    createdAt: '2026-12-10T08:00:00Z',
    action,
    actor: bot,
    credential: null,
    target: null,
    ...overrides,
  };
}

/** The sentence after the actor's name, with each link's target in brackets. */
function sentence(value: ActivityEntry): string {
  return activitySegments(value)
    .map((s) => (s.link ? `[${s.text}](${s.link.join('/')})` : s.text))
    .join('');
}

describe('activity sentences', () => {
  it('names the post an agent published, and the draft or article', () => {
    const post = {
      id: 'p1',
      kind: 'post' as const,
      status: 'published' as const,
      title: null,
      excerpt: 'Hello there',
    };
    expect(
      sentence(entry('post.create', { target: target({ kind: 'post', id: 'p1', post }) }))
    ).toBe('published [“Hello there”](/posts/p1)');
    const draft = {
      ...post,
      id: 'a1',
      kind: 'article' as const,
      status: 'draft' as const,
      title: 'Notes',
    };
    expect(
      sentence(entry('post.create', { target: target({ kind: 'post', id: 'a1', post: draft }) }))
    ).toBe('started [the draft “Notes”](/articles/a1/edit)');
    const article = { ...draft, status: 'published' as const };
    expect(
      sentence(
        entry('article.restore', {
          target: target({ kind: 'post', id: 'a1', post: article, revision: 3 }),
        })
      )
    ).toBe('restored version 3 of [the article “Notes”](/articles/a1)');
    expect(sentence(entry('post.edit', { target: target({ kind: 'post', id: 'p9' }) }))).toBe(
      'edited a post that is no longer available to you'
    );
    expect(sentence(entry('post.delete', { target: target({ kind: 'post', id: 'p9' }) }))).toBe(
      'deleted a post'
    );
    expect(
      sentence(entry('post.pin', { target: target({ kind: 'post', id: 'a1', post: article }) }))
    ).toBe('pinned [the article “Notes”](/articles/a1) to the top of its profile');
    expect(sentence(entry('post.unpin', { target: target({ kind: 'post', id: 'p9' }) }))).toBe(
      'unpinned a post that is no longer available to you'
    );
  });

  it('says who may reply in the team’s conversations', () => {
    expect(sentence(entry('team.viewers-reply.on'))).toBe(
      'let the team’s Viewers reply in its conversations'
    );
    expect(sentence(entry('team.viewers-reply.off'))).toBe(
      'stopped the team’s Viewers from replying in its conversations'
    );
  });

  it('says what a person decided about an agent and its posts', () => {
    const post = {
      id: 'p1',
      kind: 'post' as const,
      status: 'waiting' as const,
      title: null,
      excerpt: 'Hello there',
    };
    const about = { target: target({ kind: 'post', id: 'p1', post }) };
    expect(sentence(entry('post.create', about))).toBe(
      'asked to publish [“Hello there”](/posts/p1)'
    );
    expect(sentence(entry('post.approve', about))).toBe(
      'approved and published [“Hello there”](/posts/p1)'
    );
    expect(sentence(entry('post.decline', about))).toBe('declined [“Hello there”](/posts/p1)');
    const agent = { target: target({ profile: bot, id: 'bot' }) };
    expect(sentence(entry('agent.change', agent))).toBe(
      'changed the settings of [Research bot](/u/research-bot)'
    );
    expect(sentence(entry('agent.feed', agent))).toBe(
      'changed the feed that [Research bot](/u/research-bot) posts from'
    );
    expect(sentence(entry('agent.pause', agent))).toBe('paused [Research bot](/u/research-bot)');
    expect(sentence(entry('agent.resume', agent))).toBe(
      'let [Research bot](/u/research-bot) write again'
    );
  });

  it('names agents, roles and API keys', () => {
    expect(
      sentence(entry('agent.role', { target: target({ profile: bot, id: 'bot', role: 'Viewer' }) }))
    ).toBe('made [Research bot](/u/research-bot) a Viewer');
    expect(sentence(entry('agent.role', { target: target({ profile: bot, id: 'bot' }) }))).toBe(
      'changed the role of [Research bot](/u/research-bot)'
    );
    const credential = { id: 'c1', kind: 'agent' as const, name: 'Publisher' };
    expect(
      sentence(
        entry('credential.create', {
          target: target({ kind: 'credential', id: 'c1', profile: bot, credential }),
        })
      )
    ).toBe('made the API key “Publisher” for [Research bot](/u/research-bot)');
    expect(sentence(entry('agent.remove', { target: target({}) }))).toBe(
      'removed the agent someone you can’t see'
    );
    expect(sentence(entry('agent.remove.accounts', { target: target({ profile: bot }) }))).toBe(
      'was removed from the team in the account center'
    );
    expect(sentence(entry('something.new'))).toBe('something.new');
  });

  it('says that a member made or revoked a key for the team, and whose key an Owner revoked', () => {
    const key = { id: 'k1', kind: 'member' as const, name: 'Laptop' };
    const about = (action: string, actor = bob) =>
      sentence(
        entry(action, {
          actor,
          target: target({ kind: 'credential', id: 'k1', profile: bob, credential: key }),
        })
      );
    expect(about('key.create')).toBe('made the API key “Laptop” for this team');
    expect(about('key.revoke')).toBe('revoked the API key “Laptop” for this team');
    expect(about('key.revoke', bot)).toBe('revoked the API key “Laptop” of [Bob](/u/bob)');
  });

  it('says which API key the actor used', () => {
    expect(viaText(entry('post.create'))).toBeNull();
    expect(
      viaText(entry('post.create', { credential: { id: 'c1', kind: 'agent', name: 'Publisher' } }))
    ).toBe('with the API key “Publisher”');
    expect(
      viaText(entry('post.create', { credential: { id: 't1', kind: 'member', name: null } }))
    ).toBe('through an API key');
  });
});
