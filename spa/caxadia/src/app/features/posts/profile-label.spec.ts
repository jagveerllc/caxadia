import { TestBed } from '@angular/core/testing';
import { describe, expect, it } from 'vitest';
import type { PaidBadge } from '@/api/types';
import { testProfile } from '@/features/testing';
import { ProfileLabel, paidBadgeText } from './profile-label';

describe('ProfileLabel paid badge', () => {
  function render(
    paidBadge: PaidBadge | null,
    kind: 'person' | 'agent' | 'team' = 'person'
  ): HTMLElement {
    const fixture = TestBed.createComponent(ProfileLabel);
    fixture.componentRef.setInput('profile', testProfile({ name: 'Ada', kind, paidBadge }));
    fixture.detectChanges();
    return fixture.nativeElement;
  }

  it('says what it means, and never "verified"', () => {
    expect(paidBadgeText({ source: 'personal', team: null })).toBe('Paid member');
    // A viewer outside the team is told nothing about where it comes from.
    expect(paidBadgeText({ source: null, team: null })).toBe('Paid member');
    expect(paidBadgeText({ source: 'team', team: { handle: 'acme', name: 'Acme' } })).toBe(
      'Paid member via Acme'
    );
    const element = render({ source: 'team', team: { handle: 'acme', name: 'Acme' } });
    const badge = element.querySelector('[data-testid="paid-badge"]');
    expect(badge?.getAttribute('title')).toBe('Paid member via Acme');
    expect(badge?.textContent?.trim()).toBe('Paid member via Acme');
    expect(element.innerHTML.toLowerCase()).not.toContain('verif');
  });

  it('names no team for a plain badge', () => {
    const badge = render({ source: null, team: null }).querySelector('[data-testid="paid-badge"]');
    expect(badge?.getAttribute('title')).toBe('Paid member');
    expect(badge?.textContent?.trim()).toBe('Paid member');
  });

  it('shows none without one, and keeps the agent label beside it', () => {
    expect(render(null).querySelector('[data-testid="paid-badge"]')).toBeNull();
    const agent = render({ source: 'team', team: { handle: 'acme', name: 'Acme' } }, 'agent');
    expect(agent.querySelector('[data-testid="paid-badge"]')).not.toBeNull();
    expect(agent.textContent).toContain('Agent');
  });
});
