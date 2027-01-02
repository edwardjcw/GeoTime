// Measures and photographs planets, to compare the look of the app before and after a change.
//
//   npm run realism -- --out <dir> [--seeds 42,7,1234] [--ages 4500,3500,2000,500,0]
//                      [--only history|images] [--from <dir>]
//
// "history" runs each seed through the simulation and saves, per age (Ma ago), the maps the
// client displays and the terrain metrics. "images" shows saved maps in the real frontend and
// photographs them, so two renderers can be compared on identical terrain (--from names the
// directory holding the maps, default --out; --web names another copy of the frontend to build,
// which must sit under this repository to find node_modules). Each run uses its own backend, built
// into its own folder, so the repository can be edited and built meanwhile.
import { spawn, spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { parseArgs } from 'node:util';

const { values: args } = parseArgs({
  options: {
    out: { type: 'string' },
    from: { type: 'string' },
    seeds: { type: 'string', default: '42,7,1234' },
    ages: { type: 'string', default: '4500,3500,2000,500,0' },
    only: { type: 'string' },
    web: { type: 'string', default: '.' },
    port: { type: 'string', default: '5177' },
  },
});
if (!args.out) throw new Error('--out <dir> is required');
const out = resolve(args.out);
const from = resolve(args.from ?? args.out);
const seeds = args.seeds.split(',').map(Number);
const ages = args.ages.split(',').map(Number).sort((a, b) => b - a);
const basePort = Number(args.port);

const GRID = 512;
const START_MA = 4500;
const MAX_STEP_MA = 100;
// The renderer's sun direction (5, 3, 5) as a point on the globe.
const SUN = { lat: 23, lon: 45 };

mkdirSync(out, { recursive: true });
const work = mkdtempSync(join(tmpdir(), 'geotime-realism-'));
const children = [];
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

function run(command, commandArgs, env = {}) {
  const r = spawnSync(command, commandArgs, { encoding: 'utf8', env: { ...process.env, ...env } });
  if (r.status !== 0) throw new Error(`${command} ${commandArgs.join(' ')} failed:\n${r.stdout}${r.stderr}`);
}

async function waitFor(url) {
  for (let i = 0; i < 120; i++) {
    try {
      if ((await fetch(url)).ok) return;
    } catch { /* not up yet */ }
    await sleep(500);
  }
  throw new Error(`${url} did not start`);
}

async function startBackend(port) {
  const base = `http://127.0.0.1:${port}`;
  children.push(spawn('dotnet', [join(work, 'api', 'GeoTime.Api.dll'), '--urls', base], {
    cwd: join(work, 'api'),
    stdio: 'ignore',
    env: {
      ...process.env,
      // Several run side by side: a few cores each, CPU only, and never the user's settings.
      DOTNET_PROCESSOR_COUNT: '4',
      GEOTIME_COMPUTE: 'cpu',
      GEOTIME_LLM_SETTINGS_PATH: join(work, `llm-${port}.json`),
      GEOTIME_PERF_LOG_DIR: join(work, `logs-${port}`),
    },
  }));
  await waitFor(`${base}/api/planet/status`);
  return base;
}

async function post(url, body) {
  const r = await fetch(url, {
    method: 'POST',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify(body),
  });
  if (!r.ok) throw new Error(`${url}: ${r.status} ${await r.text()}`);
  return r.json();
}

async function history(seed, port) {
  const base = await startBackend(port);
  await post(`${base}/api/planet/generate`, { seed });
  let age = START_MA;
  for (const target of ages) {
    while (age > target) {
      const deltaMa = Math.min(MAX_STEP_MA, age - target);
      await post(`${base}/api/simulation/advance`, { deltaMa });
      age -= deltaMa;
    }
    const name = `seed${seed}-${String(target).padStart(4, '0')}Ma`;
    const maps = await (await fetch(`${base}/api/state/bundle/binary`)).arrayBuffer();
    const metrics = await (await fetch(`${base}/api/diagnostics/terrain`)).json();
    writeFileSync(join(out, `${name}.bin`), Buffer.from(maps));
    writeFileSync(join(out, `${name}.json`), JSON.stringify(metrics, null, 2));
    const pct = (v) => `${(100 * v).toFixed(1)}%`;
    console.log(name, `land ${pct(metrics.landFraction)}`, `lowland ${pct(metrics.lowlandFraction)}`,
      `shelf ${pct(metrics.shelfFraction)}`, `>4km ${pct(metrics.highMountainFraction)}`,
      `coast ${metrics.medianCoastLandM.toFixed(0)}/${metrics.medianCoastSeaM.toFixed(0)} m`,
      `dimension ${metrics.coastDimension.toFixed(2)}`);
  }
}

/** Highest sunlit mountain, so the close view always has relief in it. */
function closeTarget(heights) {
  const rad = Math.PI / 180;
  let best = -Infinity;
  let view = SUN;
  for (let i = 0; i < GRID * GRID; i++) {
    const lat = 90 - ((Math.floor(i / GRID) + 0.5) * 180) / GRID;
    const lon = (((i % GRID) + 0.5) * 360) / GRID - 180;
    const sunHeight = Math.sin(lat * rad) * Math.sin(SUN.lat * rad)
      + Math.cos(lat * rad) * Math.cos(SUN.lat * rad) * Math.cos((lon - SUN.lon) * rad);
    if (Math.abs(lat) > 60 || sunHeight < 0.5 || sunHeight > 0.85 || heights[i] <= best) continue;
    best = heights[i];
    view = { lat, lon };
  }
  return view;
}

async function images() {
  const { chromium } = await import('@playwright/test');
  const names = readdirSync(from).filter((f) => f.endsWith('.bin')).map((f) => f.slice(0, -4))
    .filter((n) => seeds.some((s) => n.startsWith(`seed${s}-`)) && ages.some((a) => n.endsWith(`-${String(a).padStart(4, '0')}Ma`)));
  const apiBase = await startBackend(basePort + 50);
  await post(`${apiBase}/api/planet/generate`, { seed: 1 });
  const dist = join(work, 'web');
  const vite = 'node_modules/vite/bin/vite.js';
  run(process.execPath, [vite, 'build', resolve(args.web), '--outDir', dist, '--bypass-lock'], { VITE_API_BASE: apiBase });
  const webPort = basePort + 51;
  const web = `http://127.0.0.1:${webPort}`;
  children.push(spawn(process.execPath, [vite, 'preview', resolve(args.web), '--outDir', dist, '--host', '127.0.0.1',
    '--port', String(webPort), '--strictPort', '--bypass-lock'], { stdio: 'ignore' }));
  await waitFor(web);

  const browser = await chromium.launch({ args: ['--use-angle=swiftshader', '--enable-unsafe-swiftshader'] });
  try {
    for (const name of names) {
      const maps = readFileSync(join(from, `${name}.bin`));
      const heights = new Float32Array(maps.buffer.slice(maps.byteOffset, maps.byteOffset + GRID * GRID * 4));
      const close = closeTarget(heights);
      const views = {
        orbit: [15, SUN.lon, 2.9],
        dusk: [0, SUN.lon - 80, 2.9],
        close: [close.lat, close.lon, 1.45],
        night: [-SUN.lat, SUN.lon - 180, 2.9],
      };
      await Promise.all(Object.entries(views).map(async ([view, camera]) => {
        const page = await browser.newPage({ viewport: { width: 1400, height: 1000 } });
let shaderError = '';
        page.on('console', (m) => { if (/THREE.WebGLProgram/.test(m.text())) shaderError ||= m.text(); });
        const headers = { 'access-control-allow-origin': web };
        await page.route('**/api/state/bundle/binary', (r) => r.fulfill({ body: maps, contentType: 'application/octet-stream', headers }));
        // Nothing may replace the saved maps.
        await page.route('**/api/simulation/advance', (r) => r.abort());
        await page.routeWebSocket('**/hubs/**', (ws) => ws.close());
        const shown = page.waitForResponse('**/api/state/bundle/binary');
        await page.goto(`${web}/#view=${camera.join(',')}`);
        await shown;
        await page.waitForTimeout(1500);
        await page.screenshot({ path: join(out, `${name}-${view}.png`), clip: { x: 280, y: 62, width: 840, height: 840 } });
        await page.close();
        if (shaderError) throw new Error(shaderError);
      }));
      console.log(`${name}: photographed`);
    }
  } finally {
    await browser.close();
  }
}

try {
  run('dotnet', ['build', 'backend/GeoTime.Api/GeoTime.Api.csproj', '-c', 'Release', '-o', join(work, 'api'), '-v', 'q', '--nologo']);
  if (args.only !== 'images') await Promise.all(seeds.map((seed, i) => history(seed, basePort + i)));
  if (args.only !== 'history') await images();
} finally {
  for (const child of children) child.kill();
  await sleep(500);
  if (existsSync(work)) rmSync(work, { recursive: true, force: true, maxRetries: 5, retryDelay: 500 });
}
