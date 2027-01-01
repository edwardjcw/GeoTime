import { mkdirSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { defineConfig, devices } from '@playwright/test';
import { apiBase, apiPort, webBase, webPort } from './e2e/helpers/env';

const isCI = !!process.env.CI;

// Several copies can run side by side, each with its own GEOTIME_E2E_API_PORT and
// GEOTIME_E2E_WEB_PORT, so everything a run writes is kept apart by port.
const runDir = join(tmpdir(), `geotime-e2e-${apiPort}`);
mkdirSync(runDir, { recursive: true });

// Set GEOTIME_E2E_NO_BUILD=1 to use an existing backend build. Parallel copies need
// it: they would otherwise compile into the same bin/ and obj/ folders.
const noBuild = process.env.GEOTIME_E2E_NO_BUILD === '1' ? ' --no-build' : '';

export default defineConfig({
  testDir: './e2e',
  outputDir: webPort === 4173 ? 'test-results' : `test-results/web-${webPort}`,
  timeout: 60_000,
  expect: { timeout: 15_000 },
  fullyParallel: false,
  workers: 1,
  retries: isCI ? 2 : 0,
  use: {
    baseURL: webBase,
    headless: true,
    screenshot: 'only-on-failure',
    launchOptions: {
      // Render WebGL in software: same result on every machine, GPU left alone.
      args: ['--use-angle=swiftshader', '--enable-unsafe-swiftshader'],
    },
  },
  projects: [
    {
      name: 'chromium',
      use: { ...devices['Desktop Chrome'] },
    },
  ],
  // The servers inherit this process's environment, including GEOTIME_COMPUTE.
  webServer: [
    {
      command:
        `dotnet run${noBuild} --project backend/GeoTime.Api/GeoTime.Api.csproj --no-launch-profile -- --urls ${apiBase}`,
      url: `${apiBase}/api/planet/status`,
      env: {
        // Keep the developer's real settings and logs out of the tests.
        GEOTIME_LLM_SETTINGS_PATH: join(runDir, 'llm-settings.json'),
        GEOTIME_PERF_LOG_DIR: process.env.GEOTIME_PERF_LOG_DIR ?? join(runDir, 'logs'),
      },
      reuseExistingServer: false,
      timeout: 120_000,
    },
    {
      command: 'node e2e/start-preview.mjs',
      url: webBase,
      env: {
        VITE_API_BASE: apiBase,
        GEOTIME_E2E_WEB_PORT: String(webPort),
      },
      reuseExistingServer: false,
      timeout: 120_000,
    },
  ],
});
