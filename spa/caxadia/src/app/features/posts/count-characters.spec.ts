import { describe, expect, it } from 'vitest';
import { countCharacters } from './writing';

describe('short-post length', () => {
  it('counts visible graphemes consistently for combining marks and joined emoji', () => {
    expect(countCharacters('hello')).toBe(5);
    expect(countCharacters('e\u0301')).toBe(1);
    expect(countCharacters('👩🏽‍💻')).toBe(1);
    expect(countCharacters('🇨🇦')).toBe(1);
    expect(countCharacters('a'.repeat(500) + '👩🏽‍💻')).toBe(501);
  });
});
