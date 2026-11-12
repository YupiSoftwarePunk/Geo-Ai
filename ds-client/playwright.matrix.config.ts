import { defineConfig } from '@playwright/test';
import base from './playwright.config.js';

export default defineConfig({
  ...base,
  testMatch: 'browser-accessibility.spec.ts',
  outputDir: 'playwright-matrix.local/results',
  reporter: [
    ['list'],
    ['html', { open: 'never', outputFolder: 'playwright-matrix.local/html' }],
    ['json', { outputFile: 'playwright-matrix.local/results/matrix.json' }],
  ],
  projects: [
    { name: 'chrome', use: { browserName: 'chromium', channel: 'chrome' } },
    { name: 'edge', use: { browserName: 'chromium', channel: 'msedge' } },
    { name: 'firefox', use: { browserName: 'firefox' } },
  ],
});
