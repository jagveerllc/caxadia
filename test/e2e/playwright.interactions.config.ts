import { defineConfig } from '@playwright/test';

// Offline fixtures serve the built web bundle. The Compose suites use playwright.config.ts.
export default defineConfig({
  testDir: './interactions',
  outputDir: process.env['CI'] ? '../../ci-reports/interactions' : './test-results/interactions',
  workers: 1,
  timeout: 60_000,
  expect: { timeout: 12_000 },
  forbidOnly: !!process.env['CI'],
  reporter: 'list',
  use: {
    baseURL: 'http://localhost',
    hasTouch: true,
    isMobile: true,
    viewport: { width: 390, height: 844 },
    screenshot: 'only-on-failure',
    actionTimeout: 15_000,
  },
});
