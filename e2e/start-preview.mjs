// Builds the frontend and serves it for the E2E tests. playwright.config.ts passes
// the backend address in VITE_API_BASE, which is compiled into the bundle.
import { spawn, spawnSync } from 'node:child_process';

const port = process.env.GEOTIME_E2E_WEB_PORT ?? '4173';
const env = {
  ...process.env,
  VITE_API_BASE: process.env.VITE_API_BASE ?? 'http://127.0.0.1:5000',
};
// Separate from dist/, and per port, because parallel copies use different backends.
const outDir = `node_modules/.cache/geotime-e2e/dist-${port}`;
const vite = 'node_modules/vite/bin/vite.js';

// Vite allows one build and one preview per project by default (--bypass-lock).
// Parallel copies are intended here, and --strictPort still catches a port clash.
const build = spawnSync(process.execPath, [vite, 'build', '--outDir', outDir, '--bypass-lock'], {
  stdio: 'inherit',
  env,
});

if (build.error) {
  console.error(build.error.message);
}

if (build.status !== 0) {
  process.exit(build.status ?? 1);
}

const preview = spawn(
  process.execPath,
  [
    vite, 'preview', '--outDir', outDir, '--host', '127.0.0.1', '--port', port, '--strictPort',
    '--bypass-lock',
  ],
  { stdio: 'inherit', env },
);

const stopPreview = () => {
  if (!preview.killed) {
    preview.kill();
  }
};

process.on('SIGINT', stopPreview);
process.on('SIGTERM', stopPreview);
preview.on('exit', (code) => process.exit(code ?? 0));
