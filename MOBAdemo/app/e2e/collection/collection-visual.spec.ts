import { expect, test, type Page } from '@playwright/test';

type Rgb = [number, number, number];

function parse(color: string): Rgb {
  const match = /rgba?\(([\d.]+)[ ,]+([\d.]+)[ ,]+([\d.]+)/.exec(color);
  if (!match) throw new Error(`Unsupported color ${color}`);
  return [Number(match[1]), Number(match[2]), Number(match[3])];
}

function luminance([r, g, b]: Rgb): number {
  const [lr, lg, lb] = [r, g, b].map((value) => {
    const channel = value / 255;
    return channel <= 0.04045 ? channel / 12.92 : ((channel + 0.055) / 1.055) ** 2.4;
  }) as Rgb;
  return 0.2126 * lr + 0.7152 * lg + 0.0722 * lb;
}

function contrast(a: Rgb, b: Rgb): number {
  const [light, dark] = [luminance(a), luminance(b)].sort((x, y) => y - x) as [number, number];
  return (light + 0.05) / (dark + 0.05);
}

async function colors(page: Page, selector: string) {
  return page.locator(selector).first().evaluate((element) => {
    const style = getComputedStyle(element);
    return { color: style.color, background: style.backgroundColor, scheme: style.colorScheme };
  });
}

async function navigate(page: Page, name: string) {
  await page.getByRole('navigation', { name: 'MOBAflow pages' }).getByRole('button', { name: new RegExp(`^${name}`) }).click();
  await expect(page.getByRole('main').getByRole('heading', { level: 1, name })).toBeAttached();
}

test.describe('Collection pages visual parity (H1, H2)', () => {
  for (const theme of ['dark', 'light'] as const) {
    test(`${theme}: selected item and inputs have at least 4.5:1 and match the Workflows control background`, async ({ browser }) => {
      const context = await browser.newContext({ viewport: { width: 1280, height: 720 }, extraHTTPHeaders: { 'X-Forwarded-For': `198.51.100.${theme === 'dark' ? 241 : 242}` } });
      try {
        const page = await context.newPage();
        await page.goto('/');
        if (theme === 'light') await page.getByRole('button', { name: 'Light theme' }).click();
        await expect(page.locator('html')).toHaveAttribute('data-theme', theme);

        await navigate(page, 'Workflows');
        const workflowsField = await colors(page, '.workflows-field');

        await navigate(page, 'Locomotives');
        const selected = await colors(page, '.collection-list-item[aria-pressed="true"]');
        const unselected = await colors(page, '.collection-list-item[aria-pressed="false"]');
        const input = await colors(page, 'input.collection-input[type="search"]');
        const select = await colors(page, 'select.collection-input');
        const addButton = await colors(page, '.collection-icon-button');
        const command = await colors(page, '.collection-commands button');

        expect(contrast(parse(selected.color), parse(selected.background))).toBeGreaterThanOrEqual(4.5);
        expect(contrast(parse(input.color), parse(input.background))).toBeGreaterThanOrEqual(4.5);
        expect(contrast(parse(select.color), parse(select.background))).toBeGreaterThanOrEqual(4.5);
        expect(contrast(parse(addButton.color), parse(addButton.background))).toBeGreaterThanOrEqual(4.5);
        expect(contrast(parse(command.color), parse(command.background))).toBeGreaterThanOrEqual(4.5);
        expect(selected.background).not.toBe(unselected.background);
        expect(input.background).toBe(workflowsField.background);
        expect(select.background).toBe(workflowsField.background);
        expect(input.scheme).toBe(theme);
      } finally {
        await context.close();
      }
    });
  }
});
