import { describe, expect, it } from 'vitest';
import { testPost, testProfile } from '@/features/testing';
import { foldAgentRuns } from './agent-runs';

const bot = (id: string) => testProfile({ id, kind: 'agent' });
const folded = (...authors: string[]) =>
  foldAgentRuns(
    authors.map((id, at) =>
      testPost(`${at}`, { author: id.startsWith('bot') ? bot(id) : testProfile({ id }) })
    )
  ).map((row) => [row.post.id, ...row.more.map((post) => post.id)].join('+'));

describe('posts in a row by one agent', () => {
  it('are folded from three on, for each agent by itself', () => {
    expect(folded('bot1', 'bot1', 'bot1', 'bot2', 'bot2', 'alice', 'bot1')).toEqual([
      '0+1+2',
      '3',
      '4',
      '5',
      '6',
    ]);
    expect(folded('bot1', 'bot1', 'bot1', 'bot1')).toEqual(['0+1+2+3']);
  });

  it('stay as they are when a person wrote them', () => {
    expect(folded('alice', 'alice', 'alice', 'alice')).toEqual(['0', '1', '2', '3']);
    expect(folded()).toEqual([]);
  });
});
