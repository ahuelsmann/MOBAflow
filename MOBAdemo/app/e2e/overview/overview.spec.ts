import AxeBuilder from '@axe-core/playwright';
import { expect, test } from '@playwright/test';

test.describe('MOBAdemo Overview page (FR-080 to FR-082)', () => {
  test('shows the cards and lets counters respond in the browser only', async ({ browser }) => {
    const context = await browser.newContext({
      viewport: { width: 1280, height: 720 },
      extraHTTPHeaders: { 'X-Forwarded-For': '198.51.100.221' },
    });
    try {
      const page = await context.newPage();
      const errors: string[] = [];
      page.on('console', (msg) => { if (msg.type() === 'error') errors.push(msg.text()); });
      page.on('pageerror', (err) => errors.push(err.message));
      await page.goto('/');
      await page.getByRole('navigation', { name: 'MOBAflow pages' }).getByRole('button', { name: 'Overview', exact: true }).click();
      const main = page.getByRole('main');
      await expect(main.getByRole('heading', { level: 1, name: 'Overview' })).toBeAttached();
      await expect(main.getByText(/Browser-only demo/)).toBeVisible();
      for (const name of ['REST API and Clients', 'Z21 System State', 'Counter Settings', 'Track Statistics']) {
        await expect(main.getByRole('region', { name })).toBeVisible();
      }

      const row = main.getByRole('row', { name: /InPort 3/ });
      await row.getByLabel('New counter value for InPort 3').fill('5');
      await row.getByRole('button', { name: 'Set InPort 3', exact: true }).click();
      await expect(row.getByText('5 / 10')).toBeVisible();
      await main.getByRole('button', { name: 'Reset all counters' }).click();
      await expect(row.getByText('0 / 10')).toBeVisible();

      const filter = main.getByRole('switch', { name: 'Use timer filter' });
      await filter.focus();
      await page.keyboard.press('Space');
      await expect(main.getByLabel('Timer interval (seconds)')).toBeDisabled();
      expect(errors).toEqual([]);
    } finally {
      await context.close();
    }
  });

  test('passes axe in dark and light', async ({ browser }) => {
    const context = await browser.newContext({ extraHTTPHeaders: { 'X-Forwarded-For': '198.51.100.222' } });
    try {
      const page = await context.newPage();
      await page.goto('/');
      await page.getByRole('navigation', { name: 'MOBAflow pages' }).getByRole('button', { name: 'Overview', exact: true }).click();
      await expect(page.getByRole('main').getByRole('heading', { level: 1, name: 'Overview' })).toBeAttached();
      const dark = await new AxeBuilder({ page }).analyze();
      await page.getByRole('button', { name: 'Light theme' }).click();
      const light = await new AxeBuilder({ page }).analyze();
      expect({ dark: dark.violations, light: light.violations }, JSON.stringify({ dark: dark.violations, light: light.violations }, null, 2)).toEqual({ dark: [], light: [] });
    } finally {
      await context.close();
    }
  });
});
