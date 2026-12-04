import { chromium, expect, test, type Page } from '@playwright/test';
import { expectVideoPlaying, joinFromLink, media, newVisitor, secondCamera, startMeeting } from './helpers';

const liveVideoLabels = async (page: Page) =>
  (await media(page)).liveTracks.filter((track) => track.kind === 'video').map((track) => track.label);

test('Pre-join switches: off on every visit; chosen devices start after entering with one request', async ({ browser }) => {
  const { context, page } = await newVisitor(browser);
  await startMeeting(page, 'Alice');
  const microphone = page.getByRole('switch', { name: 'Microphone' });
  const camera = page.getByRole('switch', { name: 'Camera' });
  await expect(microphone).toHaveAttribute('aria-checked', 'false');
  await expect(camera).toHaveAttribute('aria-checked', 'false');

  await microphone.click();
  await camera.click();
  expect((await media(page)).calls).toEqual([]); // the switches only record the choice

  await page.getByRole('button', { name: 'Join meeting' }).click();
  await expect(page.getByRole('button', { name: 'Microphone: on' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Camera: on' })).toBeVisible();
  const record = await media(page);
  expect(record.calls.filter((call) => call === 'getUserMedia')).toHaveLength(1);
  expect(record.liveTracks.map((track) => track.kind).sort()).toEqual(['audio', 'video']);
  await expect(page.getByText('You are muted. Others cannot hear you.')).toHaveCount(0);

  await page.getByRole('button', { name: 'Leave' }).click();
  await page.getByRole('button', { name: 'Rejoin' }).click();
  await expect(page.getByRole('switch', { name: 'Microphone' })).toHaveAttribute('aria-checked', 'false');
  await expect(page.getByRole('switch', { name: 'Camera' })).toHaveAttribute('aria-checked', 'false');
  await expect.poll(async () => (await media(page)).liveTracks.length).toBe(0);
  await context.close();
});

test('Cameras are listed only while the camera is on', async ({ browser }) => {
  const { context, page } = await newVisitor(browser);
  await startMeeting(page, 'Alice');
  await page.getByRole('button', { name: 'Join meeting' }).click();
  await expect(page.getByRole('button', { name: 'Camera: off' })).toBeEnabled();
  expect((await media(page)).calls).toEqual([]);

  await page.getByRole('button', { name: 'Camera: off' }).click();
  await expect(page.getByRole('button', { name: 'Camera: on' })).toBeVisible();
  await expect.poll(async () => (await media(page)).calls.filter((call) => call === 'enumerateDevices').length).toBeGreaterThan(0);

  await page.getByRole('button', { name: 'Camera: on' }).click();
  await expect(page.getByRole('button', { name: 'Camera: off' })).toBeVisible();
  const listed = (await media(page)).calls.length;
  await page.waitForTimeout(1000);
  expect((await media(page)).calls.length).toBe(listed);
  await context.close();
});

test('Camera switch: one tap moves to the other camera, the previous one is released, others keep seeing video', async ({ browser }) => {
  const alice = await newVisitor(browser);
  await alice.context.addInitScript(secondCamera);
  const bob = await newVisitor(browser);
  const url = await startMeeting(alice.page, 'Alice');
  await alice.page.getByRole('button', { name: 'Join meeting' }).click();
  await joinFromLink(bob.page, url, 'Bob');
  await bob.page.getByRole('button', { name: 'Join meeting' }).click();

  await alice.page.getByRole('button', { name: 'Camera: off' }).click();
  await expectVideoPlaying(bob.page, 'Alice');
  const first = await liveVideoLabels(alice.page);
  expect(first).toHaveLength(1);

  await alice.page.getByRole('button', { name: 'Switch camera to Second camera' }).click();
  // Exactly one camera runs: the new one; the first one's track has ended.
  await expect.poll(() => liveVideoLabels(alice.page)).not.toEqual(first);
  expect(await liveVideoLabels(alice.page)).toHaveLength(1);
  await expect(alice.page.getByRole('button', { name: 'Camera: on' })).toBeVisible();
  await expectVideoPlaying(bob.page, 'Alice');

  // And back: the drawn camera is released again.
  await alice.page.getByRole('button', { name: /^Switch camera to (?!Second camera)/u }).click();
  await expect.poll(() => liveVideoLabels(alice.page)).toEqual(first);
  await expectVideoPlaying(bob.page, 'Alice');
  await alice.context.close();
  await bob.context.close();
});

test('Camera switch: two real cameras, back and forth several times, one camera running at a time', async ({ baseURL }) => {
  // Chromium's own simulated devices, two of them: real device ids and settings, as on a computer.
  const browser = await chromium.launch({
    args: ['--use-fake-device-for-media-stream=device-count=2', '--use-fake-ui-for-media-stream'],
  });
  try {
    const { context, page } = await newVisitor(browser);
    await context.grantPermissions(['camera', 'microphone'], { origin: baseURL });
    await startMeeting(page, 'Alice');
    await page.getByRole('button', { name: 'Join meeting' }).click();
    await page.getByRole('button', { name: 'Camera: off' }).click();
    await expect(page.getByRole('button', { name: 'Camera: on' })).toBeVisible();

    const deviceId = () =>
      page.evaluate(() => {
        const record = (window as unknown as { __media: { tracks: MediaStreamTrack[] } }).__media;
        return record.tracks.find((track) => track.kind === 'video' && track.readyState === 'live')?.getSettings().deviceId;
      });
    const first = await deviceId();
    for (let round = 0; round < 4; round++) {
      const before = await deviceId();
      await page.getByRole('button', { name: /^Switch camera to / }).click();
      // During the switch no camera runs (the current one stops first); then exactly the other one.
      await expect.poll(async () => { const now = await deviceId(); return !!now && now !== before; }).toBe(true);
      await expect(page.getByRole('button', { name: /^Switch camera to / })).not.toHaveAttribute('aria-disabled', 'true');
      expect(await liveVideoLabels(page)).toHaveLength(1);
      await expect(page.getByRole('alert')).toHaveCount(0);
    }
    expect(await deviceId()).toBe(first);
    await context.close();
  } finally {
    await browser.close();
  }
});

test('A camera that stops by itself is turned off with a message; nothing else starts', async ({ browser }) => {
  const { context, page } = await newVisitor(browser);
  await startMeeting(page, 'Alice');
  await page.getByRole('button', { name: 'Join meeting' }).click();
  await page.getByRole('button', { name: 'Camera: off' }).click();
  await expect(page.getByRole('button', { name: 'Camera: on' })).toBeVisible();
  const before = (await media(page)).calls.filter((call) => call === 'getUserMedia').length;

  // What the browser does when the camera is unplugged or its permission is withdrawn.
  await page.evaluate(() => {
    const record = (window as unknown as { __media: { tracks: MediaStreamTrack[] } }).__media;
    record.tracks.find((track) => track.kind === 'video' && track.readyState === 'live')?.dispatchEvent(new Event('ended'));
  });

  await expect(page.getByRole('alert')).toContainText('Your camera stopped');
  await expect(page.getByRole('button', { name: 'Camera: off' })).toBeVisible();
  await expect.poll(async () => (await media(page)).liveTracks.length).toBe(0);
  await page.waitForTimeout(1000);
  expect((await media(page)).calls.filter((call) => call === 'getUserMedia')).toHaveLength(before);
  await context.close();
});
