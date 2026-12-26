// HTTP API client for the specs. The overlay turns the request limits off (compose.e2e.yaml), so nothing here waits.
import { API, APP } from './env.ts';
import { accessToken } from './accounts.ts';

export const sleep = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

/**
 * fetch() through the app's nginx, retrying when nginx itself answers 502, 503 or 504 with its own HTML page (it lost
 * the backend for a moment: on a busy machine Docker's DNS can time out). The API's own errors are JSON and are
 * returned as they are, so a real 502 (`storage-unavailable`) still fails a spec.
 */
export async function appFetch(url: string | URL, init?: RequestInit): Promise<Response> {
  for (let attempt = 0; ; attempt++) {
    const res = await fetch(url, init);
    const gateway =
      [502, 503, 504].includes(res.status) && (res.headers.get('content-type') ?? '').includes('text/html');
    if (!gateway || attempt >= 3) return res;
    await res.arrayBuffer();
    await sleep(2_000);
  }
}

export type Upload = { name: string; type: string; bytes: Buffer };

/** What a spec reads of an answer that has no type here: a wrong name fails its assertion. */
// eslint-disable-next-line @typescript-eslint/no-explicit-any
export type Json = any;

export type Res<T = Json> = { status: number; body: T; text: string; headers: Headers };

async function answer<T>(res: Response): Promise<Res<T>> {
  const text = await res.text();
  let parsed: unknown = text;
  try {
    parsed = text ? JSON.parse(text) : null;
  } catch {
    // Not JSON (nginx's own error pages): keep the text.
  }
  return { status: res.status, body: parsed as T, text, headers: res.headers };
}

/** Where a request's credentials come from: a person's token from Accounts, a fixed bearer (an agent's cax_ token), or none. */
export type Credentials = { user: string } | { bearer: string } | null;

export class Api {
  constructor(
    readonly label: string,
    private readonly credentials: Credentials
  ) {}

  static anonymous(): Api {
    return new Api('anonymous', null);
  }

  async authorization(): Promise<string | null> {
    if (!this.credentials) return null;
    return 'user' in this.credentials
      ? `Bearer ${await accessToken(this.credentials.user)}`
      : `Bearer ${this.credentials.bearer}`;
  }

  /** Any request; `path` is under /api unless it starts with `//` (then it's relative to the app: `//mcp`). */
  async request<T = Json>(
    method: string,
    path: string,
    body?: unknown,
    extra: Record<string, string> = {}
  ): Promise<Res<T>> {
    const url = path.startsWith('//') ? APP + path.slice(1) : API + path;
    const headers: Record<string, string> = { accept: 'application/json', ...extra };
    const authorization = await this.authorization();
    if (authorization) headers['authorization'] = authorization;
    if (body !== undefined) headers['content-type'] = 'application/json';
    return answer<T>(
      await appFetch(url, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) })
    );
  }

  get<T = Json>(path: string, query?: Record<string, string | number | undefined | null>): Promise<Res<T>> {
    const params = new URLSearchParams();
    for (const [k, v] of Object.entries(query ?? {})) if (v !== undefined && v !== null) params.set(k, String(v));
    const qs = params.toString();
    return this.request<T>('GET', qs ? `${path}?${qs}` : path);
  }
  post<T = Json>(path: string, body?: unknown, headers?: Record<string, string>): Promise<Res<T>> {
    return this.request<T>('POST', path, body, headers);
  }
  put<T = Json>(path: string, body?: unknown): Promise<Res<T>> {
    return this.request<T>('PUT', path, body);
  }
  patch<T = Json>(path: string, body?: unknown): Promise<Res<T>> {
    return this.request<T>('PATCH', path, body);
  }
  delete<T = Json>(path: string): Promise<Res<T>> {
    return this.request<T>('DELETE', path);
  }

  /** A multipart upload (`file` plus form fields), as the composer and avatar editors send it. */
  async upload<T = Json>(
    method: string,
    path: string,
    file: Upload,
    fields: Record<string, string> = {},
    extra: Record<string, string> = {}
  ): Promise<Res<T>> {
    const form = new FormData();
    form.set('file', new Blob([new Uint8Array(file.bytes)], { type: file.type }), file.name);
    for (const [k, v] of Object.entries(fields)) form.set(k, v);
    const headers: Record<string, string> = { accept: 'application/json', ...extra };
    const authorization = await this.authorization();
    if (authorization) headers['authorization'] = authorization;
    return answer<T>(await appFetch(API + path, { method, headers, body: form }));
  }

  /** The body of a request that must succeed with `status` (any 2xx when omitted); otherwise throws with the details. */
  async ok<T = Json>(method: string, path: string, body?: unknown, status?: number): Promise<T> {
    const res = await this.request<T>(method, path, body);
    if (status ? res.status !== status : res.status < 200 || res.status > 299)
      throw new Error(
        `${this.label}: ${method} ${path} → ${res.status} (expected ${status ?? '2xx'}): ${res.text.slice(0, 300)}`
      );
    return res.body;
  }
}

/** A ProblemDetails body without its per-request traceId, to compare two "not found" answers. */
export function problemShape(body: unknown): unknown {
  if (!body || typeof body !== 'object') return body;
  const { traceId: _traceId, ...rest } = body as Record<string, unknown>;
  return rest;
}
