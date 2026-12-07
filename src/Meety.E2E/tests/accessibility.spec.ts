import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';
import { enterMeeting, joinFromLink, newVisitor, setName, startMeeting } from './helpers';

/** WCAG 2.2 A and AA rules; any violation fails the test with a readable list. */
async function expectAccessible(page: Page, screen: string) {
  const results = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa']).analyze();
  const problems = results.violations.map(
    (violation) => `${screen}: [${violation.impact}] ${violation.id}: ${violation.help} (${violation.nodes.map((node) => node.target.join(' ')).join(', ')})`,
  );
  expect(problems, problems.join('\n')).toEqual([]);
}

// Both themes: the brand colors differ between light and dark, and contrast is checked in each.
for (const [viewport, colorScheme] of [
  { name: 'desktop', width: 1280, height: 800 },
  { name: 'phone', width: 390, height: 844 },
].flatMap((size) => (['light', 'dark'] as const).map((scheme) => [size, scheme] as const))) {
  test(`S31: every screen passes the WCAG 2.2 AA checks (${viewport.name}, ${colorScheme})`, async ({ browser }) => {
    const alice = await newVisitor(browser);
    const bob = await newVisitor(browser);
    for (const visitor of [alice, bob]) {
      await visitor.page.setViewportSize(viewport);
      await visitor.page.emulateMedia({ colorScheme });
    }
    const page = alice.page;

    await page.goto('/');
    await expect(page.getByLabel('Your name')).toBeVisible();
    await expectAccessible(page, 'home, first visit');

    const url = await startMeeting(page, 'Alice');
    await expectAccessible(page, 'pre-join');

    await enterMeeting(page);
    await joinFromLink(bob.page, url, 'Bob');
    await enterMeeting(bob.page);
    await bob.page.getByRole('button', { name: 'Camera: off' }).click();
    await expect(page.getByLabel('Video of Bob', { exact: true })).toBeVisible();
    await expectAccessible(page, 'meeting grid');

    await page.getByRole('button', { name: 'Focus Bob' }).click();
    await expectAccessible(page, 'focus view');

    await page.getByRole('button', { name: 'Full view' }).click();
    await expectAccessible(page, 'full view');
    await page.keyboard.press('Escape');
    await page.keyboard.press('Escape');

    // Floating view: the floating window and the meeting page behind it.
    const opened = page.context().waitForEvent('page');
    await page.getByRole('button', { name: 'Floating view' }).click();
    const floating = await opened;
    await floating.emulateMedia({ colorScheme });
    await expect(floating.getByLabel('Video of Bob', { exact: true })).toBeVisible();
    await expectAccessible(floating, 'floating view');
    await expectAccessible(page, 'meeting page while floating');
    await floating.close();
    await expect(page.getByRole('list', { name: 'Participants' })).toBeVisible();

    await page.goto('/privacy');
    await expectAccessible(page, 'privacy');
    await page.goto('/feedback');
    await expectAccessible(page, 'feedback');
    await page.goto('/conference/AAAAAAAAAAAAAAAAAAAAAA');
    await expect(page.getByRole('heading', { name: 'This meeting is not available' })).toBeVisible();
    await expectAccessible(page, 'meeting not available');
    await page.goto('/');
    await expect(page.getByRole('button', { name: 'Start a meeting' })).toBeVisible();
    await expectAccessible(page, 'home, returning visitor');

    await alice.context.close();
    await bob.context.close();
  });
}

test('S31: the whole flow works with the keyboard only', async ({ browser }) => {
  const { context, page } = await newVisitor(browser);
  const tabTo = async (name: string | RegExp, role: 'button' | 'textbox' | 'link' = 'button') => {
    const target = page.getByRole(role, { name });
    for (let i = 0; i < 25; i++) {
      if (await target.evaluate((element) => element === document.activeElement).catch(() => false)) return;
      await page.keyboard.press('Tab');
    }
    throw new Error(`could not reach ${String(name)} with Tab`);
  };

  await page.goto('/');
  await tabTo('Your name', 'textbox');
  await page.keyboard.type('Keyboard User');
  await page.keyboard.press('Enter');
  await tabTo('Start a meeting');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { name: 'Ready to join?' })).toBeVisible();
  // Navigation moves focus to the page heading, so screen readers announce the new page.
  await expect(page.getByRole('heading', { level: 1 })).toBeFocused();

  await tabTo('Join meeting');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('button', { name: 'Microphone: off' })).toBeEnabled();

  await tabTo('Camera: off');
  await page.keyboard.press('Space');
  await expect(page.getByRole('button', { name: 'Camera: on' })).toBeVisible();
  await page.keyboard.press('Space');
  await expect(page.getByRole('button', { name: 'Camera: off' })).toBeVisible();

  // The meeting opens in full view; Esc returns to the page, the Full view button goes back.
  await expect(page.getByRole('region', { name: 'Meeting' })).toHaveClass(/full-view/);
  await page.keyboard.press('Escape');
  await expect(page.getByRole('region', { name: 'Meeting' })).not.toHaveClass(/full-view/);
  await tabTo('Full view');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('region', { name: 'Meeting' })).toHaveClass(/full-view/);
  await page.keyboard.press('Escape');
  await expect(page.getByRole('region', { name: 'Meeting' })).not.toHaveClass(/full-view/);

  await tabTo('Leave');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { name: 'You left the meeting' })).toBeVisible();
  await context.close();
});
