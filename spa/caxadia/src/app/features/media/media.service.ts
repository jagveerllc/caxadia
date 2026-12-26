import { HttpClient, HttpContext } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { inlineErrors } from '@jagveerllc/platform/http';
import type { Media } from '@/api/types';

/** The image types uploads accept; the server decides from the bytes and re-encodes every image. */
export const ACCEPTED_IMAGE_TYPES = ['image/png', 'image/jpeg', 'image/webp', 'image/gif'];

/**
 * Image uploads and alt text. Uploads go as `multipart/form-data`, so
 * they bypass the JSON `Api` helper, but like it they show failures in place (no error toast).
 */
@Injectable({ providedIn: 'root' })
export class MediaApi {
  private readonly http = inject(HttpClient);
  private readonly base = '/api';

  /** An unattached upload only its uploader can see, until a post takes it. */
  upload(file: Blob, altText?: string, idempotencyKey?: string): Promise<Media> {
    const form = new FormData();
    form.append('file', file, file instanceof File ? file.name : 'image');
    if (altText?.trim()) form.append('altText', altText.trim());
    return firstValueFrom(
      this.http.post<Media>(`${this.base}/media`, form, {
        context: inPlace(),
        ...(idempotencyKey ? { headers: { 'Idempotency-Key': idempotencyKey } } : {}),
      })
    );
  }

  updateAltText(id: string, altText: string): Promise<Media> {
    return firstValueFrom(
      this.http.patch<Media>(
        `${this.base}/media/${encodeURIComponent(id)}`,
        { altText: altText.trim() || null },
        { context: inPlace() }
      )
    );
  }
}

/** A message for a file the server would refuse anyway, before uploading it; null when it may go. */
export function checkImageFile(file: File, maxBytes: number): string | null {
  if (file.type.startsWith('video/')) return `${file.name} is a video. Posts take only images.`;
  if (!ACCEPTED_IMAGE_TYPES.includes(file.type))
    return `${file.name} isn't a PNG, JPEG, WebP or GIF image.`;
  if (file.size > maxBytes) return `${file.name} is larger than ${formatBytes(maxBytes)}.`;
  return null;
}

export function formatBytes(bytes: number): string {
  const [unit, name] =
    bytes >= 1024 ** 3 ? [1024 ** 3, 'GB'] : bytes >= 1024 ** 2 ? [1024 ** 2, 'MB'] : [1024, 'KB'];
  if (name === 'KB') return `${Math.ceil(bytes / unit)} KB`;
  return `${bytes % unit === 0 ? bytes / unit : (bytes / unit).toFixed(1)} ${name}`;
}

function inPlace(): HttpContext {
  return inlineErrors().context;
}
