import { TestBed } from '@angular/core/testing';
import { describe, expect, it } from 'vitest';
import { providePageTesting } from '@/features/testing';
import { ConnectPage } from './connect.page';

describe('the Connect page', () => {
  it('says what a connected assistant can read, and that posting publishes without a review', () => {
    TestBed.configureTestingModule({ providers: providePageTesting().providers });
    const fixture = TestBed.createComponent(ConnectPage);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('h1')?.textContent).toBe('Connect an assistant');
    expect(page.textContent).toContain('private posts in the chosen workspace');
    expect(page.textContent).toContain('without another review');
    expect(page.querySelector('a[href="/settings/api-keys"]')).not.toBeNull();
  });
});
