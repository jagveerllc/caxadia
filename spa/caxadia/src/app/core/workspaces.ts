import { Injectable, computed } from '@angular/core';
import { Workspaces } from '@jagveerllc/platform/shell';
import type { Workspace } from '@/api/types';

/**
 * The signed-in person's workspaces and the current one. In Caxadia the current workspace is who they publish as:
 * themselves, or a team's profile. The feeds are the same whichever is current.
 */
@Injectable({ providedIn: 'root' })
export class WorkspaceService extends Workspaces<Workspace> {
  /** The current workspace, when it is a team. */
  readonly team = computed(() => {
    const current = this.current();
    return current?.kind === 'Team' ? current : null;
  });
}
