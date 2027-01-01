// New Planet and Load State swap the whole backend state while the sim loop runs.

import type { Page } from '@playwright/test';
import { test, expect } from './helpers/fixtures';

const button = (page: Page, text: string) => page.locator('button', { hasText: text });
const isAdvance = (r: { url(): string }) => r.url().endsWith('/api/simulation/advance');

test.beforeEach(async ({ page }) => {
  await page.goto('/');
  const seed = page.locator('text=Seed:').locator('..').locator('span').nth(1);
  await expect(seed).not.toHaveText('--', { timeout: 30_000 });
});

test('New Planet waits for the tick in flight and logs no errors', async ({ page }) => {
  test.setTimeout(150_000); // generating a planet on a busy CPU can take most of a minute
  const errors: string[] = [];
  page.on('console', (msg) => { if (msg.type() === 'error') errors.push(msg.text()); });

  // Hold the tick's response back so that the click is certain to land during it.
  const order: string[] = [];
  let release!: () => void;
  const held = new Promise<void>((resolve) => { release = resolve; });
  await page.route('**/api/simulation/advance', async (route) => {
    const response = await route.fetch();
    await held;
    order.push('advance done');
    await route.fulfill({ response });
  });
  page.on('request', (r) => {
    if (r.url().endsWith('/api/planet/generate')) order.push('generate');
  });

  await page.waitForRequest(isAdvance);
  await button(page, 'New Planet').click();
  await page.waitForTimeout(500);
  expect(order).toEqual([]);

  release();
  await page.waitForResponse((r) => r.url().endsWith('/api/planet/generate'), { timeout: 100_000 });
  expect(order.slice(0, 2)).toEqual(['advance done', 'generate']);

  await page.waitForResponse(isAdvance); // the loop carries on with the new planet
  expect(errors.filter((e) => !e.includes('WebGL') && !e.includes('THREE.'))).toEqual([]);
});

test('Load State refreshes plates, the active overlay and the inspector', async ({ page }) => {
  await page.locator('button[data-layer="biomass"]').click();
  const canvas = (await page.getByTestId('globe-canvas').boundingBox())!;
  await page.mouse.click(canvas.x + canvas.width / 2, canvas.y + canvas.height / 2);
  await expect(page.locator('text=📍 Cell Info')).toBeVisible();
  await button(page, 'Save State').click();
  await page.waitForResponse(isAdvance);
  await button(page, 'Pause').click();

  const time = page.locator('text=Time:');
  const requested = new Set<string>();
  let restored = false;
  page.on('response', (r) => {
    const path = new URL(r.url()).pathname;
    if (path === '/api/snapshots/restore') restored = true;
    else if (restored) requested.add(path.replace(/\/inspect\/\d+$/, '/inspect'));
  });
  await button(page, 'Load State').click();
  for (const path of [
    '/api/state/bundle/binary',
    '/api/state/platemap/binary',
    '/api/state/suturemap',
    '/api/state/biomassmap/binary',
    '/api/state/inspect',
    '/api/state/features/labels',
  ]) {
    await expect.poll(() => requested.has(path), { message: path }).toBe(true);
  }

  // Paused, so nothing may move the restored time.
  const restoredTime = await time.textContent();
  await page.waitForTimeout(1500);
  expect(await time.textContent()).toBe(restoredTime);
  expect(requested.has('/api/simulation/advance')).toBe(false);
});
