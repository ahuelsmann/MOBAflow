import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';

const pages = [
  ['Monitor', 'Monitor'],
  ['Recorder', 'Recorder'],
  ['ESP32 Display', 'ESP32 Display'],
  ['Matrix Images', 'Matrix Images'],
] as const;

async function open(page: Page, name: string, heading: string) {
  await page.goto('/');
  await page.getByRole('navigation', { name: 'MOBAflow pages' }).getByRole('button', { name }).click();
  const main = page.getByRole('main');
  await expect(main.getByRole('heading', { level: 1, name: heading })).toBeAttached();
  return main;
}

test.describe('MOBAdemo Monitor, Recorder, ESP32 Display and Matrix Images (FR-080 to FR-082)', () => {
  test('Monitor clears traffic and Recorder runs a session', async ({ browser }) => {
    const context = await browser.newContext({ viewport: { width: 1280, height: 720 }, extraHTTPHeaders: { 'X-Forwarded-For': '198.51.100.251' } });
    try {
      const page = await context.newPage();
      const errors: string[] = [];
      page.on('console', (msg) => { if (msg.type() === 'error') errors.push(msg.text()); });
      page.on('pageerror', (err) => errors.push(err.message));
      let main = await open(page, 'Monitor', 'Monitor');
      await expect(main.getByText(/Browser-only demo/)).toBeVisible();
      await main.getByRole('button', { name: 'Clear traffic' }).click();
      await expect(main.getByText('No traffic captured.')).toBeVisible();
      main = await open(page, 'Recorder', 'Recorder');
      await main.getByRole('button', { name: 'Start', exact: true }).click();
      await expect(main.getByText('State: Recording')).toBeVisible();
      await main.getByRole('button', { name: 'Add marker' }).click();
      await expect(main.getByRole('list', { name: 'Recording timeline' }).getByRole('listitem')).toHaveCount(5);
      expect(errors).toEqual([]);
    } finally {
      await context.close();
    }
  });

  test('ESP32 Display negotiates an example and Matrix Images paints with mouse and keyboard', async ({ browser }) => {
    const context = await browser.newContext({ viewport: { width: 1280, height: 720 }, extraHTTPHeaders: { 'X-Forwarded-For': '198.51.100.252' } });
    try {
      const page = await context.newPage();
      let main = await open(page, 'ESP32 Display', 'ESP32 Display');
      await main.getByRole('button', { name: 'Connect and negotiate' }).click();
      await expect(main.getByText('Connection: Negotiated (example)')).toBeVisible();
      main = await open(page, 'Matrix Images', 'Matrix Images');
      await main.getByRole('button', { name: 'Green' }).click();
      await main.getByRole('button', { name: 'Pixel 1,1, off' }).click();
      await expect(main.getByRole('button', { name: 'Pixel 1,1, Green' })).toBeVisible();
      await main.getByRole('button', { name: 'Pixel 1,1, Green' }).click({ button: 'right' });
      await expect(main.getByRole('button', { name: 'Pixel 1,1, off' })).toBeVisible();
      await main.getByRole('button', { name: 'Pixel 1,2, off' }).focus();
      await page.keyboard.press('Enter');
      await expect(main.getByRole('button', { name: 'Pixel 1,2, Green' })).toBeVisible();
    } finally {
      await context.close();
    }
  });

  for (const [index, [name, heading]] of pages.entries()) {
    test(`${heading}: passes axe in dark and light`, async ({ browser }) => {
      const context = await browser.newContext({ extraHTTPHeaders: { 'X-Forwarded-For': `198.51.100.${253 + index > 254 ? 100 + index : 253 + index}` } });
      try {
        const page = await context.newPage();
        await open(page, name, heading);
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
