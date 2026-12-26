import {
  Component,
  ElementRef,
  OnDestroy,
  computed,
  inject,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { APP_CONFIG } from '@/core/config';
import { DESCRIBE_IMAGES } from '@/core/preferences';
import { errorMessage } from '@jagveerllc/platform/http';
import { Preferences } from '@jagveerllc/platform/preferences';
import { Icon } from '@/shared/components/icon';
import type { Media } from '@/api/types';
import { ACCEPTED_IMAGE_TYPES, MediaApi, checkImageFile } from './media.service';

interface Attachment {
  key: string;
  /** The chosen file; null for an image already on the post being edited (`load`). */
  file: File | null;
  preview: string;
  media: Media | null;
  altText: string;
  savedAltText: string;
  uploading: boolean;
  error: string | null;
}

/** Shared only with the owner of a single in-memory draft, even while its form is unmounted. */
export class AttachmentBuffer {
  readonly items = signal<Attachment[]>([]);
  readonly problem = signal('');
  /** The uploaded images' ids, in the order shown. */
  readonly ids = computed(() =>
    this.items().flatMap((item) => (item.media ? [item.media.id] : []))
  );
  /** Starts from images already on a post (editing it), in their order. */
  load(media: readonly Media[]): void {
    this.clear();
    this.items.set(
      media.map((image) => ({
        key: image.id,
        file: null,
        preview: image.url,
        media: image,
        altText: image.altText ?? '',
        savedAltText: image.altText ?? '',
        uploading: false,
        error: null,
      }))
    );
  }
  clear(): void {
    for (const item of this.items()) revoke(item);
    this.items.set([]);
    this.problem.set('');
  }
}

/**
 * The images of a post that is being written: each is uploaded as soon as it's chosen (the server
 * re-encodes it and strips its metadata), previewed, and always asks for alt text, which is saved
 * before the post is. `choose()` opens the file picker; whoever sends the post waits for `ready()` and calls
 * `saveAltText()` first. The images are in the `buffer`, which can start from those of a saved post.
 */
@Component({
  selector: 'app-media-attach',
  imports: [Icon],
  template: `
    @if (items().length) {
      <ul class="attachments" aria-label="Images">
        @for (item of items(); track item.key; let i = $index) {
          <li class="attachment" [class.attachment-failed]="item.error">
            <img class="attachment-preview" [src]="item.preview" alt="" />
            <div class="attachment-fields">
              <label class="attachment-label" [for]="'alt-' + item.key"
                >Describe image {{ i + 1 }}{{ asks() ? ' (required)' : '' }}</label
              ><textarea
                class="textarea"
                [id]="'alt-' + item.key"
                rows="2"
                [maxLength]="config.settings.media.maxAltTextCharacters"
                [value]="item.altText"
                [disabled]="disabled()"
                placeholder="What’s in this image? Alt text describes it to people who can’t see it."
                (input)="setAltText(item, $any($event.target).value)"
              ></textarea>
              @if (item.uploading) {
                <span class="small-text muted" role="status">Uploading…</span>
              }
              @if (item.error) {
                <span class="form-error" role="alert"
                  >{{ item.error }}
                  <button type="button" class="quiet-button" (click)="upload(item)">
                    Retry
                  </button></span
                >
              }
            </div>
            <button
              type="button"
              class="icon-button"
              [attr.aria-label]="'Remove image ' + (i + 1)"
              [disabled]="disabled()"
              (click)="remove(item)"
            >
              <app-icon name="close" />
            </button>
          </li>
        }
      </ul>
      @if (!config.settings.media.requireAltText) {
        <label class="attachments-reminder"
          ><input
            type="checkbox"
            [checked]="reminder()"
            (change)="preferences.set(describe, $any($event.target).checked)"
          />
          Remind me to describe images
          @if (reminder()) {
            <span class="muted">(each needs a description before you post)</span>
          }
        </label>
      }
    }
    @if (problem()) {
      <p class="form-error" role="alert">{{ problem() }}</p>
    }
    <input
      #picker
      type="file"
      class="sr-only"
      tabindex="-1"
      aria-hidden="true"
      [accept]="accept"
      multiple
      (change)="pick(picker)"
    />
  `,
  styles: `
    .attachments {
      list-style: none;
      margin: 0.5rem 0 0;
      padding: 0;
      display: grid;
      gap: 0.6rem;
    }
    .attachment {
      display: flex;
      gap: 0.7rem;
      align-items: flex-start;
      padding: 0.5rem;
      border: 1px solid var(--color-line);
      border-radius: 0.6rem;
    }
    .attachments-reminder {
      display: block;
      margin-top: 0.5rem;
      font-size: 0.75rem;
      color: var(--color-fg-2);
    }
    .attachment-failed {
      border-color: var(--color-danger-fg);
    }
    .attachment-preview {
      width: 4.5rem;
      height: 4.5rem;
      object-fit: cover;
      border-radius: 0.4rem;
      flex-shrink: 0;
      background: var(--color-surface-2);
    }
    .attachment-fields {
      flex: 1;
      min-width: 0;
      display: grid;
      gap: 0.25rem;
    }
    .attachment-label {
      font-size: 0.75rem;
      color: var(--color-fg-2);
    }
    .attachment-fields textarea {
      font-size: 0.75rem;
      min-height: 2.6rem;
      resize: vertical;
    }
  `,
})
export class MediaAttach implements OnDestroy {
  readonly config = inject(APP_CONFIG);
  protected readonly preferences = inject(Preferences);
  protected readonly describe = DESCRIBE_IMAGES;
  protected readonly reminder = this.preferences.value(DESCRIBE_IMAGES);
  private readonly mediaApi = inject(MediaApi);
  readonly disabled = input(false);
  readonly accept = ACCEPTED_IMAGE_TYPES.join(',');
  private readonly picker = viewChild.required<ElementRef<HTMLInputElement>>('picker');
  private readonly local = new AttachmentBuffer();
  readonly buffer = input(this.local);

  get items() {
    return this.buffer().items;
  }
  get problem() {
    return this.buffer().problem;
  }

  readonly full = computed(
    () => this.items().length >= this.config.settings.media.maxImagesPerPost
  );
  /** The server requires alt text, or this person asked to be reminded of it. */
  protected readonly asks = computed(
    () => this.config.settings.media.requireAltText || this.reminder()
  );
  /**
   * Every image uploaded, none failed, and alt text present where it is asked for (an image already
   * on the post without any may stay so: the server asks it of new uploads only).
   */
  readonly ready = computed(() =>
    this.items().every(
      (item) => item.media !== null && !item.uploading && (!this.asks() || described(item))
    )
  );

  choose(): void {
    if (this.full() || this.disabled()) return;
    this.picker().nativeElement.click();
  }

  pick(input: HTMLInputElement): void {
    const files = [...(input.files ?? [])];
    input.value = '';
    this.problem.set('');
    const room = this.config.settings.media.maxImagesPerPost - this.items().length;
    if (files.length > room)
      this.problem.set(`Attach at most ${this.config.settings.media.maxImagesPerPost} images.`);
    for (const file of files.slice(0, Math.max(0, room))) {
      const refused = checkImageFile(file, this.config.settings.media.maxImageBytes);
      if (refused) {
        this.problem.set(refused);
        continue;
      }
      const item: Attachment = {
        key: crypto.randomUUID(),
        file,
        preview: URL.createObjectURL(file),
        media: null,
        altText: '',
        savedAltText: '',
        uploading: false,
        error: null,
      };
      this.items.update((items) => [...items, item]);
      void this.upload(item);
    }
  }

  async upload(item: Attachment): Promise<void> {
    if (!item.file) return;
    this.patch(item.key, { uploading: true, error: null });
    try {
      // Alt text follows at publish (saveAltText), so the bytes alone are the request and the key
      // makes a retry of the same file replay the first upload rather than store it twice.
      const media = await this.mediaApi.upload(item.file, undefined, item.key);
      this.patch(item.key, { media, uploading: false, savedAltText: media.altText ?? '' });
    } catch (e) {
      this.patch(item.key, { uploading: false, error: errorMessage(e) });
    }
  }

  setAltText(item: Attachment, altText: string): void {
    this.patch(item.key, { altText });
  }

  remove(item: Attachment): void {
    revoke(item);
    this.items.update((items) => items.filter((other) => other.key !== item.key));
    this.problem.set('');
  }

  /** Saves alt text written or changed since its image was uploaded (before the post takes it). */
  async saveAltText(): Promise<void> {
    for (const item of this.items()) {
      if (!item.media || item.altText.trim() === item.savedAltText) continue;
      const media = await this.mediaApi.updateAltText(item.media.id, item.altText);
      this.patch(item.key, { media, savedAltText: media.altText ?? '' });
    }
  }

  ngOnDestroy(): void {
    this.local.clear();
  }

  private patch(key: string, changes: Partial<Attachment>): void {
    this.items.update((items) =>
      items.map((item) => (item.key === key ? { ...item, ...changes } : item))
    );
  }
}

/** Alt text written, or an image already on the post that never had any. */
function described(item: Attachment): boolean {
  return item.altText.trim().length > 0 || (item.file === null && !item.savedAltText);
}

/** Only a chosen file's preview is an object URL; a loaded image's is its own address. */
function revoke(item: Attachment): void {
  if (item.file) URL.revokeObjectURL(item.preview);
}
