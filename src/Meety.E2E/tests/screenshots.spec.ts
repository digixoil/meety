import { mkdirSync } from 'node:fs';
import { resolve } from 'node:path';
import { chromium, expect, test, type Browser, type BrowserContext, type Page } from '@playwright/test';
import { enterMeeting, expectVideoPlaying, joinFromLink, secondCamera, startMeeting } from './helpers';
import { pictureToY4m, speechLikeWav } from './fakeCamera';

/** Documentation screenshots (doc/images), dark scheme. Skipped unless MEETY_E2E_DOC_SHOTS names
 * the output directory:
 *   MEETY_E2E_DOC_SHOTS=doc-shots ci/e2e.sh screenshots.spec.ts
 * Alice and Bob each get their own browser whose simulated camera shows their avatar from
 * doc/images/source/{alice,bob}.svg (or another picture type, or MEETY_E2E_PEOPLE); without one,
 * Chromium's test pattern is shown instead. */
const shots = process.env.MEETY_E2E_DOC_SHOTS;
const people = process.env.MEETY_E2E_PEOPLE || resolve(import.meta.dirname, '../../../doc/images/source');
const desktop = { width: 1280, height: 800 };
const phone = { width: 390, height: 844 };
const mediaArgs = ['--use-fake-device-for-media-stream', '--use-fake-ui-for-media-stream', '--autoplay-policy=no-user-gesture-required'];

test.skip(!shots, 'documentation screenshots only on request (MEETY_E2E_DOC_SHOTS)');
test.setTimeout(120_000);

interface Person {
  browser: Browser;
  context: BrowserContext;
  page: Page;
}

/** A browser of its own, so its simulated camera can show this person's avatar. */
async function person(name: string, helper: Browser, baseURL: string, viewport: { width: number; height: number }, talks = false): Promise<Person> {
  const args = [...mediaArgs];
  if (talks) {
    const wav = resolve('test-results', `voice-${name}.wav`);
    speechLikeWav(wav);
    args.push(`--use-file-for-fake-audio-capture=${wav}`);
  }
  for (const extension of ['svg', 'jpg', 'jpeg', 'png', 'webp']) {
    const y4m = resolve('test-results', `camera-${name}.y4m`);
    if (await pictureToY4m(helper, resolve(people, `${name}.${extension}`), y4m)) {
      args.push(`--use-file-for-fake-video-capture=${y4m}`);
      break;
    }
  }
  if (!args.some((arg) => arg.startsWith('--use-file-for-fake-video-capture'))) console.warn(`no avatar for ${name} in ${people}: using the test pattern`);
  const browser = await chromium.launch({ args });
  const context = await browser.newContext({ baseURL, viewport, colorScheme: 'dark', permissions: ['camera', 'microphone'] });
  return { browser, context, page: await context.newPage() };
}

/** Wakes or keeps the floating controls, waits for transitions, saves the picture. */
async function shot(page: Page, name: string, pointer: 'controls' | 'away' = 'controls'): Promise<void> {
  const { width, height } = page.viewportSize()!;
  await page.mouse.move(width / 2, pointer === 'controls' ? height - 40 : 10);
  if (pointer === 'controls') await page.mouse.move(width / 2 + 200, height - 30); // off the buttons: no tooltip
  await page.waitForTimeout(500);
  await page.screenshot({ path: `${shots}/${name}.png` });
}

/** Waits briefly for the speaking ring on `name`'s tile; the picture is taken either way. */
async function speaking(page: Page, name: string): Promise<void> {
  await page
    .locator('.tile.speaking', { hasText: name })
    .first()
    .waitFor({ timeout: 8000 })
    .catch(() => console.warn(`no speaking ring for ${name} yet`));
}

/** Waits until `name`'s remote video arrives in a high quality layer and has settled: early frames
 * of a new stream are low resolution and blocky. */
async function settled(page: Page, name: string): Promise<void> {
  await expect
    .poll(() => page.getByLabel(`Video of ${name}`, { exact: true }).evaluate((video: HTMLVideoElement) => video.videoWidth), { timeout: 20_000 })
    .toBeGreaterThanOrEqual(640);
  await page.waitForTimeout(3000);
}

async function turnOn(page: Page, device: 'Camera' | 'Microphone'): Promise<void> {
  await page.getByRole('button', { name: `${device}: off` }).click();
  await expect(page.getByRole('button', { name: `${device}: on` })).toBeVisible();
}

test('Documentation screenshots', async ({ browser, baseURL }) => {
  mkdirSync('test-results', { recursive: true });
  const alice = await person('alice', browser, baseURL!, desktop);
  const bob = await person('bob', browser, baseURL!, phone, true);
  // Alice has a second camera, so the camera switch shows on her own picture.
  await alice.context.addInitScript(secondCamera);
  // Bob's browser is a phone's: it cannot share a screen, so the button is not there.
  await bob.context.addInitScript(() => {
    delete (MediaDevices.prototype as { getDisplayMedia?: unknown }).getDisplayMedia;
  });
  try {
    // Start page and pre-join (desktop).
    await alice.page.goto('/');
    await expect(alice.page.getByLabel('Your name')).toBeVisible();
    await alice.page.getByLabel('Your name').blur();
    await shot(alice.page, 'home', 'away');
    const url = await startMeeting(alice.page, 'Alice');
    await shot(alice.page, 'pre-join', 'away');

    // Both in the meeting with cameras on; Bob talks (a generated speech-like sound).
    await enterMeeting(alice.page);
    await turnOn(alice.page, 'Camera');
    await joinFromLink(bob.page, url, 'Bob');
    await enterMeeting(bob.page);
    await turnOn(bob.page, 'Camera');
    await turnOn(bob.page, 'Microphone');
    await expectVideoPlaying(alice.page, 'Bob');
    await expectVideoPlaying(bob.page, 'Alice');
    await settled(alice.page, 'Bob');
    // The "You are muted" note fades a few seconds after entering; the pictures show the plain view.
    await expect(alice.page.getByText('You are muted')).toHaveCount(0, { timeout: 10_000 });

    // The meeting opens in full view; the page view first, full view further below. A click, not
    // Esc: a key press would leave a keyboard focus ring on the last control in the pictures.
    await alice.page.getByRole('button', { name: 'Full view' }).click();
    await bob.page.getByRole('button', { name: 'Full view' }).click();
    await expect(alice.page.locator('.full-view')).toHaveCount(0);
    // Default view: grid (with Bob's speaking ring when his beep is detected), then one video focused.
    await speaking(alice.page, 'Bob');
    await shot(alice.page, 'meeting');
    await alice.page.getByRole('button', { name: 'Focus Bob' }).click();
    await expect(alice.page.getByRole('group', { name: 'Focused video' })).toBeVisible();
    await shot(alice.page, 'focus-view');
    await alice.page.getByRole('button', { name: 'Show all' }).click();

    // Full view: grid with controls, then a focused video after the controls have faded.
    await alice.page.getByRole('button', { name: 'Full view' }).click();
    await expect(alice.page.locator('.full-view')).toBeVisible();
    await shot(alice.page, 'full-view');
    await alice.page.getByRole('button', { name: 'Focus Bob' }).click();
    await alice.page.mouse.move(desktop.width / 2, 10);
    await expect(alice.page.getByRole('toolbar', { name: 'Meeting controls' })).toHaveCSS('opacity', '0', { timeout: 6000 });
    await shot(alice.page, 'full-view-focus', 'away');

    // Phone: default view, then full view.
    await speaking(bob.page, 'Bob');
    await shot(bob.page, 'meeting-phone');
    await bob.page.getByRole('button', { name: 'Full view' }).click();
    await expect(bob.page.locator('.full-view')).toBeVisible();
    await shot(bob.page, 'full-view-phone');
  } finally {
    await alice.browser.close();
    await bob.browser.close();
  }
});
