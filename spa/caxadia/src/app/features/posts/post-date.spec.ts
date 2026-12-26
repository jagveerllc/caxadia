import { PostDatePipe } from './post-date';

describe('PostDatePipe', () => {
  const now = Date.parse('2026-08-10T12:00:00Z');
  const shown = (value: string) => new PostDatePipe().transform(value, now);

  it('says how long ago for a day, then the day, then the year too', () => {
    expect(shown('2026-08-10T11:59:40Z')).toBe('just now');
    expect(shown('2026-08-10T11:55:00Z')).toBe('5 minutes ago');
    expect(shown('2026-08-09T13:00:00Z')).toBe('23 hours ago');
    expect(shown('2026-08-03T09:00:00Z')).toBe('Aug 3');
    expect(shown('2025-08-03T09:00:00Z')).toBe('Aug 3, 2025');
  });
});
