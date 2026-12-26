import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';

const BASE = '/api';

/** `/api/workspaces/{slug}`: a workspace's own routes. */
export function workspacePath(slug: string): string {
  return `/workspaces/${encodeURIComponent(slug)}`;
}

/**
 * The API as promises, with paths below `/api` and an `Idempotency-Key` where a repeated request must not create
 * something twice. Every page shows its failures where they happened, so none is also a toast.
 */
@Injectable({ providedIn: 'root' })
export class Api {
  private readonly http = inject(HttpClient);

  get<T>(
    path: string,
    params: Record<string, string | number | undefined> = {},
    headers?: Record<string, string>
  ): Promise<T> {
    let query = new HttpParams();
    for (const [key, value] of Object.entries(params))
      if (value !== undefined && value !== '') query = query.set(key, value);
    return firstValueFrom(
      this.http.get<T>(BASE + path, { params: query, headers, ...inlineErrors() })
    );
  }

  post<T>(path: string, body: unknown = {}, key?: string): Promise<T> {
    return firstValueFrom(
      this.http.post<T>(BASE + path, body, {
        ...inlineErrors(),
        ...(key ? { headers: { 'Idempotency-Key': key } } : {}),
      })
    );
  }

  patch<T>(path: string, body: unknown): Promise<T> {
    return firstValueFrom(this.http.patch<T>(BASE + path, body, inlineErrors()));
  }

  put<T = void>(path: string, body: unknown = {}): Promise<T> {
    return firstValueFrom(this.http.put<T>(BASE + path, body, inlineErrors()));
  }

  delete<T = void>(path: string): Promise<T> {
    return firstValueFrom(this.http.delete<T>(BASE + path, inlineErrors()));
  }
}
