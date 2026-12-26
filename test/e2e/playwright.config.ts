// End-to-end specs against a running compose stack; test/e2e/run.sh starts one and picks the project. One worker: the
// specs share their people.
import { defineConfig, devices } from '@playwright/test';
import { APP } from './lib/env.ts';

const project = (name: 'private' | 'public') => ({
  name,
  use: { ...devices['Desktop Chrome'], viewport: { width: 1280, height: 900 } },
});

export default defineConfig({
  testDir: './specs',
  outputDir: './test-results/artifacts',
  globalSetup: './global-setup.ts',
  workers: 1,
  fullyParallel: false,
  forbidOnly: !!process.env['CI'],
  retries: 0,
  timeout: 180_000,
  expect: { timeout: 15_000 },
  reporter: [['list'], ['html', { open: 'never', outputFolder: './playwright-report' }]],
  use: {
    baseURL: APP,
    headless: true,
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    actionTimeout: 15_000,
    navigationTimeout: 30_000,
  },
  // The same specs for both instance variants; run.sh passes --project=<variant> with E2E_VARIANT set to match.
  projects: [project('private'), project('public')],
});
