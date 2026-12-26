import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { beforeEach, describe, expect, it } from 'vitest';
import { personalWorkspace, providePageTesting, teamWorkspace } from '@/features/testing';
import { PageFields } from './page-fields';

@Component({
  selector: 'app-page-with-box',
  template: `<textarea id="post-body" aria-label="Your post"></textarea>`,
})
class PageWithBox {}

describe('PageFields', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        ...providePageTesting({ current: personalWorkspace.slug }).providers,
        provideRouter([
          { path: 'w/:slug', component: PageWithBox },
          { path: 'w/:slug/conversations', component: PageWithBox },
          { path: 'posts', children: [] },
        ]),
      ],
    });
  });

  const url = () => TestBed.inject(Router).url;
  const write = async (slug?: string) => {
    await TestBed.inject(PageFields).write(slug);
    TestBed.tick();
  };

  it('writes in the box of the page, or on Home when it has none', async () => {
    await RouterTestingHarness.create('/w/studio/conversations');
    await write();
    expect(url()).toBe('/w/studio/conversations');
    expect(document.activeElement?.id).toBe('post-body');

    await TestBed.inject(Router).navigateByUrl('/posts');
    await write();
    expect(url()).toBe(`/w/${personalWorkspace.slug}`);
    expect(document.activeElement?.id).toBe('post-body');
  });

  it('writes as a given workspace on its Home, also from a page with a box of its own', async () => {
    await RouterTestingHarness.create(`/w/${teamWorkspace.slug}/conversations`);
    await write(personalWorkspace.slug);
    expect(url()).toBe(`/w/${personalWorkspace.slug}`);
    expect(document.activeElement?.id).toBe('post-body');

    // Already there: only the focus moves.
    (document.activeElement as HTMLElement).blur();
    await write(personalWorkspace.slug);
    expect(document.activeElement?.id).toBe('post-body');
  });
});
