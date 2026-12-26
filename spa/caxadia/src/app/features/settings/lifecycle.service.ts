import { HttpClient, HttpContext, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { inlineErrors } from '@jagveerllc/platform/http';
import { attachmentName, saveBlob } from '@jagveerllc/platform/ui';
import { Api, workspacePath } from '@/core/api';
import type { DataExport } from '@/api/types';

/**
 * Exports of the account and of a team (docs/api.md "Data lifecycle").
 * Every failure is shown where it happened, so no request here adds an error toast.
 */
@Injectable({ providedIn: 'root' })
export class LifecycleService {
  private readonly api = inject(Api);
  private readonly http = inject(HttpClient);
  private readonly base = '/api';

  async exports(): Promise<DataExport[]> {
    return (await this.api.get<{ items: DataExport[] }>('/me/exports')).items;
  }
  exportAccount(): Promise<DataExport> {
    return this.api.post<DataExport>('/me/exports');
  }
  exportTeam(slug: string): Promise<DataExport> {
    return this.api.post<DataExport>(`${workspacePath(slug)}/exports`);
  }

  /**
   * Saves a ready export. The download needs the signed-in person's token, so it is fetched here
   * and handed to the browser as a file; it is never a plain link a cache or another tab could
   * reuse.
   */
  async download(item: DataExport): Promise<void> {
    if (!item.downloadUrl) return;
    const response = await firstValueFrom(
      this.http.get(`${this.base}${item.downloadUrl.replace(/^\/api/, '')}`, {
        responseType: 'blob',
        observe: 'response',
        context: inPlace(),
      })
    ).catch(async (error: unknown) => {
      throw await readable(error);
    });
    saveBlob(response.body!, attachmentName(response, `caxadia-${item.kind}-export.zip`));
  }
}

/** The refusal of a request for a file is a file too: its problem, read back, says why. */
async function readable(error: unknown): Promise<unknown> {
  if (!(error instanceof HttpErrorResponse && error.error instanceof Blob)) return error;
  try {
    const problem: unknown = JSON.parse(await error.error.text());
    return new HttpErrorResponse({ ...error, error: problem, url: error.url ?? undefined });
  } catch {
    return error;
  }
}

function inPlace(): HttpContext {
  return inlineErrors().context;
}
