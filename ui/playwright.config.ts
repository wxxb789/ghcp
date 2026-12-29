import { defineConfig } from '@playwright/test'

const baseURL = process.env.GHCP_E2E_BASE_URL
if (!baseURL)
  throw new Error('GHCP_E2E_BASE_URL must point at the freshly published ghcp (loopback only)')

const reportFile = process.env.GHCP_E2E_REPORT_FILE

/**
 * Browser proof for the published Dashboard. The harness (`build.fsx ui-e2e`) starts ghcp and the
 * mock on loopback ephemeral ports and passes the base URLs through the environment.
 *
 * One Chromium project per theme: every logical case runs twice, and a failing theme fails the case.
 * Workers stay at 1 so the two runs share one server state in a deterministic order.
 */
export default defineConfig({
  testDir: 'e2e',
  timeout: 60_000,
  expect: { timeout: 10_000 },
  retries: 0,
  workers: 1,
  fullyParallel: false,
  forbidOnly: true,
  reporter: reportFile ? [['json', { outputFile: reportFile }]] : [['list']],
  outputDir: 'test-results',
  use: {
    baseURL,
    viewport: { width: 1280, height: 900 },
    trace: 'retain-on-failure',
    screenshot: 'off',
    video: 'off',
  },
  projects: [
    { name: 'dark', use: { colorScheme: 'dark' } },
    { name: 'light', use: { colorScheme: 'light' } },
  ],
})
