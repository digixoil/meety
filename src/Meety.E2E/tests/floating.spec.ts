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
  await expect(floating.getByRole('toolbar', { name: 'Floating view' })).toBeAttached();
  return floating;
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
  await expect(alice.page.getByText('Shown in the floating window')).toBeVisible();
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

test('Floating view: a participant joining with video is visible in the window without scrolling', async ({ browser }) => {
  const { alice, bob } = await meetingWithBob(browser);
  const floating = await openFloatingWindow(alice.page);
  await frames(floating.getByLabel('Video of Bob', { exact: true }));

  const cid = await newVisitor(browser);
  await joinFromLink(cid.page, alice.page.url(), 'Cid');
  await enterMeeting(cid.page);
  await cid.page.getByRole('button', { name: 'Camera: off' }).click();
  await frames(floating.getByLabel('Video of Cid', { exact: true }));

  // Both tiles inside the window (it was sized for one); the list does not need scrolling.
  const fit = await floating.evaluate(() => {
    const list = document.querySelector('.floating-tiles') as HTMLElement;
    const tiles = [...list.querySelectorAll('.tile')].map((tile) => tile.getBoundingClientRect());
    return {
      count: tiles.length,
      inside: tiles.every((tile) => tile.top >= 0 && tile.bottom <= window.innerHeight + 0.5),
      scrolls: list.scrollHeight > list.clientHeight + 1,
      heights: tiles.map((tile) => Math.round(tile.height)),
    };
  });
  expect(fit.count).toBe(2);
  expect(fit.inside).toBe(true);
  expect(fit.scrolls).toBe(false);
  for (const height of fit.heights) expect(height).toBeGreaterThanOrEqual(80);

  await alice.context.close();
  await bob.context.close();
  await cid.context.close();
});

test('Floating view: alone, the window shows the Meety symbol and "Waiting for others", centred', async ({ browser }) => {
  const { context, page } = await newVisitor(browser);
  await startMeeting(page, 'Alice');
  await enterMeeting(page);
  const floating = await openFloatingWindow(page);

  await expect(floating.getByText('Waiting for others', { exact: true })).toBeVisible();
  const layout = await floating.evaluate(() => {
    const symbol = (document.querySelector('.floating-empty svg') as SVGElement).getBoundingClientRect();
    return { width: symbol.width, middle: symbol.left + symbol.width / 2, window: window.innerWidth };
  });
  expect(layout.width).toBeGreaterThan(30);
  expect(Math.abs(layout.middle - layout.window / 2)).toBeLessThan(4);
  await context.close();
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

/** As in browsers with only the video player (Safari, Chrome on Android). */
const withoutWindowApi = () => {
  Reflect.deleteProperty(window, 'documentPictureInPicture');
};

/** The indicator element's state: in the player, its picture size, its status, frames shown. */
function indicatorState(page: Page) {
  return page.evaluate(() => {
    const element = document.querySelector('video.floating-source') as HTMLVideoElement | null;
    return {
      inPlayer: !!element && document.pictureInPictureElement === element,
      size: element ? `${element.videoWidth}x${element.videoHeight}` : '',
      status: element?.dataset.status ?? '',
      frames: element?.getVideoPlaybackQuality().totalVideoFrames ?? 0,
      resizes: (window as unknown as { indicatorResizes?: number }).indicatorResizes ?? 0,
    };
  });
}

async function openIndicator(page: Page) {
  await page.getByRole('toolbar', { name: 'Meeting controls' }).hover();
  await page.getByRole('button', { name: 'Floating view' }).click();
  await expect(page.getByRole('button', { name: 'Floating view' })).toHaveAttribute('aria-pressed', 'true');
  await expect.poll(async () => (await indicatorState(page)).inPlayer).toBe(true);
  await expect.poll(async () => (await indicatorState(page)).size).toBe('480x270');
  // From now on its picture must not change size (the browser would resize its player).
  await page.evaluate(() => {
    const element = document.querySelector('video.floating-source') as HTMLVideoElement;
    (window as unknown as { indicatorResizes: number }).indicatorResizes = 0;
    element.addEventListener('resize', () => (window as unknown as { indicatorResizes: number }).indicatorResizes++);
  });
}

test("Floating view without the window API: the browser's player shows the meeting indicator, also alone and with sound only", async ({ browser }) => {
  const alice = await newVisitor(browser);
  await alice.context.addInitScript(withoutWindowApi);
  const bob = await newVisitor(browser);
  const url = await startMeeting(alice.page, 'Alice');
  await enterMeeting(alice.page);
  const pages = alice.context.pages().length;

  // Alone, waiting: the indicator opens in the player, from a local canvas.
  await openIndicator(alice.page);
  expect((await indicatorState(alice.page)).status).toBe('waiting');
  await expect(alice.page.getByRole('list', { name: 'Participants' })).toBeVisible();
  expect(alice.context.pages().length).toBe(pages);

  // Bob joins with his microphone only: the indicator changes its words, not its size.
  await joinFromLink(bob.page, url, 'Bob');
  await enterMeeting(bob.page);
  await bob.page.getByRole('button', { name: 'Microphone: off' }).click();
  await expect.poll(async () => (await indicatorState(alice.page)).status).toBe('ongoing');
  await expectRemoteAudio(alice.page);

  // Nothing was captured or published for it: no device request on Alice's side, and Bob sees
  // no video from her.
  expect((await media(alice.page)).calls).toEqual([]);
  await expect(bob.page.getByLabel('Video of Alice', { exact: true })).toHaveCount(0);

  // Closing the player (the browser's own close) keeps the meeting.
  await alice.page.evaluate(() => document.exitPictureInPicture());
  await expect(alice.page.getByRole('button', { name: 'Floating view' })).toHaveAttribute('aria-pressed', 'false');
  await expect(alice.page.getByRole('button', { name: 'Leave' })).toBeVisible();
  await expectRemoteAudio(alice.page);
  expect((await indicatorState(alice.page)).resizes).toBe(0);

  await alice.context.close();
  await bob.context.close();
});

test('Floating view without the window API: videos and focus never change the indicator; no frames while closed, one a second while open; leaving releases it', async ({ browser }) => {
  const { alice, bob } = await meetingWithBob(browser, withoutWindowApi);
  // Player closed: no frames while nothing changes (no drawing loop).
  await expect.poll(async () => (await indicatorState(alice.page)).frames).toBeGreaterThan(0);
  const closedStart = (await indicatorState(alice.page)).frames;
  await alice.page.waitForTimeout(2000);
  expect((await indicatorState(alice.page)).frames - closedStart).toBe(0);

  await openIndicator(alice.page);
  const stream = await alice.page.evaluate(() => {
    const element = document.querySelector('video.floating-source') as HTMLVideoElement;
    const track = (element.srcObject as MediaStream).getVideoTracks()[0] as MediaStreamTrack;
    (window as unknown as { indicatorTrack: MediaStreamTrack }).indicatorTrack = track;
    return { id: track.id, label: track.label };
  });

  // Player open: the picture again about once a second (some players need fresh frames).
  const openStart = (await indicatorState(alice.page)).frames;
  await alice.page.waitForTimeout(2000);
  const sent = (await indicatorState(alice.page)).frames - openStart;
  expect(sent).toBeGreaterThanOrEqual(1);
  expect(sent).toBeLessThanOrEqual(3);

  // Bob's camera off and on again, Bob focused, back to all: same player, same stream, same size.
  await bob.page.getByRole('button', { name: 'Camera: on' }).click();
  await expect(alice.page.getByLabel('Video of Bob', { exact: true })).toHaveCount(0);
  await bob.page.getByRole('button', { name: 'Camera: off' }).click();
  await expect(alice.page.getByLabel('Video of Bob', { exact: true })).toBeVisible();
  await alice.page.getByRole('button', { name: 'Focus Bob' }).click();
  await alice.page.getByRole('button', { name: 'Show all' }).click();
  const state = await indicatorState(alice.page);
  expect(state).toMatchObject({ inPlayer: true, size: '480x270', status: 'ongoing', resizes: 0 });
  expect(
    await alice.page.evaluate(
      () => ((document.querySelector('video.floating-source') as HTMLVideoElement).srcObject as MediaStream).getVideoTracks()[0]?.id,
    ),
  ).toBe(stream.id);

  // Bob leaves: the indicator says so.
  await bob.page.getByRole('toolbar', { name: 'Meeting controls' }).hover();
  await bob.page.getByRole('button', { name: 'Leave' }).click();
  await expect.poll(async () => (await indicatorState(alice.page)).status).toBe('waiting');

  // Leaving: the player closes and the indicator's stream is stopped.
  await alice.page.getByRole('toolbar', { name: 'Meeting controls' }).hover();
  await alice.page.getByRole('button', { name: 'Leave' }).click();
  await expect(alice.page.getByRole('heading', { name: 'You left the meeting' })).toBeVisible();
  await expect.poll(() => alice.page.evaluate(() => document.pictureInPictureElement === null)).toBe(true);
  expect(await alice.page.evaluate(() => (window as unknown as { indicatorTrack: MediaStreamTrack }).indicatorTrack.readyState)).toBe('ended');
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

test('Phone-width window: the controls stay usable with large text and on a small phone', async ({ browser }) => {
  const { context, page } = await newVisitor(browser);
  await startMeeting(page, 'Alice');
  await enterMeeting(page);
  const toolbar = page.getByRole('toolbar', { name: 'Meeting controls' });
  const layout = () =>
    toolbar.evaluate((bar) => {
      const box = bar.getBoundingClientRect();
      const buttons = [...bar.querySelectorAll(':scope > button')].map((button) => {
        const own = button.getBoundingClientRect();
        const icon = (button.querySelector('svg') as SVGElement).getBoundingClientRect();
        return { top: Math.round(own.top), left: own.left, right: own.right, width: own.width, height: own.height, iconFits: icon.left >= own.left - 0.5 && icon.right <= own.right + 0.5 && icon.bottom <= own.bottom + 0.5 };
      });
      return { left: box.left, right: box.right, buttons, overflow: document.documentElement.scrollWidth > window.innerWidth };
    });
  const check = async () => {
    const { left, right, buttons, overflow } = await layout();
    expect(buttons).toHaveLength(8);
    expect(new Set(buttons.map((button) => button.top)).size).toBe(1);
    expect(overflow).toBe(false);
    for (const button of buttons) {
      expect(button.left).toBeGreaterThanOrEqual(left);
      expect(button.right).toBeLessThanOrEqual(right);
      expect(button.width).toBeGreaterThanOrEqual(24); // WCAG 2.2 target size (minimum)
      expect(button.height).toBeGreaterThanOrEqual(44);
      expect(button.height).toBeLessThanOrEqual(64);
      expect(button.iconFits).toBe(true);
    }
  };

  // Text at 200% (browser or system text size) on a 390 px phone.
  await page.setViewportSize({ width: 390, height: 844 });
  await page.addStyleTag({ content: 'html { font-size: 200% !important; }' });
  await check();
  // A small phone (320 px) at the normal text size.
  await page.addStyleTag({ content: 'html { font-size: 100% !important; }' });
  await page.setViewportSize({ width: 320, height: 640 });
  await check();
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
