import { signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { HttpTestingController } from '@angular/common/http/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { Api } from '@/core/api';
import { Session } from '@/core/session';
import { WorkspaceService } from '@/core/workspaces';
import {
  type TestConfig,
  personalWorkspace,
  providePageTesting,
  settle,
  teamWorkspace,
  testPost,
  testProfile,
  testSession,
} from '@/features/testing';
import { Composer, PostCard } from '@/features/posts';
import { QuoteEmbed } from '@/features/posts/quote-embed';
import type { Media, Profile } from '@/api/types';
import { MediaAttach, MediaGrid } from './index';

function image(name = 'photo.png', type = 'image/png', size = 10): File {
  return new File([new Uint8Array(size)], name, { type });
}

function media(id: string, overrides: Partial<Media> = {}): Media {
  return {
    id,
    url: `/api/media/${id}/content?v=alice&e=1&s=sig`,
    altText: null,
    width: 40,
    height: 20,
    contentType: 'image/png',
    ...overrides,
  };
}

/** What the file input hands over when files are chosen. */
function chosen(...files: File[]): HTMLInputElement {
  return { files, value: 'C:\\fakepath\\x' } as unknown as HTMLInputElement;
}

let previews = 0;
beforeEach(() => {
  previews = 0;
  URL.createObjectURL = vi.fn(() => `blob:preview-${++previews}`);
  URL.revokeObjectURL = vi.fn();
});

function setup(config: TestConfig = {}, extra: unknown[] = []) {
  TestBed.configureTestingModule({
    providers: [...providePageTesting({ config }).providers, ...(extra as never[])],
  });
  return TestBed.inject(HttpTestingController);
}

describe('MediaAttach', () => {
  let http: HttpTestingController;
  afterEach(() => {
    http.verify();
    localStorage.clear();
  });

  it('uploads each chosen image at once, in order, keyed for safe retries', async () => {
    http = setup();
    const attach = TestBed.createComponent(MediaAttach).componentInstance;
    attach.pick(chosen(image('a.png'), image('b.jpg', 'image/jpeg')));
    const requests = http.match('/api/media');
    expect(requests).toHaveLength(2);
    const form = requests[0].request.body as FormData;
    expect((form.get('file') as File).name).toBe('a.png');
    expect(requests[0].request.headers.get('Idempotency-Key')).toMatch(/^[0-9a-f-]{36}$/);
    expect(attach.ready()).toBe(false);

    requests[1].flush(media('second'));
    requests[0].flush(media('first'));
    await settle();
    expect(attach.buffer().ids()).toEqual(['first', 'second']);
    expect(attach.ready()).toBe(true);
  });

  it('refuses what the server would refuse, before uploading it', () => {
    http = setup({ settings: { media: { maxImageBytes: 100, maxImagesPerPost: 2 } } });
    const attach = TestBed.createComponent(MediaAttach).componentInstance;
    attach.pick(chosen(image('vector.svg', 'image/svg+xml')));
    expect(attach.problem()).toContain("isn't a PNG, JPEG, WebP or GIF");
    attach.pick(chosen(image('clip.mp4', 'video/mp4')));
    expect(attach.problem()).toBe('clip.mp4 is a video. Posts take only images.');
    attach.pick(chosen(image('huge.png', 'image/png', 500)));
    expect(attach.problem()).toContain('larger than 1 KB');
    attach.pick(chosen(image('1.png'), image('2.png'), image('3.png')));
    expect(attach.problem()).toBe('Attach at most 2 images.');
    expect(http.match('/api/media')).toHaveLength(2);
    expect(attach.full()).toBe(true);
  });

  it('shows a failed upload in place and retries it with the same key', async () => {
    http = setup();
    const fixture = TestBed.createComponent(MediaAttach);
    const attach = fixture.componentInstance;
    attach.pick(chosen(image()));
    const first = http.expectOne('/api/media');
    first.flush(
      { type: 'unsupported-image', detail: 'The image couldn’t be read.' },
      { status: 400, statusText: 'Bad Request' }
    );
    await settle();
    fixture.detectChanges();
    expect(fixture.nativeElement.textContent).toContain('The image couldn’t be read.');
    expect(attach.ready()).toBe(false);

    const item = attach.items()[0];
    void attach.upload(item);
    const retry = http.expectOne('/api/media');
    expect(retry.request.headers.get('Idempotency-Key')).toBe(
      first.request.headers.get('Idempotency-Key')
    );
    retry.flush(media('done'));
    await settle();
    expect(attach.ready()).toBe(true);
  });

  it('waits for alt text when the person asked to be reminded', async () => {
    http = setup();
    const fixture = TestBed.createComponent(MediaAttach);
    const attach = fixture.componentInstance;
    attach.pick(chosen(image()));
    http.expectOne('/api/media').flush(media('m1'));
    await settle();
    fixture.detectChanges();
    expect(attach.ready()).toBe(true);
    const root = fixture.nativeElement as HTMLElement;
    const box = root.querySelector<HTMLInputElement>('input[type=checkbox]')!;
    box.click();
    fixture.detectChanges();
    expect(attach.ready()).toBe(false);
    expect(root.textContent).toContain('Describe image 1 (required)');
    await settle();
    expect(http.expectOne('/api/settings/images.describe').request.body).toEqual({ value: true });
    box.click();
    expect(attach.ready()).toBe(true);
  });

  it('always asks for alt text, saves what changed, and waits for it when the server requires it', async () => {
    http = setup({ settings: { media: { requireAltText: true } } });
    const fixture = TestBed.createComponent(MediaAttach);
    const attach = fixture.componentInstance;
    attach.pick(chosen(image()));
    http.expectOne('/api/media').flush(media('m1'));
    await settle();
    fixture.detectChanges();
    const field = fixture.nativeElement.querySelector('textarea') as HTMLTextAreaElement;
    expect(fixture.nativeElement.textContent).toContain('Describe image 1 (required)');
    expect(attach.ready()).toBe(false);

    field.value = 'A red and blue square';
    field.dispatchEvent(new Event('input'));
    expect(attach.ready()).toBe(true);
    const saving = attach.saveAltText();
    const patch = http.expectOne('/api/media/m1');
    expect(patch.request.method).toBe('PATCH');
    expect(patch.request.body).toEqual({ altText: 'A red and blue square' });
    patch.flush(media('m1', { altText: 'A red and blue square' }));
    await saving;
    await attach.saveAltText();
    http.expectNone('/api/media/m1');

    attach.buffer().clear();
    expect(attach.items()).toEqual([]);
    expect(URL.revokeObjectURL).toHaveBeenCalledWith('blob:preview-1');
  });
});

describe('Composer with images', () => {
  const images = (fixture: ComponentFixture<Composer>): MediaAttach =>
    fixture.debugElement.query(By.directive(MediaAttach)).componentInstance;
  const post = vi.fn();
  let http: HttpTestingController;
  afterEach(() => http.verify());
  beforeEach(() => {
    post.mockReset().mockResolvedValue({ id: 'created' });
    http = setup({}, [
      { provide: Api, useValue: { post } },
      { provide: Session, useValue: testSession() },
    ]);
  });

  it('publishes an image post without text once its upload is done, alt text first', async () => {
    const fixture = TestBed.createComponent(Composer);
    fixture.detectChanges();
    const composer = fixture.componentInstance;
    const submit = () => fixture.nativeElement.querySelector('button[type="submit"]');
    expect(submit().disabled).toBe(true);

    images(fixture).pick(chosen(image()));
    fixture.detectChanges();
    expect(submit().disabled).toBe(true);
    http.expectOne('/api/media').flush(media('m1'));
    await settle();
    fixture.detectChanges();
    expect(submit().disabled).toBe(false);

    images(fixture).setAltText(images(fixture).items()[0], 'Sunset');
    const publishing = composer.publish();
    await settle();
    http.expectOne('/api/media/m1').flush(media('m1', { altText: 'Sunset' }));
    await publishing;
    expect(post.mock.calls[0][1]).toMatchObject({ body: '', mediaIds: ['m1'] });
    expect(images(fixture).items()).toEqual([]);
  });

  it('keeps the draft if the publishing identity changes while alt text is saving', async () => {
    const fixture = TestBed.createComponent(Composer);
    fixture.detectChanges();
    const composer = fixture.componentInstance;
    composer.draft().body = 'Personal update';
    images(fixture)
      .buffer()
      .load([media('m1')]);
    images(fixture).setAltText(images(fixture).items()[0], 'Sunset');
    const publishing = composer.publish();
    await settle();
    TestBed.inject(WorkspaceService).select(teamWorkspace.slug);
    http.expectOne('/api/media/m1').flush(media('m1', { altText: 'Sunset' }));
    await publishing;
    expect(post).not.toHaveBeenCalled();
    fixture.detectChanges();
    expect(composer.draft().body).toBe('');
    expect(images(fixture).buffer().ids()).toEqual([]);
    TestBed.inject(WorkspaceService).select(personalWorkspace.slug);
    fixture.detectChanges();
    expect(composer.error()).toContain('Check who');
    expect(composer.draft().body).toBe('Personal update');
    expect(images(fixture).buffer().ids()).toEqual(['m1']);

    TestBed.inject(WorkspaceService).select(personalWorkspace.slug);
    await composer.publish();
    expect(post.mock.calls[0][1]).toMatchObject({
      authorId: personalWorkspace.externalId,
      mediaIds: ['m1'],
    });
  });

  it('sends no images, and keeps the text rule, for a text post', async () => {
    const fixture = TestBed.createComponent(Composer);
    fixture.detectChanges();
    expect(fixture.componentInstance.ready()).toBe(false);
    fixture.componentInstance.draft().body = 'Just words';
    await fixture.componentInstance.publish();
    expect(post.mock.calls[0][1]).toMatchObject({ body: 'Just words', mediaIds: [] });
  });
});

describe('MediaGrid', () => {
  beforeEach(() => setup());

  it('shows each image with its alt text and opens it full size', () => {
    const fixture = TestBed.createComponent(MediaGrid);
    fixture.componentRef.setInput('media', [media('a', { altText: 'A cat' }), media('b')]);
    fixture.detectChanges();
    const images = [
      ...fixture.nativeElement.querySelectorAll('.media-tile img'),
    ] as HTMLImageElement[];
    expect(images.map((img) => img.alt)).toEqual(['A cat', 'Image without a description']);
    expect(images[0].getAttribute('src')).toBe('/api/media/a/content?v=alice&e=1&s=sig');
    expect(fixture.nativeElement.querySelectorAll('.alt-badge')).toHaveLength(1);
    // Each tile is named by its alt text first (no aria-label hiding it), then what it does.
    const tiles = [...fixture.nativeElement.querySelectorAll('.media-tile')] as HTMLButtonElement[];
    expect(tiles.every((tile) => !tile.hasAttribute('aria-label'))).toBe(true);
    expect(tiles[0].querySelector('.sr-only')?.textContent).toContain(
      'image 1 of 2, open full size'
    );

    (fixture.nativeElement.querySelector('.media-tile') as HTMLButtonElement).click();
    fixture.detectChanges();
    const dialog = fixture.nativeElement.querySelector('[role="dialog"]') as HTMLElement;
    expect(dialog.querySelector('h2')?.textContent).toBe('Image 1 of 2');
    expect(dialog.textContent).toContain('A cat');
    dialog.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('[role="dialog"]')).toBeNull();
  });

  it('refreshes the requested attachment by id once and stops on a second failure', async () => {
    const http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(MediaGrid);
    const first = media('first');
    const target = media('target');
    fixture.componentRef.setInput('postId', 'photo-post');
    fixture.componentRef.setInput('media', [first, target]);
    const grid = fixture.componentInstance;
    grid.onError(target);
    http.expectNone('/api/posts/photo-post');
    grid.open(target);
    grid.onError(target);
    const request = http.expectOne('/api/posts/photo-post');
    const fresh = media('target', { url: '/api/media/target/content?s=fresh' });
    request.flush({ post: testPost('photo-post', { media: [fresh, media('replacement')] }) });
    await settle();
    expect(grid.opened()).toEqual(fresh);
    expect(grid.failed(first)).toBe(true);
    grid.onError(grid.items()[1]);
    grid.close();
    grid.open(grid.items()[1]);
    expect(grid.failed(fresh)).toBe(true);
    http.verify();
  });

  it('ignores a late image refresh after the signed-in account changes', async () => {
    const http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(MediaGrid);
    const image = media('first');
    fixture.componentRef.setInput('postId', 'photo-post');
    fixture.componentRef.setInput('media', [image]);
    const grid = fixture.componentInstance;
    grid.open(image);
    grid.onError(image);
    await TestBed.inject(Session).auth.logout();
    http
      .expectOne('/api/posts/photo-post')
      .flush({ post: testPost('photo-post', { media: [media('first', { url: '/different' })] }) });
    await settle();
    fixture.detectChanges();
    expect(grid.opened()).toBeFalsy();
    expect(fixture.nativeElement.querySelector('img')).toBeNull();
  });

  it('renders nothing without images', () => {
    const fixture = TestBed.createComponent(MediaGrid);
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('.media-grid')).toBeNull();
  });
});

describe('QuoteEmbed with images', () => {
  beforeEach(() => setup());

  it('previews the quoted post’s images inside the embed', () => {
    const fixture = TestBed.createComponent(QuoteEmbed);
    fixture.componentRef.setInput('quote', {
      id: 'q',
      post: testPost('q', { kind: 'post', body: '', media: [media('m1', { altText: 'Map' })] }),
    });
    fixture.detectChanges();
    const thumbs = [
      ...fixture.nativeElement.querySelectorAll('.media-thumbs img'),
    ] as HTMLImageElement[];
    expect(thumbs.map((img) => img.alt)).toEqual(['Map']);
  });
});
