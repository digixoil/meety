import { expect, test, type Page } from '@playwright/test';
import { enterMeeting, expectRemoteAudio, joinFromLink, media, newVisitor, startMeeting } from './helpers';

/** Two people in a meeting; the second has camera and microphone on. */
async function meetingWithBob(browser: import('@playwright/test').Browser, aliceInit?: () => void, bobInit?: () => void) {
  const alice = await newVisitor(browser);
  if (aliceInit) await alice.context.addInitScript(aliceInit);
  const bob = await newVisitor(browser);
  if (bobInit) await bob.context.addInitScript(bobInit);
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
  await expect(floating.getByRole('toolbar', { name: 'Floating view' })).toBeAttached();
  return floating;
}

/** A phone's camera held upright: a drawn 360x640 picture; the microphone stays the simulated one. */
const portraitCamera = () => {
  const devices = navigator.mediaDevices;
  const getUserMedia = devices.getUserMedia.bind(devices);
  Object.defineProperty(devices, 'getUserMedia', {
    configurable: true,
    value: async (constraints?: MediaStreamConstraints) => {
      if (!constraints?.video) return getUserMedia(constraints);
      const canvas = document.createElement('canvas');
      canvas.width = 360;
      canvas.height = 640;
      const context = canvas.getContext('2d') as CanvasRenderingContext2D;
      setInterval(() => {
        context.fillStyle = '#1d4ed8';
        context.fillRect(0, 0, 360, 640);
        context.fillStyle = '#fff';
        context.fillText(String(performance.now()), 20, 40);
      }, 100);
      return canvas.captureStream(10);
    },
  });
};

/** The size of the browser's video player picture: always 960x540, whatever it shows. */
async function expectPlayerPicture(player: import('@playwright/test').Locator) {
  await expect
    .poll(() => player.evaluate((element: HTMLVideoElement) => `${element.videoWidth}x${element.videoHeight}`))
    .toBe('960x540');
}

test('Floating view: the other participants in a window on top; closing it does not leave', async ({ browser }) => {
  const { alice, bob } = await meetingWithBob(browser);
  const joinRequests: string[] = [];
  alice.page.on('request', (request) => {
    if (request.url().includes('/join')) joinRequests.push(request.url());
  });

  const floating = await openFloatingWindow(alice.page);

  // Neutral title, the page's own style sheet under the server's security headers, Bob's video
  // playing in the floating window, not Alice's own tile, no audio element there.
  expect(await floating.title()).toBe('Meety');
  await expect
    .poll(() => floating.evaluate(() => getComputedStyle(document.querySelector('.floating-actions') as Element).position))
    .toBe('fixed');
  await frames(floating.getByLabel('Video of Bob', { exact: true }));
  await expect(floating.getByText('Alice (you)')).toHaveCount(0);
  expect(await floating.locator('audio').count()).toBe(0);
  await expect(floating.getByRole('toolbar', { name: 'Meeting controls' })).toHaveCount(0);
  await expect(alice.page.getByText('The meeting is shown in the floating window.')).toBeVisible();
  await expect(alice.page.getByRole('list', { name: 'Participants' })).toHaveCount(0);
  await expectRemoteAudio(alice.page);

  // The meeting's controls stay in the meeting window and act while the floating view is open.
  await alice.page.getByRole('toolbar', { name: 'Meeting controls' }).hover();
  await alice.page.getByRole('button', { name: 'Microphone: off' }).click();
  await expect(alice.page.getByRole('button', { name: 'Microphone: on' })).toBeVisible();
  await expectRemoteAudio(bob.page);

  // Close floating view (shown on hover): back to the page, still in the meeting.
  await floating.locator('.floating').hover();
  await floating.getByRole('button', { name: 'Close floating view' }).click();
  await expect.poll(() => floating.isClosed()).toBe(true);
  await expect(alice.page.getByRole('list', { name: 'Participants' })).toBeVisible();
  await expect(alice.page.getByRole('button', { name: 'Microphone: on' })).toHaveCount(1);

  // Back to the meeting: the same, from the other button.
  const again = await openFloatingWindow(alice.page);
  await again.locator('.floating').hover();
  await again.getByRole('button', { name: 'Back to the meeting' }).click();
  await expect.poll(() => again.isClosed()).toBe(true);
  await expect(alice.page.getByLabel('Video of Bob', { exact: true })).toBeVisible();

  // Closed by the browser's own control: the same.
  const third = await openFloatingWindow(alice.page);
  await third.close();
  await expect(alice.page.getByRole('list', { name: 'Participants' })).toBeVisible();

  // Leaving from the page closes the floating window and releases the devices.
  const fourth = await openFloatingWindow(alice.page);
  await alice.page.getByRole('toolbar', { name: 'Meeting controls' }).hover();
  await alice.page.getByRole('button', { name: 'Leave' }).click();
  await expect(alice.page.getByRole('heading', { name: 'You left the meeting' })).toBeVisible();
  await expect.poll(() => fourth.isClosed()).toBe(true);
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
  // As in browsers with only the video player (Safari, Chrome on Android); Bob's camera is
  // portrait, as a phone held upright.
  const { alice, bob } = await meetingWithBob(
    browser,
    () => {
      Reflect.deleteProperty(window, 'documentPictureInPicture');
    },
    portraitCamera,
  );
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
  const player = alice.page.locator('video.floating-source');
  await frames(player);
  // One fixed 16:9 picture, cut from Bob's portrait camera (not stretched).
  await expectPlayerPicture(player);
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

test('Phone-width window: the eight controls keep one row across the whole width', async ({ browser }) => {
  const { context, page } = await newVisitor(browser);
  await page.setViewportSize({ width: 390, height: 844 });
  await startMeeting(page, 'Alice');
  await enterMeeting(page);

  const toolbar = page.getByRole('toolbar', { name: 'Meeting controls' });
  const buttons = toolbar.getByRole('button');
  await expect(buttons).toHaveCount(8);
  const boxes = await buttons.evaluateAll((elements) => elements.map((element) => element.getBoundingClientRect().toJSON() as DOMRect));
  expect(new Set(boxes.map((box) => Math.round(box.top))).size).toBe(1);
  // Edge to edge: the bar spans the screen, the buttons share it as large touch targets.
  const bar = await toolbar.boundingBox();
  expect(bar?.width).toBeGreaterThan(370);
  for (const box of boxes) {
    expect(box.width).toBeGreaterThanOrEqual(42);
    expect(box.height).toBeGreaterThanOrEqual(46);
  }
  await context.close();
});

test('Phone in the background: after 5 s the others see the initials instead of a black picture; the camera continues on return', async ({ browser }) => {
  // A phone browser (as the media library detects one) with the camera on.
  const alice = await newVisitor(browser);
  await alice.context.addInitScript(() => {
    Object.defineProperty(Navigator.prototype, 'userAgentData', {
      configurable: true,
      get: () => ({ mobile: true, brands: [], platform: 'Android' }),
    });
  });
  const bob = await newVisitor(browser);
  const url = await startMeeting(alice.page, 'Alice');
  await enterMeeting(alice.page);
  await joinFromLink(bob.page, url, 'Bob');
  await enterMeeting(bob.page);
  await alice.page.getByRole('button', { name: 'Camera: off' }).click();
  await frames(bob.page.getByLabel('Video of Alice', { exact: true }));

  const setVisibility = (state: 'hidden' | 'visible') =>
    alice.page.evaluate((value) => {
      Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => value });
      Object.defineProperty(document, 'hidden', { configurable: true, get: () => value === 'hidden' });
      document.dispatchEvent(new Event('visibilitychange'));
    }, state);

  await setVisibility('hidden');
  // Bob: Alice's video goes, her initials show (not a black picture).
  await expect(bob.page.getByLabel('Video of Alice', { exact: true })).toHaveCount(0, { timeout: 15_000 });
  await expect(bob.page.getByRole('list', { name: 'Participants' }).getByText('A', { exact: true })).toBeVisible();
  // Alice: the camera is still on and held.
  await expect(alice.page.getByRole('button', { name: 'Camera: on' })).toHaveCount(1);
  expect((await media(alice.page)).liveTracks.map((track) => track.kind)).toEqual(['video']);

  await setVisibility('visible');
  await frames(bob.page.getByLabel('Video of Alice', { exact: true }));
  // Nothing captured anew.
  expect((await media(alice.page)).calls.filter((call) => call === 'getUserMedia')).toHaveLength(1);

  await alice.context.close();
  await bob.context.close();
});

test("Floating view without the window API: the video player follows the participant maximized in the page", async ({ browser }) => {
  const { alice, bob } = await meetingWithBob(browser, () => {
    Reflect.deleteProperty(window, 'documentPictureInPicture');
  });
  // Bob's camera is landscape, Cid's portrait (a phone held upright).
  const cid = await newVisitor(browser);
  await cid.context.addInitScript(portraitCamera);
  await joinFromLink(cid.page, alice.page.url(), 'Cid');
  await enterMeeting(cid.page);
  await cid.page.getByRole('button', { name: 'Camera: off' }).click();
  await expect(alice.page.getByLabel('Video of Cid', { exact: true })).toBeVisible();

  // The player is open with Bob's video (the first).
  await alice.page.getByRole('toolbar', { name: 'Meeting controls' }).hover();
  await alice.page.getByRole('button', { name: 'Floating view' }).click();
  const player = alice.page.locator('video.floating-source');
  await frames(player);
  const shownTrack = () => player.getAttribute('data-shows');
  await expect.poll(shownTrack).toBe('Bob');
  await expectPlayerPicture(player);
  // From now on the player's picture must never change size (the browser would resize the
  // floating window).
  await player.evaluate((element: HTMLVideoElement) => {
    (window as unknown as { resizes: number }).resizes = 0;
    element.addEventListener('resize', () => (window as unknown as { resizes: number }).resizes++);
  });

  // Maximizing Cid in the page moves the open player to Cid, without closing it.
  await alice.page.getByRole('button', { name: 'Focus Cid' }).click();
  await expect.poll(shownTrack).toBe('Cid');
  expect(await alice.page.evaluate(() => document.pictureInPictureElement?.classList.contains('floating-source'))).toBe(true);
  await frames(player);
  // Same picture size for Cid's portrait video, and back to Bob: no resize at any point.
  await expectPlayerPicture(player);
  await alice.page.getByRole('button', { name: 'Focus Bob' }).click();
  await expect.poll(shownTrack).toBe('Bob');
  await frames(player);
  expect(await alice.page.evaluate(() => (window as unknown as { resizes: number }).resizes)).toBe(0);

  await alice.context.close();
  await bob.context.close();
  await cid.context.close();
});
