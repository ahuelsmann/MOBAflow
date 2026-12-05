import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';

const pages = ['Settings', 'Help', 'Info'] as const;

async function open(page: Page, name: string) {
  await page.goto('/');
  await page.getByRole('navigation', { name: 'MOBAflow pages' }).getByRole('button', { name, exact: true }).click();
  const main = page.getByRole('main');
  await expect(main.getByRole('heading', { level: 1, name, exact: true })).toBeVisible();
  return main;
}

test.describe('MOBAdemo Settings, Help and Info (FR-080 to FR-082)', () => {
  test('Settings expands sections, edits in memory and shows the browser-only hint', async ({ browser }) => {
    const context = await browser.newContext({ extraHTTPHeaders: { 'X-Forwarded-For': '198.51.100.160' } });
    try {
      const page = await context.newPage();
      const main = await open(page, 'Settings');
      await expect(main.getByText('Browser-only demo', { exact: false }).first()).toBeVisible();
      await main.getByRole('button', { name: 'REST API' }).focus();
      await page.keyboard.press('Enter');
      const port = main.getByLabel('Port', { exact: true });
      await port.fill('5002');
      await expect(port).toHaveValue('5002');
      await main.getByRole('button', { name: 'Feature Toggles' }).click();
      await main.getByRole('checkbox', { name: 'Monitor' }).uncheck();
      await main.getByRole('button', { name: 'Reset to Defaults' }).click();
      await expect(main.getByRole('checkbox', { name: 'Monitor' })).toBeChecked();
      await main.getByRole('button', { name: 'Speech Synthesis' }).click();
      await expect(main.getByLabel('API Key')).toHaveCount(0);
    } finally {
      await context.close();
    }
  });

  test('Help switches topics and Info shows the safety scope without links', async ({ browser }) => {
    const context = await browser.newContext({ extraHTTPHeaders: { 'X-Forwarded-For': '198.51.100.161' } });
    try {
      const page = await context.newPage();
      let main = await open(page, 'Help');
      await main.getByRole('button', { name: 'Safety' }).click();
      await expect(main.getByRole('article', { name: 'Safety' })).toContainText('does not prevent collisions');
      main = await open(page, 'Info');
      await expect(main.getByRole('region', { name: 'Safety and network scope' })).toBeVisible();
      await expect(main.getByRole('link')).toHaveCount(0);
    } finally {
      await context.close();
    }
  });

  for (const [index, name] of pages.entries()) {
    test(`${name}: passes axe in dark and light`, async ({ browser }) => {
      const context = await browser.newContext({ extraHTTPHeaders: { 'X-Forwarded-For': `198.51.100.${170 + index}` } });
      try {
        const page = await context.newPage();
        await open(page, name);
        const dark = await new AxeBuilder({ page }).analyze();
        await page.getByRole('button', { name: 'Light theme' }).click();
        const light = await new AxeBuilder({ page }).analyze();
        expect({ dark: dark.violations, light: light.violations }, JSON.stringify({ dark: dark.violations, light: light.violations }, null, 2)).toEqual({ dark: [], light: [] });
      } finally {
        await context.close();
      }
    });
  }
});
