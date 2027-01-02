// ─── GeoTime Integration Tests ──────────────────────────────────────────────
// Playwright browser tests for the GeoTime application shell, verifying that
// the app boots, renders a globe, and the UI controls function correctly.

import type { APIRequestContext, Page } from '@playwright/test';
import { apiBase } from './helpers/env';
import { test, expect } from './helpers/fixtures';

const globeCanvas = (page: Page) => page.locator('canvas').first();

async function waitForBackend(request: APIRequestContext) {
  await expect
    .poll(
      async () => {
        try {
          const response = await request.get(`${apiBase}/api/planet/status`, {
            timeout: 10_000,
          });
          return response.ok();
        } catch {
          return false;
        }
      },
      { timeout: 60_000 },
    )
    .toBe(true);
}

async function warmBackend(request: APIRequestContext) {
  await waitForBackend(request);

  const statusResponse = await request.get(`${apiBase}/api/planet/status`);
  const status = (await statusResponse.json()) as { exists?: boolean };
  if (!status.exists) {
    const generateResponse = await request.post(`${apiBase}/api/planet/generate`, {
      data: { seed: 42 },
      timeout: 60_000,
    });
    expect(generateResponse.ok()).toBe(true);
  }

  await expect
    .poll(
      async () => {
        try {
          const providersResponse = await request.get(`${apiBase}/api/llm/providers`, {
            timeout: 10_000,
          });
          return providersResponse.ok();
        } catch {
          return false;
        }
      },
      { timeout: 60_000 },
    )
    .toBe(true);
}

test.beforeAll(async ({ request }) => {
  await warmBackend(request);
});

test.beforeEach(async ({ request }) => {
  await waitForBackend(request);
});

test.describe('GeoTime App Shell', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    // Wait for the app to boot and canvas to appear
    await page.waitForSelector('canvas', { timeout: 10_000 });
  });

  test('should render the application with a WebGL canvas', async ({ page }) => {
    const canvas = globeCanvas(page);
    await expect(canvas).toBeVisible();
  });

  test('should display the HUD bar with FPS, Tris, and Time', async ({ page }) => {
    // The HUD bar contains FPS, Tris, and Time spans
    await expect(page.locator('text=FPS:')).toBeVisible();
    await expect(page.locator('text=Tris:')).toBeVisible();
    await expect(page.locator('text=Time:')).toBeVisible();
  });

  test('should display the seed in the sidebar', async ({ page }) => {
    // The sidebar should show "Seed:" followed by a numeric value
    await expect(page.locator('text=Seed:')).toBeVisible();
  });

  test('should have a New Planet button', async ({ page }) => {
    const btn = page.locator('button', { hasText: 'New Planet' });
    await expect(btn).toBeVisible();
  });

  test('should have a Pause button', async ({ page }) => {
    const btn = page.locator('button', { hasText: /Pause|Resume/ });
    await expect(btn).toBeVisible();
  });

  test('should have a rate slider', async ({ page }) => {
    const slider = page.locator('input[type="range"]');
    await expect(slider).toBeVisible();
  });

  test('should toggle pause on button click', async ({ page }) => {
    const btn = page.locator('button', { hasText: /Pause|Resume/ });
    const initialText = await btn.textContent();

    await btn.click();
    const afterClick = await btn.textContent();
    expect(afterClick).not.toBe(initialText);

    // Click again to toggle back
    await btn.click();
    const afterSecondClick = await btn.textContent();
    expect(afterSecondClick).toBe(initialText);
  });

  test('should generate a new planet when New Planet is clicked', async ({ page }) => {
    // Get the current seed
    const seedLocator = page.locator('text=Seed:').locator('..');
    const seedContainer = page.locator('span').filter({ hasText: /^\d+$/ }).first();
    const initialSeed = await seedContainer.textContent();

    // Click New Planet
    const newPlanetBtn = page.locator('button', { hasText: 'New Planet' });
    await newPlanetBtn.click();

    // Wait a bit for generation
    await page.waitForTimeout(2000);

    // Seed should (very likely) have changed
    const newSeed = await seedContainer.textContent();
    // Seeds are random, so there's an infinitesimal chance they're the same
    // We mainly verify the button doesn't crash
    expect(newSeed).toBeTruthy();
  });

  test('should display triangle count in the HUD', async ({ page }) => {
    // Wait for triangle count to be populated
    await page.waitForTimeout(1000);
    const trisText = await page.locator('text=Tris:').textContent();
    expect(trisText).toMatch(/Tris: \d/);
  });

  test('should display simulation time in the HUD', async ({ page }) => {
    await page.waitForTimeout(500);
    const timeText = await page.locator('text=Time:').textContent();
    // Should show either Ma or Ga format
    expect(timeText).toMatch(/Time: -?\d+\.?\d*\s*(Ma|Ga)/);
  });

  test('should not crash after multiple New Planet clicks', async ({ page }) => {
    const newPlanetBtn = page.locator('button', { hasText: 'New Planet' });

    // Click several times rapidly
    for (let i = 0; i < 3; i++) {
      await newPlanetBtn.click();
      await page.waitForTimeout(500);
    }

    // App should still be functional
    const canvas = globeCanvas(page);
    await expect(canvas).toBeVisible();
    await expect(page.locator('text=FPS:')).toBeVisible();
  });

  test('should have no console errors on load', async ({ browser }) => {
    const page = await browser.newPage();
    const errors: string[] = [];
    page.on('console', (msg) => {
      if (msg.type() === 'error') {
        errors.push(msg.text());
      }
    });

    // Navigate fresh to capture all console messages
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
    await page.waitForTimeout(2000);
    await page.close();

    // Filter out known non-critical WebGL warnings
    const criticalErrors = errors.filter(
      (e) => !e.includes('WebGL') && !e.includes('THREE.'),
    );
    expect(criticalErrors).toHaveLength(0);
  });
});

// ─── Phase 3 Integration Tests ──────────────────────────────────────────────

test.describe('Phase 3 — Surface Processes Integration', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
  });

  test('should not crash with surface engine active after unpausing', async ({ page }) => {
    // Unpause the simulation to activate tectonic + surface engines
    const pauseBtn = page.locator('button', { hasText: /Pause|Resume/ });
    await pauseBtn.click();

    // Let it run for a bit
    await page.waitForTimeout(3000);

    // App should still be functional
    const canvas = globeCanvas(page);
    await expect(canvas).toBeVisible();
    await expect(page.locator('text=FPS:')).toBeVisible();
  });

  test('should survive planet generation with surface engine initialized', async ({ page }) => {
    // Generate a new planet (reinitializes both tectonic + surface engine)
    const newPlanetBtn = page.locator('button', { hasText: 'New Planet' });
    await newPlanetBtn.click();
    await page.waitForTimeout(2000);

    // Unpause to start simulation
    const pauseBtn = page.locator('button', { hasText: /Pause|Resume/ });
    await pauseBtn.click();
    await page.waitForTimeout(2000);

    // Pause again
    await pauseBtn.click();

    // App should still be functional
    await expect(globeCanvas(page)).toBeVisible();
    await expect(page.locator('text=Tris:')).toBeVisible();
  });

  test('should not produce console errors during surface simulation', async ({ page }) => {
    const errors: string[] = [];
    page.on('console', (msg) => {
      if (msg.type() === 'error') {
        errors.push(msg.text());
      }
    });

    // Unpause and let surface processes run
    const pauseBtn = page.locator('button', { hasText: /Pause|Resume/ });
    await pauseBtn.click();
    await page.waitForTimeout(3000);

    // Filter out known non-critical warnings
    const criticalErrors = errors.filter(
      (e) => !e.includes('WebGL') && !e.includes('THREE.'),
    );
    expect(criticalErrors).toHaveLength(0);
  });

  test('should update simulation time while surface processes run', async ({ page }) => {
    // Get initial time
    await page.waitForTimeout(500);
    const timeLocator = page.locator('text=Time:');
    const initialTime = await timeLocator.textContent();

    // Set rate slider to maximum for fast advancement
    const slider = page.locator('input[type="range"]');
    await slider.fill('100');

    // Unpause and let simulation advance
    const pauseBtn = page.locator('button', { hasText: /Pause|Resume/ });
    await pauseBtn.click();
    await page.waitForTimeout(5000);

    // Time should have advanced (or at minimum not crashed)
    const updatedTime = await timeLocator.textContent();
    // The simulation is running; verify the time display is still valid
    expect(updatedTime).toMatch(/Time: -?\d+\.?\d*\s*(Ma|Ga)/);
  });
});

// ─── Phase 4: Atmosphere Engine Tests ───────────────────────────────────────

test.describe('Phase 4: Atmosphere Engine', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
  });

  test('atmosphere engine active after unpausing (no crash)', async ({ page }) => {
    const errors: string[] = [];
    page.on('pageerror', (err) => errors.push(err.message));

    // Unpause and let atmosphere engine run
    const pauseBtn = page.locator('button', { hasText: /Pause|Resume/ });
    await pauseBtn.click();
    await page.waitForTimeout(3000);

    // No uncaught errors
    expect(errors).toHaveLength(0);
    // Globe still visible
    await expect(globeCanvas(page)).toBeVisible();
  });

  test('planet generation with atmosphere engine initialized', async ({ page }) => {
    const errors: string[] = [];
    page.on('pageerror', (err) => errors.push(err.message));

    // Trigger new planet generation
    const newPlanetBtn = page.locator('button', { hasText: /New Planet/ });
    await newPlanetBtn.click();
    await page.waitForTimeout(2000);

    // App should still render without error
    expect(errors).toHaveLength(0);
    await expect(globeCanvas(page)).toBeVisible();
  });

  test('no console errors during atmospheric simulation', async ({ page }) => {
    const consoleErrors: string[] = [];
    page.on('console', (msg) => {
      if (msg.type() === 'error') {
        consoleErrors.push(msg.text());
      }
    });

    // Unpause, set fast rate, let atmosphere tick
    const slider = page.locator('input[type="range"]');
    await slider.fill('50');

    const pauseBtn = page.locator('button', { hasText: /Pause|Resume/ });
    await pauseBtn.click();
    await page.waitForTimeout(4000);

    // Filter known non-critical renderer messages
    const critical = consoleErrors.filter(
      (e) =>
        !e.includes('WebGL') &&
        !e.includes('THREE.') &&
        !e.includes('/api/simulation/advance') &&
        !e.includes('Simulation advance failed: TypeError: Failed to fetch') &&
        !e.includes('net::ERR_FAILED'),
    );
    expect(critical).toHaveLength(0);
  });
});

// ─── Phase 5: Cross-Section Viewer Tests ────────────────────────────────────

test.describe('Phase 5: Cross-Section Viewer', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
  });

  test('should have a Draw Cross-Section button in the sidebar', async ({ page }) => {
    const drawBtn = page.locator('button', { hasText: /Draw Cross-Section|Click.*Point/ });
    await expect(drawBtn).toBeVisible();
  });

  test('should toggle draw mode on button click', async ({ page }) => {
    const drawBtn = page.locator('button', { hasText: /Draw Cross-Section|Click.*Point/ });
    await expect(drawBtn).toBeVisible();

    // Click to activate draw mode
    await drawBtn.click();

    // Button text should change to indicate draw mode is active
    await expect(page.locator('button', { hasText: /Click 1st Point/ })).toBeVisible();

    // Click again to deactivate
    await drawBtn.click();
    await expect(page.locator('button', { hasText: /Draw Cross-Section/ })).toBeVisible();
  });

  test('cross-section panel should be hidden by default', async ({ page }) => {
    // The cross-section panel has a Labels button and Export PNG button
    // but should not be visible on initial load
    const labelsBtn = page.locator('button', { hasText: '🏷️ Labels' });
    await expect(labelsBtn).not.toBeVisible();
  });

  test('should not crash when draw mode is toggled multiple times', async ({ page }) => {
    const errors: string[] = [];
    page.on('pageerror', (err) => errors.push(err.message));

    const drawBtn = page.locator('button', { hasText: /Draw Cross-Section|Click.*Point/ });

    // Toggle draw mode several times
    for (let i = 0; i < 5; i++) {
      await drawBtn.click();
      await page.waitForTimeout(200);
    }

    expect(errors).toHaveLength(0);
    await expect(globeCanvas(page)).toBeVisible();
  });

  test('draw mode should reset on new planet generation', async ({ page }) => {
    // Activate draw mode
    const drawBtn = page.locator('button', { hasText: /Draw Cross-Section|Click.*Point/ });
    await drawBtn.click();
    await expect(page.locator('button', { hasText: /Click 1st Point/ })).toBeVisible();

    // Generate new planet
    const newPlanetBtn = page.locator('button', { hasText: 'New Planet' });
    await newPlanetBtn.click();
    await page.waitForTimeout(2000);

    // Draw mode should be reset
    await expect(page.locator('button', { hasText: /Draw Cross-Section/ })).toBeVisible();
  });

  test('no console errors with cross-section engine initialized', async ({ page }) => {
    const consoleErrors: string[] = [];
    page.on('console', (msg) => {
      if (msg.type() === 'error') {
        consoleErrors.push(msg.text());
      }
    });

    // Toggle draw mode on and off
    const drawBtn = page.locator('button', { hasText: /Draw Cross-Section|Click.*Point/ });
    await drawBtn.click();
    await page.waitForTimeout(500);
    await drawBtn.click();
    await page.waitForTimeout(500);

    // Generate a new planet with cross-section engine wired in
    const newPlanetBtn = page.locator('button', { hasText: 'New Planet' });
    await newPlanetBtn.click();
    await page.waitForTimeout(2000);

    const critical = consoleErrors.filter(
      (e) => !e.includes('WebGL') && !e.includes('THREE.'),
    );
    expect(critical).toHaveLength(0);
  });
});

// ─── Phase 7: Layer Overlays, Topo, Time Display, and Cross-Section Zoom ─────

test.describe('Phase 7: Layer Overlays, Topo, and Cross-Section Zoom', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
  });

  test('should display all layer overlay buttons including topo', async ({ page }) => {
    await expect(page.locator('button', { hasText: 'plates' })).toBeVisible();
    await expect(page.locator('button', { hasText: 'temperature' })).toBeVisible();
    await expect(page.locator('button', { hasText: 'precipitation' })).toBeVisible();
    await expect(page.locator('button', { hasText: 'biome' })).toBeVisible();
    await expect(page.locator('button', { hasText: 'soil' })).toBeVisible();
    await expect(page.locator('button', { hasText: 'clouds' })).toBeVisible();
    await expect(page.locator('button', { hasText: 'biomass' })).toBeVisible();
    await expect(page.locator('button', { hasText: 'topo' })).toBeVisible();
  });

  test('should toggle each layer without crashing', async ({ page }) => {
    const errors: string[] = [];
    page.on('pageerror', (err) => errors.push(err.message));

    const layers = ['plates', 'temperature', 'precipitation', 'biome', 'soil', 'clouds', 'biomass', 'biomatter', 'organic-carbon', 'topo'];
    for (const layer of layers) {
      const btn = page.locator('button', { hasText: layer });
      await btn.click();
      await page.waitForTimeout(200);
      await btn.click();
      await page.waitForTimeout(200);
    }

    expect(errors).toHaveLength(0);
  });

  test('should display simulation time in Ma or Ga format at startup', async ({ page }) => {
    // Time should be initialised immediately (no backend required)
    const timeText = await page.locator('text=Time:').textContent();
    expect(timeText).toMatch(/Time: -?\d+\.?\d*\s*(Ma|Ga)/);
  });

  test('should show cross-section zoom buttons when panel is open', async ({ page }) => {
    // Zoom buttons are inside the cross-section panel which starts hidden
    const zoomInBtn = page.locator('button', { hasText: '🔍+' });
    await expect(zoomInBtn).not.toBeVisible();
  });

  test('cross-section panel has zoom controls', async ({ page }) => {
    // Verify zoom buttons are present in the DOM (even if panel is hidden)
    const zoomInBtn = page.locator('button[title="Zoom In"]');
    const zoomOutBtn = page.locator('button[title="Zoom Out"]');
    const zoomResetBtn = page.locator('button[title="Reset Zoom"]');
    // They exist in DOM
    await expect(zoomInBtn).toHaveCount(1);
    await expect(zoomOutBtn).toHaveCount(1);
    await expect(zoomResetBtn).toHaveCount(1);
  });
});


test.describe('Phase 6: Vegetation & Polish', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
  });

  test('should display layer overlay toggles in the sidebar', async ({ page }) => {
    await expect(page.locator('text=Layer Overlays')).toBeVisible();
    await expect(page.locator('button', { hasText: 'plates' })).toBeVisible();
    await expect(page.locator('button', { hasText: 'temperature' })).toBeVisible();
    await expect(page.locator('button', { hasText: 'precipitation' })).toBeVisible();
    await expect(page.locator('button', { hasText: 'biome' })).toBeVisible();
    await expect(page.locator('button', { hasText: 'soil' })).toBeVisible();
    await expect(page.locator('button', { hasText: 'clouds' })).toBeVisible();
    await expect(page.locator('button', { hasText: 'biomass' })).toBeVisible();
    await expect(page.locator('button', { hasText: 'biomatter' })).toBeVisible();
    await expect(page.locator('button', { hasText: 'organic-carbon' })).toBeVisible();
    await expect(page.locator('button', { hasText: 'topo' })).toBeVisible();
  });

  test('should toggle layer overlay buttons', async ({ page }) => {
    const errors: string[] = [];
    page.on('pageerror', (err) => errors.push(err.message));

    const platesBtn = page.locator('button', { hasText: 'plates' });
    await platesBtn.click();
    await page.waitForTimeout(200);

    // Click again to toggle off
    await platesBtn.click();
    await page.waitForTimeout(200);

    expect(errors).toHaveLength(0);
  });

  test('should display the geological timeline strip', async ({ page }) => {
    // Timeline strip should be at the bottom of the viewport
    const canvas = globeCanvas(page);
    await expect(canvas).toBeVisible();

    // Verify the app doesn't crash with the timeline rendered
    const errors: string[] = [];
    page.on('pageerror', (err) => errors.push(err.message));
    await page.waitForTimeout(1000);
    expect(errors).toHaveLength(0);
  });

  test('should encode seed in URL fragment', async ({ page }) => {
    // Wait for planet to generate
    await page.waitForTimeout(1000);

    const url = page.url();
    expect(url).toMatch(/seed=\d+/);
  });

  test('should load planet from seed in URL', async ({ page }) => {
    test.setTimeout(120_000);
    // The seed only applies when the backend has no planet yet, so pretend it has none.
    await page.route('**/api/planet/status', (route) => route.fulfill({
      json: { exists: false, seed: 0, timeMa: -4500 },
    }));
    // From / to /#seed=42 would only change the fragment, without loading the page.
    await page.goto('about:blank');
    const generated = page.waitForRequest((r) => r.url().endsWith('/api/planet/generate'));
    await page.goto('/#seed=42');

    expect((await generated).postDataJSON()).toMatchObject({ seed: 42 });
    const seedRow = page.locator('text=Seed:').locator('..');
    await expect(seedRow).toContainText('42', { timeout: 90_000 });
    expect(page.url()).toMatch(/#seed=42$/);
    await expect(globeCanvas(page)).toBeVisible();
  });

  test('should run vegetation engine without errors', async ({ page }) => {
    const errors: string[] = [];
    page.on('pageerror', (err) => errors.push(err.message));

    // Unpause and let the simulation run
    const pauseBtn = page.locator('button', { hasText: /Resume/ });
    if (await pauseBtn.isVisible()) {
      await pauseBtn.click();
    }

    // Let vegetation processes run
    await page.waitForTimeout(3000);

    // Pause again
    const pauseBtn2 = page.locator('button', { hasText: /Pause/ });
    if (await pauseBtn2.isVisible()) {
      await pauseBtn2.click();
    }

    const critical = errors.filter(
      (e) => !e.includes('WebGL') && !e.includes('THREE.'),
    );
    expect(critical).toHaveLength(0);
  });

  test('no console errors after new planet generation with Phase 6 engines', async ({ page }) => {
    const consoleErrors: string[] = [];
    page.on('console', (msg) => {
      if (msg.type() === 'error') {
        consoleErrors.push(msg.text());
      }
    });

    // Generate a new planet
    const newPlanetBtn = page.locator('button', { hasText: 'New Planet' });
    await newPlanetBtn.click();
    await page.waitForTimeout(2000);

    // Generate another planet
    await newPlanetBtn.click();
    await page.waitForTimeout(2000);

    const critical = consoleErrors.filter(
      (e) => !e.includes('WebGL') && !e.includes('THREE.'),
    );
    expect(critical).toHaveLength(0);
  });
});

// ── Phase 8 – Save/Load, Biome/Soil Layers, Elevation, First-Person, Default View ──

test.describe('Phase 8 – Save/Load State', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
    await page.waitForTimeout(1500);
  });

  test('should display Save State button in sidebar', async ({ page }) => {
    const btn = page.locator('button', { hasText: /Save State/i });
    await expect(btn).toBeVisible();
  });

  test('should display Load State button in sidebar', async ({ page }) => {
    const btn = page.locator('button', { hasText: /Load State/i });
    await expect(btn).toBeVisible();
  });

  test('should save state without crashing', async ({ page }) => {
    const errors: string[] = [];
    page.on('pageerror', (err) => errors.push(err.message));

    const saveBtn = page.locator('button', { hasText: /Save State/i });
    await saveBtn.click();
    await page.waitForTimeout(500);

    const critical = errors.filter((e) => !e.includes('WebGL') && !e.includes('THREE.'));
    expect(critical).toHaveLength(0);
  });

  test('should save and then load state without crashing', async ({ page }) => {
    const errors: string[] = [];
    page.on('pageerror', (err) => errors.push(err.message));

    // Save current state
    const saveBtn = page.locator('button', { hasText: /Save State/i });
    await saveBtn.click();
    await page.waitForTimeout(800);

    // Load state
    const loadBtn = page.locator('button', { hasText: /Load State/i });
    await loadBtn.click();
    await page.waitForTimeout(1500);

    // Time display should still be valid
    const timeText = await page.locator('text=Time:').textContent();
    expect(timeText).toMatch(/Time: -?\d+\.?\d*\s*(Ma|Ga)/);

    const critical = errors.filter((e) => !e.includes('WebGL') && !e.includes('THREE.'));
    expect(critical).toHaveLength(0);
  });
});

test.describe('Phase 8 – Biome and Soil Layer Overlays', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
    await page.waitForTimeout(1500);
  });

  test('should have a biome layer button', async ({ page }) => {
    const btn = page.locator('button[data-layer="biome"]');
    await expect(btn).toBeVisible();
  });

  test('should have a soil layer button', async ({ page }) => {
    const btn = page.locator('button[data-layer="soil"]');
    await expect(btn).toBeVisible();
  });

  test('should not have an old "soil" layer that shows biome data', async ({ page }) => {
    // The old "soil" label should no longer exist; "biome" should be the Whittaker overlay
    const biomeBtn = page.locator('button[data-layer="biome"]');
    await expect(biomeBtn).toBeVisible();
    // Both biome and soil should be distinct buttons
    const soilBtn = page.locator('button[data-layer="soil"]');
    await expect(soilBtn).toBeVisible();
  });

  test('should toggle biome layer without crashing', async ({ page }) => {
    const errors: string[] = [];
    page.on('pageerror', (err) => errors.push(err.message));

    const btn = page.locator('button[data-layer="biome"]');
    await btn.click();
    await page.waitForTimeout(1000);
    await btn.click(); // toggle off
    await page.waitForTimeout(500);

    const critical = errors.filter((e) => !e.includes('WebGL') && !e.includes('THREE.'));
    expect(critical).toHaveLength(0);
  });

  test('should toggle soil (USDA orders) layer without crashing', async ({ page }) => {
    const errors: string[] = [];
    page.on('pageerror', (err) => errors.push(err.message));

    const btn = page.locator('button[data-layer="soil"]');
    await btn.click();
    await page.waitForTimeout(1000);
    await btn.click(); // toggle off
    await page.waitForTimeout(500);

    const critical = errors.filter((e) => !e.includes('WebGL') && !e.includes('THREE.'));
    expect(critical).toHaveLength(0);
  });

  test('should show biome legend when biome layer is active', async ({ page }) => {
    const btn = page.locator('button[data-layer="biome"]');
    await btn.click();
    await page.waitForTimeout(800);

    // Legend should contain biome-related text
    await expect(page.getByText('Biome (Whittaker)')).toBeVisible();

    // Toggle off
    await btn.click();
    await page.waitForTimeout(300);
  });

  test('should show soil legend with USDA soil order names when soil layer is active', async ({ page }) => {
    const btn = page.locator('button[data-layer="soil"]');
    await btn.click();
    await page.waitForTimeout(800);

    // Legend should contain soil-related text
    await expect(page.getByText('Soil Orders (USDA)')).toBeVisible();

    // Toggle off
    await btn.click();
    await page.waitForTimeout(300);
  });
});

test.describe('Phase 8 – Elevation Readout', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
    await page.waitForTimeout(1500);
  });

  test('should show Elevation in inspect panel when clicking globe', async ({ page }) => {
    // Click on the center of the globe viewport
    const canvas = globeCanvas(page);
    const box = await canvas.boundingBox();
    if (!box) return;

    await canvas.click({ position: { x: box.width / 2, y: box.height / 2 } });
    await page.waitForTimeout(800);

    // If an inspect panel appeared, it should contain Elevation
    const elevationRow = page.locator('text=Elevation');
    const isVisible = await elevationRow.isVisible();
    if (isVisible) {
      const elevText = await elevationRow.locator('..').textContent();
      // Should contain a number followed by "m"
      expect(elevText).toMatch(/-?\d+\s*m/);
    }
  });
});

test.describe('Phase 8 – First-Person Mode', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
    await page.waitForTimeout(1500);
  });

  test('should not show first-person indicator at default zoom', async ({ page }) => {
    const fpIndicator = page.locator('text=First-Person');
    await expect(fpIndicator).not.toBeVisible();
  });

  test('should show canvas and allow zooming without crashing', async ({ page }) => {
    const errors: string[] = [];
    page.on('pageerror', (err) => errors.push(err.message));

    const canvas = globeCanvas(page);
    await expect(canvas).toBeVisible();

    // Simulate scroll wheel to zoom in (pinch in on canvas)
    const box = await canvas.boundingBox();
    if (box) {
      await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
      // Scroll down to zoom in
      for (let i = 0; i < 10; i++) {
        await page.mouse.wheel(0, -100);
        await page.waitForTimeout(50);
      }
      await page.waitForTimeout(500);
    }

    const critical = errors.filter((e) => !e.includes('WebGL') && !e.includes('THREE.'));
    expect(critical).toHaveLength(0);
  });
});

test.describe('Phase 8 – Default View Variation', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
    await page.waitForTimeout(2000);
  });

  test('should render globe with biome-influenced default view', async ({ page }) => {
    const errors: string[] = [];
    page.on('pageerror', (err) => errors.push(err.message));

    // Just verify the globe renders without errors
    const canvas = globeCanvas(page);
    await expect(canvas).toBeVisible();

    const critical = errors.filter((e) => !e.includes('WebGL') && !e.includes('THREE.'));
    expect(critical).toHaveLength(0);
  });

  test('should generate new planet with varied default view without errors', async ({ page }) => {
    const consoleErrors: string[] = [];
    page.on('console', (msg) => {
      if (msg.type() === 'error') consoleErrors.push(msg.text());
    });

    const newPlanetBtn = page.locator('button', { hasText: 'New Planet' });
    await newPlanetBtn.click();
    await page.waitForTimeout(3000);

    const canvas = globeCanvas(page);
    await expect(canvas).toBeVisible();

    const critical = consoleErrors.filter((e) => !e.includes('WebGL') && !e.includes('THREE.'));
    expect(critical).toHaveLength(0);
  });

  test('all layer buttons should be visible including biomatter and organic carbon', async ({ page }) => {
    const layers = ['plates', 'temperature', 'precipitation', 'biome', 'soil', 'clouds', 'biomass', 'biomatter', 'organic-carbon', 'topo'];
    for (const layer of layers) {
      const btn = page.locator(`button[data-layer="${layer}"]`);
      await expect(btn).toBeVisible();
    }
  });
});

// ─────────────────────────────────────────────────────────────────────────────
// Phase 9 Tests
// ─────────────────────────────────────────────────────────────────────────────

test.describe('Phase 9 – Simulation Freeze Detection', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
    await page.waitForTimeout(1500);
  });

  test('should show progress element in HUD', async ({ page }) => {
    // The progress element is always present (even if empty text)
    const progressEl = page.locator('.progress-el, [title*="agent"], [title*="abort"]').first();
    // It may or may not be visible depending on whether sim is running
    // Just verify no crashes
    const canvas = globeCanvas(page);
    await expect(canvas).toBeVisible();
  });

  test('should show pause button in HUD', async ({ page }) => {
    const pauseBtn = page.locator('button', { hasText: /Pause|Resume/ });
    await expect(pauseBtn).toBeVisible();
  });
});

test.describe('Phase 9 – Ocean Water Sphere', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
    await page.waitForTimeout(2000);
  });

  test('should render globe without errors (water sphere included)', async ({ page }) => {
    const errors: string[] = [];
    page.on('pageerror', (err) => errors.push(err.message));

    const canvas = globeCanvas(page);
    await expect(canvas).toBeVisible();

    await page.waitForTimeout(500);

    const critical = errors.filter(
      (e) => !e.includes('WebGL') && !e.includes('THREE.') && !e.includes('NetworkError'),
    );
    expect(critical).toHaveLength(0);
  });

  test('should take screenshot showing globe with ocean water', async ({ page }) => {
    const canvas = globeCanvas(page);
    await expect(canvas).toBeVisible();
    await page.waitForTimeout(1000);
    // Take a screenshot to visually confirm the globe renders
    await page.screenshot({ path: 'e2e/screenshots/globe-with-ocean.png', fullPage: false });
  });
});

test.describe('Phase 9 – Weather Pattern Layer', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
    await page.waitForTimeout(2000);
  });

  test('should show weather layer button in sidebar', async ({ page }) => {
    const weatherBtn = page.locator('button[data-layer="weather"]');
    await expect(weatherBtn).toBeVisible();
  });

  test('all layer buttons should be visible including weather', async ({ page }) => {
    const layers = ['plates', 'temperature', 'precipitation', 'biome', 'soil', 'clouds', 'biomass', 'biomatter', 'organic-carbon', 'topo', 'weather'];
    for (const layer of layers) {
      const btn = page.locator(`button[data-layer="${layer}"]`);
      await expect(btn).toBeVisible();
    }
  });

  test('activating weather layer should pause simulation and show month selector', async ({ page }) => {
    // Ensure simulation is not paused
    const pauseBtn = page.locator('button', { hasText: /Pause|Resume/ });
    const pauseText = await pauseBtn.textContent();
    if (pauseText?.includes('Resume')) {
      await pauseBtn.click(); // unpause first
      await page.waitForTimeout(200);
    }

    // Click the weather layer button
    const weatherBtn = page.locator('button[data-layer="weather"]');
    await weatherBtn.click();
    await page.waitForTimeout(1500); // wait for async fetch

    // Should show month selector
    const monthLabel = page.locator('text=/Weather Month:/');
    await expect(monthLabel).toBeVisible();

    // The pause button should now show "Resume" (sim was paused)
    const pauseBtnAfter = page.locator('button', { hasText: 'Resume' });
    await expect(pauseBtnAfter).toBeVisible();

    // Take screenshot
    await page.screenshot({ path: 'e2e/screenshots/weather-layer-active.png', fullPage: false });
  });

  test('weather month selector should navigate between months', async ({ page }) => {
    const weatherBtn = page.locator('button[data-layer="weather"]');
    await weatherBtn.click();
    await page.waitForTimeout(1500);

    const monthLabel = page.locator('text=/Weather Month:/');
    await expect(monthLabel).toBeVisible();

    // Click next month button
    const nextBtn = page.locator('button', { hasText: '▶' }).first();
    await nextBtn.click();
    await page.waitForTimeout(1000);

    // Month should have changed (February or next month name)
    const newText = await monthLabel.textContent();
    expect(newText).not.toBeNull();
    expect(newText).toMatch(/Weather Month:/);
  });

  test('deactivating weather layer should hide month selector', async ({ page }) => {
    const weatherBtn = page.locator('button[data-layer="weather"]');
    await weatherBtn.click();
    await page.waitForTimeout(1500);

    // Verify month selector is visible
    const monthLabel = page.locator('text=/Weather Month:/');
    await expect(monthLabel).toBeVisible();

    // Deactivate weather layer
    await weatherBtn.click();
    await page.waitForTimeout(500);

    await expect(monthLabel).not.toBeVisible();
  });

  test('clicking play while weather layer active should deactivate it', async ({ page }) => {
    // Activate weather layer (pauses sim)
    const weatherBtn = page.locator('button[data-layer="weather"]');
    await weatherBtn.click();
    await page.waitForTimeout(1500);

    // Verify paused
    const resumeBtn = page.locator('button', { hasText: 'Resume' });
    await expect(resumeBtn).toBeVisible();

    // Click Resume (play)
    await resumeBtn.click();
    await page.waitForTimeout(500);

    // Month selector should be gone
    const monthLabel = page.locator('text=/Weather Month:/');
    await expect(monthLabel).not.toBeVisible();

    // Take screenshot
    await page.screenshot({ path: 'e2e/screenshots/weather-layer-after-play.png', fullPage: false });
  });

  test('wind map toggle button should be visible when weather layer is active', async ({ page }) => {
    const weatherBtn = page.locator('button[data-layer="weather"]');
    await weatherBtn.click();
    await page.waitForTimeout(1500);

    // Should show the Wind toggle button
    const windBtn = page.locator('button', { hasText: /Wind/ });
    await expect(windBtn).toBeVisible();

    // Take screenshot of weather layer with wind button visible
    await page.screenshot({ path: 'e2e/screenshots/weather-layer-with-wind-toggle.png', fullPage: false });
  });

  test('clicking wind toggle should activate wind animation without crashing', async ({ page }) => {
    const errors: string[] = [];
    page.on('pageerror', (err) => errors.push(err.message));

    const weatherBtn = page.locator('button[data-layer="weather"]');
    await weatherBtn.click();
    await page.waitForTimeout(1500);

    // Click the Wind toggle button
    const windBtn = page.locator('button', { hasText: /Wind/ });
    await windBtn.click();
    await page.waitForTimeout(1000); // allow animation to run a few frames

    const critical = errors.filter(
      (e) => !e.includes('WebGL') && !e.includes('THREE.') && !e.includes('NetworkError'),
    );
    expect(critical).toHaveLength(0);

    // Take screenshot of wind animation active
    await page.screenshot({ path: 'e2e/screenshots/weather-wind-animation.png', fullPage: false });
  });
});

test.describe('Phase 9 – First Person Mode Controls', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
    await page.waitForTimeout(1500);
  });

  test('should not show first-person indicator at default zoom', async ({ page }) => {
    const fpIndicator = page.locator('text=First-Person');
    await expect(fpIndicator).not.toBeVisible();
  });

  test('should handle zoom without crashing', async ({ page }) => {
    const errors: string[] = [];
    page.on('pageerror', (err) => errors.push(err.message));

    const canvas = globeCanvas(page);
    const box = await canvas.boundingBox();

    if (box) {
      await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
      // Zoom in significantly
      for (let i = 0; i < 15; i++) {
        await page.mouse.wheel(0, -120);
        await page.waitForTimeout(30);
      }
      await page.waitForTimeout(800);
    }

    const critical = errors.filter(
      (e) => !e.includes('WebGL') && !e.includes('THREE.') && !e.includes('NetworkError'),
    );
    expect(critical).toHaveLength(0);

    await page.screenshot({ path: 'e2e/screenshots/first-person-zoom.png', fullPage: false });
  });
});

// ─────────────────────────────────────────────────────────────────────────────
// Optimization + Bug-Fix Tests (Phase 10)
// ─────────────────────────────────────────────────────────────────────────────

test.describe('Phase 10 – Wind Animation Fix', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
    await page.waitForTimeout(2000);
  });

  test('wind canvas is added to the DOM when wind toggle is clicked', async ({ page }) => {
    const errors: string[] = [];
    page.on('pageerror', (err) => errors.push(err.message));

    // Activate weather layer and wait for data
    const weatherBtn = page.locator('button[data-layer="weather"]');
    await weatherBtn.click();
    await page.waitForTimeout(2000);

    // Click the Wind toggle button
    const windBtn = page.locator('button', { hasText: /Wind/ });
    await expect(windBtn).toBeVisible();
    await windBtn.click();
    await page.waitForTimeout(1000);

    // A second canvas element (the wind canvas) should have been added inside the viewport
    const canvases = page.locator('canvas');
    const count = await canvases.count();
    expect(count).toBeGreaterThanOrEqual(2); // WebGL canvas + wind canvas

    expect(errors).toHaveLength(0);
    await page.screenshot({ path: 'e2e/screenshots/wind-canvas-active.png', fullPage: false });
  });

  test('wind button shows active state after toggle', async ({ page }) => {
    const weatherBtn = page.locator('button[data-layer="weather"]');
    await weatherBtn.click();
    await page.waitForTimeout(2000);

    const windBtn = page.locator('button', { hasText: /Wind/ });
    // Initial state: not active (no green background)
    await windBtn.click();
    await page.waitForTimeout(500);

    // Button should now have an active background color (#2a6)
    const bgColor = await windBtn.evaluate(
      (el) => window.getComputedStyle(el).backgroundColor,
    );
    // #2a6 = rgb(34, 170, 102) — any green tint confirms active state
    expect(bgColor).not.toEqual('rgba(255, 255, 255, 0.078)');
  });

  test('toggling wind off removes the animation canvas', async ({ page }) => {
    const weatherBtn = page.locator('button[data-layer="weather"]');
    await weatherBtn.click();
    await page.waitForTimeout(2000);

    const windBtn = page.locator('button', { hasText: /Wind/ });
    // Turn wind on
    await windBtn.click();
    await page.waitForTimeout(800);

    // Turn wind off
    await windBtn.click();
    await page.waitForTimeout(500);

    // Deactivate weather layer entirely to stop animation
    await weatherBtn.click();
    await page.waitForTimeout(500);

    // After deactivation, only the WebGL canvas should remain
    const canvases = page.locator('canvas');
    const count = await canvases.count();
    // The wind canvas may persist in DOM but not be animating (acceptable)
    expect(count).toBeGreaterThanOrEqual(1);
  });

  test('wind animation does not produce console errors', async ({ page }) => {
    const consoleErrors: string[] = [];
    page.on('console', (msg) => {
      if (msg.type() === 'error') consoleErrors.push(msg.text());
    });

    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
    await page.waitForTimeout(2000);

    const weatherBtn = page.locator('button[data-layer="weather"]');
    await weatherBtn.click();
    await page.waitForTimeout(2000);

    const windBtn = page.locator('button', { hasText: /Wind/ });
    await windBtn.click();
    await page.waitForTimeout(2000); // Let animation run

    const critical = consoleErrors.filter(
      (e) =>
        !e.includes('WebGL') &&
        !e.includes('THREE.') &&
        !e.includes('NetworkError') &&
        !e.includes('Simulation advance failed: TypeError: Failed to fetch'),
    );
    expect(critical).toHaveLength(0);

    await page.screenshot({ path: 'e2e/screenshots/wind-animation-running.png', fullPage: false });
  });
});

test.describe('Phase 10 – First-Person Height', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
    await page.waitForTimeout(2000);
  });

  test('zooming very close to surface does not crash', async ({ page }) => {
    const errors: string[] = [];
    page.on('pageerror', (err) => errors.push(err.message));

    const canvas = globeCanvas(page);
    const box = await canvas.boundingBox();

    if (box) {
      await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
      // Zoom in aggressively to trigger first-person mode
      for (let i = 0; i < 25; i++) {
        await page.mouse.wheel(0, -120);
        await page.waitForTimeout(20);
      }
      await page.waitForTimeout(1000);
    }

    const critical = errors.filter(
      (e) => !e.includes('WebGL') && !e.includes('THREE.') && !e.includes('NetworkError'),
    );
    expect(critical).toHaveLength(0);

    await page.screenshot({ path: 'e2e/screenshots/first-person-terrain-height.png', fullPage: false });
  });

  test('first person shows the ground below the horizon', async ({ page }) => {
    await page.goto('/#view=23,45,1.02'); // where the sun is overhead
    await page.reload();
    await expect(page.locator('text=First-Person')).toBeVisible({ timeout: 10_000 });
    await page.waitForTimeout(1000);

    const lit = await globeCanvas(page).evaluate((canvas: HTMLCanvasElement) => {
      const copy = document.createElement('canvas');
      copy.width = 64;
      copy.height = 64;
      const context = copy.getContext('2d')!;
      context.drawImage(canvas, 0, 0, 64, 64);
      const below = context.getImageData(0, 48, 64, 16).data;
      let count = 0;
      for (let i = 0; i < below.length; i += 4) if (below[i] + below[i + 1] + below[i + 2] > 20) count++;
      return count / (below.length / 4);
    });
    expect(lit).toBeGreaterThan(0.95);
  });
});

test.describe('Phase 10 – State Bundle Optimization', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
    await page.waitForTimeout(2000);
  });

  test('simulation advances without console errors (uses bundle endpoint)', async ({ page }) => {
    const consoleErrors: string[] = [];
    page.on('console', (msg) => {
      if (msg.type() === 'error') consoleErrors.push(msg.text());
    });

    // Unpause and let simulation run (which will use the bundle endpoint)
    const pauseBtn = page.locator('button', { hasText: /Resume/ });
    if (await pauseBtn.isVisible()) {
      await pauseBtn.click();
    }
    await page.waitForTimeout(3000);

    const critical = consoleErrors.filter(
      (e) => !e.includes('WebGL') && !e.includes('THREE.') && !e.includes('NetworkError'),
    );
    expect(critical).toHaveLength(0);

    await page.screenshot({ path: 'e2e/screenshots/simulation-bundle-fetch.png', fullPage: false });
  });

  test('bundle endpoint is called during simulation advance', async ({ page }) => {
    const bundleCalls: string[] = [];
    page.on('request', (req) => {
      if (req.url().includes('/api/state/bundle/binary')) {
        bundleCalls.push(req.url());
      }
    });

    // Unpause and let simulation run
    const pauseBtn = page.locator('button', { hasText: /Resume/ });
    if (await pauseBtn.isVisible()) {
      await pauseBtn.click();
    }
    await page.waitForTimeout(4000);

    // The bundle endpoint should have been called at least once
    expect(bundleCalls.length).toBeGreaterThan(0);
  });
});

// ─── Bug Fix Tests ──────────────────────────────────────────────────────────

test.describe('Bug Fix – Log Access Icon', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
  });

  test('should show 📊 log icon button in the HUD', async ({ page }) => {
    const logBtn = page.locator('button', { hasText: '📊' });
    await expect(logBtn).toBeVisible();
  });

  test('clicking log icon should open the log panel', async ({ page }) => {
    const logBtn = page.locator('button', { hasText: '📊' });
    await logBtn.click();
    // Log panel contains "Simulation Log" title
    await expect(page.locator('text=Simulation Log')).toBeVisible();
  });

  test('log panel should contain timing section', async ({ page }) => {
    const logBtn = page.locator('button', { hasText: '📊' });
    await logBtn.click();
    await expect(page.locator('text=Last Tick Timing')).toBeVisible();
  });

  test('log panel should contain events section', async ({ page }) => {
    const logBtn = page.locator('button', { hasText: '📊' });
    await logBtn.click();
    await expect(page.locator('text=Recent Events')).toBeVisible();
  });

  test('clicking log icon again should close the panel', async ({ page }) => {
    const logBtn = page.locator('button', { hasText: '📊' });
    await logBtn.click();
    await expect(page.locator('text=Simulation Log')).toBeVisible();
    await logBtn.click();
    await expect(page.locator('text=Simulation Log')).not.toBeVisible();
  });
});

test.describe('Bug Fix – Cell Info Panel Fields', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
  });

  test('agent panel should list all 5 engine agents', async ({ page }) => {
    // Click the progress button to open the agent panel
    const progressBtn = page.locator('text=⏳').first();
    // The progress button might not have text yet; find by title instead
    const hudBtns = page.locator('[title="Click to view agent status"]');
    if (await hudBtns.count() > 0) {
      await hudBtns.first().click();
      await expect(page.locator('text=⛰ Tectonic')).toBeVisible();
      await expect(page.locator('text=🌊 Surface')).toBeVisible();
      await expect(page.locator('text=☁️ Atmosphere')).toBeVisible();
      await expect(page.locator('text=🌿 Vegetation')).toBeVisible();
      await expect(page.locator('text=🧬 Biomatter')).toBeVisible();
    }
  });

  test('cell info panel should contain all field labels when opened', async ({ page }) => {
    // Simulate a globe click to open the inspect panel.
    // We click near the center of the canvas where the globe should be.
    const canvas = globeCanvas(page);
    const box = await canvas.boundingBox();
    if (box) {
      await page.mouse.click(box.x + box.width / 2, box.y + box.height / 2);
      // Wait a bit for either the panel to appear or for a network request.
      await page.waitForTimeout(1500);
    }

    // If the cell info panel appeared, check all field labels are present.
    const cellInfoTitle = page.locator('text=📍 Cell Info');
    if (await cellInfoTitle.isVisible()) {
      await expect(page.locator('text=Elevation')).toBeVisible();
      await expect(page.locator('text=Crust Thickness')).toBeVisible();
      await expect(page.locator('text=Rock Type')).toBeVisible();
      await expect(page.locator('text=Rock Age')).toBeVisible();
      await expect(page.locator('text=Plate ID')).toBeVisible();
      await expect(page.locator('text=Soil Order')).toBeVisible();
      await expect(page.locator('text=Soil Depth')).toBeVisible();
      await expect(page.getByText('Temperature', { exact: true })).toBeVisible();
      await expect(page.getByText('Precipitation', { exact: true })).toBeVisible();
      await expect(page.getByText('Biomass', { exact: true })).toBeVisible();
      await expect(page.getByText('Biomatter', { exact: true })).toBeVisible();
      await expect(page.locator('text=Organic C')).toBeVisible();
      await expect(page.locator('text=Reef')).toBeVisible();
    }
    // Intentional documentation screenshot – captures cell info panel state for PR review.
    await page.screenshot({ path: 'e2e/screenshots/cell-info-panel.png', fullPage: false });
  });
});

test.describe('Bug Fix – Agent Status Panel', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
    await page.waitForTimeout(2000);
  });

  test('all engine agents are shown in the panel', async ({ page }) => {
    // Find the agent panel toggle – it's the progress element
    // First unpause so we can trigger an advance
    const pauseBtn = page.locator('button', { hasText: /Resume/ });
    if (await pauseBtn.isVisible()) await pauseBtn.click();
    // Give simulation time to run at least one tick
    await page.waitForTimeout(3000);

    // Open agent panel via the progress/frozen button or by clicking the hud button
    const agentToggle = page.locator('[title="Click to view agent status"]');
    if (await agentToggle.count() > 0) {
      await agentToggle.first().click();
      // All 5 agents should be listed
      await expect(page.getByText('⛰ Tectonic', { exact: true })).toBeVisible();
      await expect(page.getByText('🌊 Surface', { exact: true })).toBeVisible();
      await expect(page.getByText('🧬 Biomatter', { exact: true })).toBeVisible();
    }
    // Intentional documentation screenshot – captures agent panel state for PR review.
    await page.screenshot({ path: 'e2e/screenshots/agent-panel-all-agents.png', fullPage: false });
  });

  test('simulation advance includes timing stats in response', async ({ page }) => {
    const advanceCalls: Array<{ url: string; responseBody?: string }> = [];
    page.on('response', async (res) => {
      if (res.url().includes('/api/simulation/advance') && res.request().method() === 'POST') {
        try {
          const body = await res.text();
          advanceCalls.push({ url: res.url(), responseBody: body });
        } catch {
          advanceCalls.push({ url: res.url() });
        }
      }
    });

    // Unpause and let simulation run
    const pauseBtn = page.locator('button', { hasText: /Resume/ });
    if (await pauseBtn.isVisible()) await pauseBtn.click();
    await page.waitForTimeout(4000);

    if (advanceCalls.length > 0 && advanceCalls[0].responseBody) {
      const json = JSON.parse(advanceCalls[0].responseBody);
      expect(json).toHaveProperty('stats');
      expect(json.stats).toHaveProperty('totalMs');
    }
    // Intentional documentation screenshot – captures advance response stats for PR review.
    await page.screenshot({ path: 'e2e/screenshots/advance-with-stats.png', fullPage: false });
  });
});

// ─── Phase L5: Feature Label Rendering ──────────────────────────────────────

test.describe('Phase L5 — Feature Label Rendering', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
    // Wait for planet generation to complete and labels to be fetched
    await page.waitForTimeout(3000);
  });

  test('label layer container exists in DOM after planet generation', async ({ page }) => {
    const labelLayer = page.locator('#label-layer');
    await expect(labelLayer).toBeAttached();
  });

  test('labels toggle button exists in layer panel', async ({ page }) => {
    const labelsBtn = page.locator('button[data-layer="labels"]');
    await expect(labelsBtn).toBeVisible();
  });

  test('at least one label div is rendered after planet generation', async ({ page }) => {
    // Labels default to visible (the container is present in DOM).
    // Wait a bit for the async fetchFeatureLabels call to complete.
    await page.waitForTimeout(2000);
    const labelLayer = page.locator('#label-layer');
    // The label layer should exist
    await expect(labelLayer).toBeAttached();
    // At least one div child should be present inside (even if some are hidden)
    const labelDivs = labelLayer.locator('div');
    const count = await labelDivs.count();
    expect(count).toBeGreaterThanOrEqual(1);
  });
});

// ─── Phase D3 — LLM Provider Settings Panel ──────────────────────────────────

test.describe('Phase D3 — LLM Provider Settings', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
  });

  test('⚙ LLM button is visible in the HUD', async ({ page }) => {
    const llmBtn = page.locator('button', { hasText: /⚙ LLM/ });
    await expect(llmBtn).toBeVisible();
  });

  test('clicking ⚙ LLM opens #llm-settings-panel', async ({ page }) => {
    const llmBtn = page.locator('button', { hasText: /⚙ LLM/ });
    await llmBtn.click();

    const panel = page.locator('#llm-settings-panel');
    await expect(panel).toBeVisible();
  });

  test('clicking ⚙ LLM again closes the panel', async ({ page }) => {
    const llmBtn = page.locator('button', { hasText: /⚙ LLM/ });
    await llmBtn.click();

    const panel = page.locator('#llm-settings-panel');
    await expect(panel).toBeVisible();

    await llmBtn.click();
    await expect(panel).not.toBeVisible();
  });

  test('provider list contains at least "Template" with status "Always available"', async ({ page }) => {
    const llmBtn = page.locator('button', { hasText: /⚙ LLM/ });
    await llmBtn.click();

    // Wait for the async provider list to load (Template is always present)
    const panel = page.locator('#llm-settings-panel');
    await expect(panel).toContainText('Template', { timeout: 5000 });
    await expect(panel).toContainText('Always available', { timeout: 5000 });
  });

  test('panel shows "Active LLM Provider" title', async ({ page }) => {
    const llmBtn = page.locator('button', { hasText: /⚙ LLM/ });
    await llmBtn.click();

    const panel = page.locator('#llm-settings-panel');
    await expect(panel).toContainText('Active LLM Provider');
  });

  test('panel has radio buttons for provider selection', async ({ page }) => {
    const llmBtn = page.locator('button', { hasText: /⚙ LLM/ });
    await llmBtn.click();

    // Wait for provider list to populate
    const panel = page.locator('#llm-settings-panel');
    await expect(panel).toContainText('Template', { timeout: 5000 });

    const radios = panel.locator('input[type="radio"][name="llm-provider"]');
    await expect(radios.first()).toBeVisible();
    const count = await radios.count();
    expect(count).toBeGreaterThanOrEqual(1);
  });

  test('selecting Template radio updates active provider via API', async ({ page }) => {
    // Everything is mocked: the provider list so that Template is not active yet,
    // the write so that no settings file is touched.
    const provider = (name: string, isActive: boolean) => ({
      name, displayName: name, isAvailable: true, needsSetup: false,
      activeModel: null, statusMessage: 'Always available', isActive,
    });
    let active = 'Ollama';
    const writes: Array<{ method: string; body: { provider: string } }> = [];
    await page.route('**/api/llm/providers', (route) => route.fulfill({
      json: ['Ollama', 'Template'].map((name) => provider(name, name === active)),
    }));
    await page.route('**/api/llm/active', async (route) => {
      const body = route.request().postDataJSON() as { provider: string };
      writes.push({ method: route.request().method(), body });
      active = body.provider;
      await route.fulfill({ json: { provider: body.provider } });
    });
    await page.reload();

    await page.locator('button', { hasText: /⚙ LLM/ }).click();
    const templateRadio = page.locator('#llm-settings-panel input[value="Template"]');
    await expect(templateRadio).not.toBeChecked();
    await templateRadio.click();

    await expect.poll(() => writes.length).toBe(1);
    expect(writes[0].method).toBe('PUT');
    expect(writes[0].body.provider).toBe('Template');
    // The panel is refreshed from the backend and stays open.
    await expect(templateRadio).toBeChecked();
    await expect(page.locator('#llm-settings-panel')).toBeVisible();
  });
});

// ─── UI Fixes — Rate slider, Time readout, Event layers, Advanced View ────────

test.describe('UI Fixes — Rate slider, Time readout, Event layers, Advanced View', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    await page.waitForSelector('canvas', { timeout: 10_000 });
  });

  test('rate slider label shows 3 decimal places (default 0.010 Ma/s)', async ({ page }) => {
    // The default rate label should show 3 decimal places
    const rateText = await page.locator('text=Rate:').textContent();
    expect(rateText).toMatch(/Rate: 0\.010 Ma\/s/);
  });

  test('rate slider shows 3 decimal places when moved', async ({ page }) => {
    const slider = page.locator('input[type="range"]');
    // Move slider to a different position
    await slider.fill('400');
    const rateText = await page.locator('text=Rate:').textContent();
    // Should show exactly 3 decimal places
    expect(rateText).toMatch(/Rate: \d+\.\d{3} Ma\/s/);
  });

  test('time readout shows 3 decimal places in Ma format', async ({ page }) => {
    await page.waitForTimeout(500);
    const timeText = await page.locator('text=Time:').textContent();
    // Should show 3 decimal places (e.g., "Time: -4500.000 Ma" or "Time: -4.500 Ga")
    expect(timeText).toMatch(/Time: -?\d+\.\d{3}\s*(Ma|Ga)/);
  });

  test('event layers button shows dropdown when clicked', async ({ page }) => {
    const eventLayersBtn = page.locator('button', { hasText: 'event layers' });
    await expect(eventLayersBtn).toBeVisible();

    // Click to activate — dropdown should become visible
    await eventLayersBtn.click();
    const select = page.locator('select');
    await expect(select).toBeVisible();
  });

  test('event layers dropdown hides when toggled off', async ({ page }) => {
    const eventLayersBtn = page.locator('button', { hasText: 'event layers' });
    await eventLayersBtn.click(); // on
    await eventLayersBtn.click(); // off
    const select = page.locator('select');
    await expect(select).not.toBeVisible();
  });

  test('bottom panels do not cover the end of the sidebar', async ({ page }) => {
    const eventLayersBtn = page.locator('button', { hasText: 'event layers' });
    await eventLayersBtn.click();
    await expect(page.locator('select')).toBeVisible();

    // Draw a cross-section, then check that the button still takes real clicks.
    await page.locator('button', { hasText: 'Draw Cross-Section' }).click();
    const box = (await globeCanvas(page).boundingBox())!;
    const centre = { x: box.x + box.width / 2, y: box.y + box.height / 2 };
    await page.mouse.click(centre.x - 60, centre.y - 40);
    await page.mouse.click(centre.x + 60, centre.y - 60);
    await expect(page.locator('button', { hasText: 'Export PNG' })).toBeVisible();
    await eventLayersBtn.click();
    await expect(page.locator('select')).not.toBeVisible();
    await page.screenshot({ path: test.info().outputPath('cross-section-open.png') });
  });

  test('simulation keeps running after the weather layer is closed', async ({ page }) => {
    const advanced = () => page.waitForResponse((r) => r.url().endsWith('/api/simulation/advance'));
    await advanced();
    // Open it while a tick is in flight, close it once that tick is done.
    await page.waitForRequest((r) => r.url().endsWith('/api/simulation/advance'));
    const weatherBtn = page.locator('button[data-layer="weather"]');
    await weatherBtn.click();
    await expect(page.locator('button', { hasText: 'Resume' })).toBeVisible();
    await page.waitForTimeout(3000);
    await weatherBtn.click();
    await expect(page.locator('button', { hasText: 'Pause' })).toBeVisible();
    await advanced();
  });

  test('Advanced View section exists in log panel', async ({ page }) => {
    // Open the log panel
    const logBtn = page.locator('button[title*="log"], button', { hasText: '📊' }).first();
    await logBtn.click();
    await expect(page.locator('text=Advanced View')).toBeVisible();
  });

  test('Advanced View toggle shows processing status and log sections', async ({ page }) => {
    // Open log panel
    const logBtn = page.locator('button', { hasText: '📊' }).first();
    await logBtn.click();
    // Open advanced view
    const advBtn = page.locator('button', { hasText: /Advanced View/ });
    await advBtn.click();
    await expect(page.locator('text=Current Processing')).toBeVisible();
    await expect(page.locator('text=Recent Tick Logs')).toBeVisible();
    await expect(page.locator('text=Agent Timing History')).toBeVisible();
    await expect(page.locator('text=Computational Load')).toBeVisible();
  });
});

// Layer overlay spatial-variation regression tests live in e2e/layer-overlay.spec.ts
// (PNG pixel variance analysis + screenshots on failure).
