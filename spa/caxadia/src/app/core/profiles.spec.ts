import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { describe, expect, it } from 'vitest';
import { testProfile } from '@/features/testing';
import { PictureLink } from '@/shared/components/picture-link';
import { ProfileHandlePipe, fullName, profileLink } from './profiles';

const named = { name: 'Maya', handle: 'maya' };
const unnamed = { name: null, handle: 'maya' };

describe('what a profile is called', () => {
  it('says the handle once, whether there is a name or not', () => {
    const handle = new ProfileHandlePipe();
    expect(fullName(named)).toBe('Maya @maya');
    expect(handle.transform(named)).toBe('@maya');
    expect(fullName(unnamed)).toBe('@maya');
    expect(handle.transform(unnamed)).toBeNull();
  });

  it('has no page before there is a handle', () => {
    expect(profileLink(named)).toEqual(['/u', 'maya']);
    expect(profileLink({ handle: null })).toBeNull();
    // Past a block there is no page.
    expect(profileLink({ ...named, blocked: true })).toBeNull();
  });
});

describe('PictureLink', () => {
  function render(handle: string | null): HTMLElement {
    TestBed.configureTestingModule({ providers: [provideRouter([])] });
    const fixture = TestBed.createComponent(PictureLink);
    fixture.componentRef.setInput('profile', { ...testProfile(), name: null, handle });
    fixture.detectChanges();
    return fixture.nativeElement;
  }

  it('names the page that the picture opens', () => {
    const link = render('maya').querySelector('a')!;
    expect(link.getAttribute('href')).toBe('/u/maya');
    expect(link.getAttribute('aria-label')).toBe('@maya profile');
  });

  it('is only a picture for someone without a handle', () => {
    const element = render(null);
    expect(element.querySelector('a')).toBeNull();
    expect(element.querySelector('app-profile-picture')).not.toBeNull();
  });
});
