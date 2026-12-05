import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';

async function open(page: Page, name: RegExp, heading: string) {
  await page.goto('/');
  await page.getByRole('navigation', { name: 'MOBAflow pages' }).getByRole('button', { name }).click();
  const main = page.getByRole('main');
  await expect(main.getByRole('heading', { level: 1, name: heading })).toBeAttached();
  return main;
}

test.describe('MOBAdemo Timetable and Journey Map (FR-080 to FR-082)', () => {
  test('Timetable: select a service, hold it, record a stop', async ({ browser }) => {
    const context = await browser.newContext({ viewport: { width: 1280, height: 720 }, extraHTTPHeaders: { 'X-Forwarded-For': '198.51.100.231' } });
    try {
      const page = await context.newPage();
      const errors: string[] = [];
      page.on('console', (msg) => { if (msg.type() === 'error') errors.push(msg.text()); });
      page.on('pageerror', (err) => errors.push(err.message));
      const main = await open(page, /^Timetable/, 'Timetable');
      await expect(main.getByText(/Browser-only demo/)).toBeVisible();
      await main.getByRole('button', { name: /RB 21/ }).click();
      await main.getByRole('button', { name: 'Hold 5 min' }).click();
      await expect(main.getByText('Status: Held')).toBeVisible();
      await main.getByRole('button', { name: 'Riverside' }).click();
      await main.getByRole('button', { name: 'Record departure' }).click();
      await expect(main.getByRole('row', { name: /Riverside/ }).getByRole('cell').nth(4)).toHaveText('10:15');
      await main.getByLabel('Upcoming hours').selectOption('11');
      await expect(main.getByRole('list', { name: 'Timetable services' }).getByRole('listitem')).toHaveCount(2);
      expect(errors).toEqual([]);
    } finally {
      await context.close();
    }
  });

  test('Journey Map: next stop moves progress', async ({ browser }) => {
    const context = await browser.newContext({ viewport: { width: 1280, height: 720 }, extraHTTPHeaders: { 'X-Forwarded-For': '198.51.100.232' } });
    try {
      const page = await context.newPage();
      const main = await open(page, /^Journey Map/, 'Journey Map');
      await expect(main.getByText('Status: En route')).toBeVisible();
      await main.getByRole('button', { name: 'Next stop' }).click();
      await main.getByRole('button', { name: 'Next stop' }).click();
      await expect(main.getByText('Status: Arrived')).toBeVisible();
    } finally {
      await context.close();
    }
  });

  for (const [index, [name, heading]] of ([[/^Timetable/, 'Timetable'], [/^Journey Map/, 'Journey Map']] as const).entries()) {
    test(`${heading}: passes axe in dark and light`, async ({ browser }) => {
      const context = await browser.newContext({ extraHTTPHeaders: { 'X-Forwarded-For': `198.51.100.${233 + index}` } });
      try {
        const page = await context.newPage();
        await open(page, name, heading);
        if (heading === 'Timetable') await page.getByRole('button', { name: /RB 21/ }).click();
        const dark = await new AxeBuilder({ page }).analyze();
        await page.getByRole('button', { name: 'Light theme' }).click();
        const light = await new AxeBuilder({ page }).analyze();
        expect({ dark: dark.violations, light: light.violations }, JSON.stringify({ dark: dark.violations, light: light.violations }, null, 2)).toEqual({ dark: [], light: [] });
      } finally {
        await context.close();
      }
    });
  }

  test('Timetable controls use the Workflows control background in the dark theme', async ({ browser }) => {
    const context = await browser.newContext({ viewport: { width: 1280, height: 720 }, extraHTTPHeaders: { 'X-Forwarded-For': '198.51.100.236' } });
    try {
      const page = await context.newPage();
      const background = (selector: string) => page.locator(selector).first().evaluate((el) => getComputedStyle(el).backgroundColor);
      await open(page, /^Workflows/, 'Workflows');
      const reference = await background('.workflows-field');
      await page.getByRole('navigation', { name: 'MOBAflow pages' }).getByRole('button', { name: /^Timetable/ }).click();
      await expect(page.getByRole('main').getByRole('heading', { level: 1, name: 'Timetable' })).toBeAttached();
      expect(await background('select.timetable-input')).toBe(reference);
      expect(await background('input.timetable-input')).toBe(reference);
      expect(await page.locator('select.timetable-input').evaluate((el) => getComputedStyle(el).colorScheme)).toBe('dark');
    } finally {
      await context.close();
    }
  });
});
