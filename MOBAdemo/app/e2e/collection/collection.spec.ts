import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';

async function openPage(page: Page, title: string) {
  await page.goto('/');
  await page.getByRole('navigation', { name: 'MOBAflow pages' }).getByRole('button', { name: new RegExp(`^${title}( Preview)?$`) }).click();
  const main = page.getByRole('main');
  await expect(main.getByRole('heading', { level: 1, name: title })).toBeAttached();
  return main;
}

test.describe('MOBAdemo collection pages (FR-080 to FR-083)', () => {
  for (const [index, [title, first, second]] of ([
    ['Journeys', 'ICE 1 Nord-Süd', 'Regional Ring'],
    ['Locomotives', 'BR 211', 'BR 103'],
    ['Solution', 'MOBAflow demo layout', 'Shunting yard'],
    ['Stations', 'Main Station', 'Village Halt'],
    ['Passenger Wagons', 'Intercity 1st class', 'Intercity 2nd class'],
    ['Goods Wagons', 'Box car', 'Tank wagon'],
    ['Trains', 'Intercity Example', 'Freight Example'],
    ['Event Manager', 'Arrival announcement', 'Departure announcement'],
  ] as const).entries()) {
    test(`${title}: clickable preview with hint, selection, search, add and delete`, async ({ browser }) => {
      const context = await browser.newContext({
        viewport: { width: 1280, height: 720 },
        extraHTTPHeaders: { 'X-Forwarded-For': `198.51.100.${200 + index * 2 + 1}` },
      });
      try {
        const page = await context.newPage();
        const errors: string[] = [];
        page.on('console', (msg) => { if (msg.type() === 'error') errors.push(msg.text()); });
        page.on('pageerror', (err) => errors.push(err.message));
        const main = await openPage(page, title);

        await expect(main.getByText(/Browser-only demo/)).toBeVisible();
        const list = main.getByRole('list', { name: { Journeys: 'Journeys library', Locomotives: 'Locomotives library', Solution: 'Projects library', Stations: 'Stations library', 'Passenger Wagons': 'Passenger Wagons library', 'Goods Wagons': 'Goods Wagons library', Trains: 'Trains library', 'Event Manager': 'Journey events library' }[title] });
        await expect(list.getByRole('button', { name: first })).toHaveAttribute('aria-pressed', 'true');
        await list.getByRole('button', { name: second }).click();
        await expect(list.getByRole('button', { name: second })).toHaveAttribute('aria-pressed', 'true');

        await main.getByRole('searchbox').fill(first);
        await expect(list.getByRole('button')).toHaveCount(1);
        await main.getByRole('searchbox').fill('');

        const noun = { Journeys: 'journey', Locomotives: 'locomotive', Solution: 'project', Stations: 'station', 'Passenger Wagons': 'passenger wagon', 'Goods Wagons': 'goods wagon', Trains: 'train', 'Event Manager': 'event' }[title];
        await main.getByRole('button', { name: `Add ${noun}` }).click();
        await expect(list.getByRole('button', { name: `New ${noun} 1` })).toHaveAttribute('aria-pressed', 'true');
        await main.getByRole('button', { name: `Delete ${noun}` }).click();
        await expect(list.getByRole('button', { name: `New ${noun} 1` })).toHaveCount(0);

        await list.getByRole('button', { name: first }).focus();
        await page.keyboard.press('Tab');
        await expect(list.getByRole('button', { name: second })).toBeFocused();
        await page.keyboard.press('Enter');
        await expect(list.getByRole('button', { name: second })).toHaveAttribute('aria-pressed', 'true');

        expect(errors).toEqual([]);
      } finally {
        await context.close();
      }
    });

    test(`${title}: passes axe in dark and light`, async ({ browser }) => {
      const context = await browser.newContext({
        extraHTTPHeaders: { 'X-Forwarded-For': `198.51.100.${200 + index * 2 + 2}` },
      });
      try {
        const page = await context.newPage();
        await openPage(page, title);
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
