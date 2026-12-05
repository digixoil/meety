import { expect, test, type Page } from '@playwright/test';
import { enterMeeting, expectRemoteAudio, joinFromLink, media, newVisitor, startMeeting } from './helpers';

/** Two people in a meeting; the second has camera and microphone on. */
async function meetingWithBob(browser: import('@playwright/test').Browser, aliceInit?: () => void) {
  const alice = await newVisitor(browser);
  if (aliceInit) await alice.context.addInitScript(aliceInit);
  const bob = await newVisitor(browser);
  const url = await startMeeting(alice.page, 'Alice');
  await enterMeeting(alice.page);
  await joinFromLink(bob.page, url, 'Bob');
  await enterMeeting(bob.page);
  await bob.page.getByRole('button', { name: 'Camera: off' }).click();
  await bob.page.getByRole('button', { name: 'Microphone: off' }).click();
  await expect(alice.page.getByLabel('Video of Bob', { exact: true })).toBeVisible();
  return { alice, bob };
}

async function frames(video: import('@playwright/test').Locator) {
  await expect
    .poll(() => video.evaluate((element: HTMLVideoElement) => element.readyState >= 2 && element.videoWidth > 0))
    .toBe(true);
  const first = await video.evaluate((element: HTMLVideoElement) => element.currentTime);
  await expect.poll(() => video.evaluate((element: HTMLVideoElement) => element.currentTime)).toBeGreaterThan(first);
}

async function openFloatingWindow(page: Page): Promise<Page> {
  await page.getByRole('toolbar', { name: 'Meeting controls' }).hover();
  const opened = page.context().waitForEvent('page');
  await page.getByRole('button', { name: 'Floating view' }).click();
  const floating = await opened;
  await expect(floating.getByRole('toolbar', { name: 'Meeting controls' })).toBeVisible();
  return floating;
}

test('Floating view: the same meeting in a window on top; its controls act on the meeting; closing it does not leave', async ({ browser }) => {
  const { alice, bob } = await meetingWithBob(browser);
  const joinRequests: string[] = [];
  alice.page.on('request', (request) => {
    if (request.url().includes('/join')) joinRequests.push(request.url());
  });

  const floating = await openFloatingWindow(alice.page);

  // Neutral title, the page's own style sheet under the server's security headers, Bob's video
  // playing in the floating window, and no audio element there (sound stays in the page).
  expect(await floating.title()).toBe('Meety');
  await expect.poll(() => floating.evaluate(() => getComputedStyle(document.body).overflow)).toBe('hidden');
  await frames(floating.getByLabel('Video of Bob', { exact: true }));
  expect(await floating.locator('audio').count()).toBe(0);
  await expect(floating.getByText('2 participants')).toBeVisible();
  await expect(alice.page.getByText('The meeting is shown in the floating window.')).toBeVisible();
  await expect(alice.page.getByRole('list', { name: 'Participants' })).toHaveCount(0);
  await expectRemoteAudio(alice.page);

  // The floating window's microphone is the meeting's microphone: one capture, heard by Bob.
  await floating.getByRole('button', { name: 'Microphone: off' }).click();
  await expect(floating.getByRole('button', { name: 'Microphone: on' })).toBeVisible();
  await expect(alice.page.getByRole('button', { name: 'Microphone: on' })).toHaveCount(1);
  expect((await media(alice.page)).liveTracks.map((track) => track.kind)).toEqual(['audio']);
  await expectRemoteAudio(bob.page);

  // Closing the window: back to the page, still in the meeting, microphone still on.
  await floating.close();
  await expect(alice.page.getByRole('list', { name: 'Participants' })).toBeVisible();
  await expect(alice.page.getByLabel('Video of Bob', { exact: true })).toBeVisible();
  await expect(alice.page.getByRole('button', { name: 'Microphone: on' })).toHaveCount(1);
  await expect(bob.page.getByText('Alice', { exact: true })).toBeVisible();

  // Leaving from the floating window: one leave, devices released, the window closes.
  const again = await openFloatingWindow(alice.page);
  await again.getByRole('button', { name: 'Leave' }).click();
  await expect(alice.page.getByRole('heading', { name: 'You left the meeting' })).toBeVisible();
  await expect.poll(() => again.isClosed()).toBe(true);
  await expect.poll(async () => (await media(alice.page)).liveTracks.length).toBe(0);
  await expect(bob.page.getByText('Alice', { exact: true })).toHaveCount(0);
  expect(joinRequests).toEqual([]);

  await alice.context.close();
  await bob.context.close();
});

test('Floating view: the window closes when the meeting page goes back to the start', async ({ browser }) => {
  const { alice, bob } = await meetingWithBob(browser);
  const floating = await openFloatingWindow(alice.page);
  alice.page.on('dialog', (dialog) => void dialog.accept());

  await alice.page.goto('/');

  await expect.poll(() => floating.isClosed()).toBe(true);
  await expect(bob.page.getByText('Alice', { exact: true })).toHaveCount(0);
  await alice.context.close();
  await bob.context.close();
});

test("Floating view without the window API: the browser's video player shows Bob; it closes when his video ends", async ({ browser }) => {
  // As in browsers with only the video player (Safari, Chrome on Android).
  const { alice, bob } = await meetingWithBob(browser, () => {
    Reflect.deleteProperty(window, 'documentPictureInPicture');
  });
  const pages = alice.context.pages().length;

  await alice.page.getByRole('toolbar', { name: 'Meeting controls' }).hover();
  await alice.page.getByRole('button', { name: 'Floating view' }).click();

  await expect(alice.page.getByRole('button', { name: 'Floating view' })).toHaveAttribute('aria-pressed', 'true');
  const shown = () =>
    alice.page.evaluate(() => {
      const element = document.pictureInPictureElement;
      return element instanceof HTMLVideoElement && element.classList.contains('floating-source');
    });
  expect(await shown()).toBe(true);
  await frames(alice.page.locator('video.floating-source'));
  // The page keeps its tiles; no extra window.
  await expect(alice.page.getByRole('list', { name: 'Participants' })).toBeVisible();
  expect(alice.context.pages().length).toBe(pages);

  await bob.page.getByRole('button', { name: 'Camera: on' }).click();

  await expect(alice.page.getByText('The floating view closed: there is no video to show.')).toBeVisible();
  expect(await shown()).toBe(false);
  await expect(alice.page.getByRole('button', { name: 'Floating view' })).toHaveAttribute('aria-pressed', 'false');
  await alice.context.close();
  await bob.context.close();
});

test('Floating view button: the eight controls keep one row on a phone-width window', async ({ browser }) => {
  const { context, page } = await newVisitor(browser);
  await page.setViewportSize({ width: 390, height: 844 });
  await startMeeting(page, 'Alice');
  await enterMeeting(page);

  const buttons = page.getByRole('toolbar', { name: 'Meeting controls' }).getByRole('button');
  await expect(buttons).toHaveCount(8);
  const tops = await buttons.evaluateAll((elements) => elements.map((element) => Math.round(element.getBoundingClientRect().top)));
  expect(new Set(tops).size).toBe(1);
  await context.close();
});
