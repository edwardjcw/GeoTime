import { test as base, expect } from '@playwright/test';

/**
 * Playwright's `test`, except that writes to /api/llm never reach the backend:
 * they would change the developer's LLM settings or install software. A test
 * that needs such a call mocks it with its own page.route(), which takes
 * precedence over this one.
 */
export const test = base.extend({
  page: async ({ page }, use) => {
    await page.route('**/api/llm/**', async (route) => {
      if (route.request().method() === 'GET') await route.fallback();
      else await route.abort('blockedbyclient');
    });
    await use(page);
  },
});

export { expect };
