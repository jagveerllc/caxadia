import { provideProfiles } from '@jagveerllc/platform/profiles';
import { startApp } from '@jagveerllc/platform/start';
import { pages, routes } from './app/app.routes';
import type { Settings } from './app/core/config';
import { WorkspaceService } from './app/core/workspaces';

void startApp<Settings>(() => ({
  routes,
  pages,
  workspaces: WorkspaceService,
  api: { links: { 'role-not-allowed': [['Manage in your account', 'manageWorkspace']] } },
  providers: [provideProfiles()],
}));
