import { expect, test } from '@playwright/test';
import { enterMeeting, expectRemoteAudio, expectVideoPlaying, joinFromLink, media, newVisitor, setName, startMeeting } from './helpers';

test('S04: home, name, pre-join and receive-only join capture nothing', async ({ browser }) => {
  const { context, page } = await newVisitor(browser);

  await startMeeting(page, 'Alice');
  await enterMeeting(page);
  await expect(page.getByText('Alice (you)')).toBeVisible();

  const record = await media(page);
  expect(record.calls).toEqual([]); // not even device enumeration
  expect(record.liveTracks).toEqual([]);
  await expect(page.getByRole('button', { name: 'Camera: off' })).toHaveAttribute('aria-pressed', 'false');
  await expect(page.getByText('You are muted. Others cannot hear you.')).toBeVisible();
  await context.close();
});

test('S07/S08: two visitors exchange audio and video; same names stay distinct', async ({ browser }) => {
  const alice = await newVisitor(browser);
  const bob = await newVisitor(browser);

  const url = await startMeeting(alice.page, 'Sam');
  await enterMeeting(alice.page);
  await joinFromLink(bob.page, url, 'Sam');
  await enterMeeting(bob.page);

  await alice.page.getByRole('button', { name: 'Microphone: off' }).click();
  await alice.page.getByRole('button', { name: 'Camera: off' }).click();
  await bob.page.getByRole('button', { name: 'Camera: off' }).click();
  await bob.page.getByRole('button', { name: 'Microphone: off' }).click();

  await expectVideoPlaying(bob.page, 'Sam');
  await expectVideoPlaying(alice.page, 'Sam');
  await expectRemoteAudio(bob.page);
  await expectRemoteAudio(alice.page);
  await expect(alice.page.getByText('Sam (you)')).toBeVisible();
  await expect(alice.page.getByRole('list', { name: 'Participants' }).getByRole('listitem')).toHaveCount(2);

  await alice.context.close();
  await bob.context.close();
});

test('S05/S09: a device is captured only when turned on and released when turned off', async ({ browser }) => {
  const { context, page } = await newVisitor(browser);
  await startMeeting(page, 'Alice');
  await enterMeeting(page);

  await page.getByRole('button', { name: 'Camera: off' }).click();
  await expect(page.getByRole('button', { name: 'Camera: on' })).toBeVisible();
  let record = await media(page);
  expect(record.calls.filter((call) => call === 'getUserMedia')).toHaveLength(1);
  expect(record.liveTracks.map((track) => track.kind)).toEqual(['video']);

  await page.getByRole('button', { name: 'Camera: on' }).click();
  await expect(page.getByRole('button', { name: 'Camera: off' })).toBeVisible();
  await expect.poll(async () => (await media(page)).liveTracks.length).toBe(0);

  await page.getByRole('button', { name: 'Microphone: off' }).click();
  await expect(page.getByRole('button', { name: 'Microphone: on' })).toBeVisible();
  record = await media(page);
  expect(record.liveTracks.map((track) => track.kind)).toEqual(['audio']);

  await page.getByRole('button', { name: 'Leave' }).click();
  await expect(page.getByRole('heading', { name: 'You left the meeting' })).toBeVisible();
  await expect.poll(async () => (await media(page)).liveTracks.length).toBe(0);
  await context.close();
});

test('S12: the meeting continues when its creator leaves; remote publication stops', async ({ browser }) => {
  const alice = await newVisitor(browser);
  const bob = await newVisitor(browser);
  const url = await startMeeting(alice.page, 'Alice');
  await enterMeeting(alice.page);
  await joinFromLink(bob.page, url, 'Bob');
  await enterMeeting(bob.page);
  await alice.page.getByRole('button', { name: 'Camera: off' }).click();
  await expectVideoPlaying(bob.page, 'Alice');

  await alice.page.getByRole('button', { name: 'Leave' }).click();

  await expect(bob.page.getByLabel('Video of Alice')).toHaveCount(0);
  await expect(bob.page.getByRole('list', { name: 'Participants' }).getByRole('listitem')).toHaveCount(1);
  await expect(bob.page.getByRole('button', { name: 'Leave' })).toBeVisible();
  await alice.context.close();
  await bob.context.close();
});

test('Joins and leaves play a sound and are announced; sounds can be turned off', async ({ browser }) => {
  // Counts the notes each browser starts (Web Audio oscillators).
  const countTones = () => {
    const record = { tones: 0 };
    (window as unknown as { __tones: typeof record }).__tones = record;
    const start = OscillatorNode.prototype.start;
    OscillatorNode.prototype.start = function (...args: Parameters<OscillatorNode['start']>) {
      record.tones++;
      return start.apply(this, args);
    };
  };
  const tones = (page: import('@playwright/test').Page) =>
    page.evaluate(() => (window as unknown as { __tones: { tones: number } }).__tones.tones);
  const alice = await newVisitor(browser);
  const bob = await newVisitor(browser);
  await alice.context.addInitScript(countTones);
  await bob.context.addInitScript(countTones);

  const url = await startMeeting(alice.page, 'Alice');
  await enterMeeting(alice.page);
  await expect(alice.page.getByText('You joined the meeting. Nobody else is here yet.')).toBeAttached();
  await expect.poll(() => tones(alice.page)).toBe(3); // own join: three rising notes

  await joinFromLink(bob.page, url, 'Bob');
  await enterMeeting(bob.page);
  await expect(bob.page.getByText('You joined the meeting. 1 other person is here.')).toBeAttached();
  await expect(alice.page.getByText('Bob joined the meeting.')).toBeAttached();
  await expect.poll(() => tones(alice.page)).toBe(5); // someone joined: two notes
  await expect.poll(() => tones(bob.page)).toBe(3); // Bob's own join only, not one per person there

  // Sounds off: announcements continue, tones do not; the choice survives a new meeting page.
  await alice.page.getByRole('button', { name: 'Sounds: on' }).click();
  await bob.page.getByRole('button', { name: 'Leave' }).click();
  await expect(alice.page.getByText('Bob left the meeting.')).toBeAttached();
  await alice.page.waitForTimeout(500);
  expect(await tones(alice.page)).toBe(5);
  await expect.poll(() => tones(bob.page)).toBe(6); // Bob's own leave: three falling notes
  await alice.page.reload();
  await alice.page.getByRole('button', { name: 'Join meeting' }).click();
  await expect(alice.page.getByRole('button', { name: 'Sounds: off' })).toBeVisible();
  await alice.context.close();
  await bob.context.close();
});

test('S25: after a reload, devices are off again and nothing is captured', async ({ browser }) => {
  const { context, page } = await newVisitor(browser);
  const url = await startMeeting(page, 'Alice');
  await enterMeeting(page);
  await page.getByRole('button', { name: 'Camera: off' }).click();
  await expect(page.getByRole('button', { name: 'Camera: on' })).toBeVisible();

  page.on('dialog', (dialog) => void dialog.accept());
  await page.goto(url);
  await expect(page.getByRole('heading', { name: 'Ready to join?' })).toBeVisible();
  await enterMeeting(page);

  const record = await media(page);
  expect(record.calls.filter((call) => call === 'getUserMedia')).toEqual([]);
  await expect(page.getByRole('button', { name: 'Camera: off' })).toBeVisible();
  await context.close();
});

test('S15: an unknown or ended meeting shows the unavailable page without asking for a name', async ({ browser }) => {
  const { context, page } = await newVisitor(browser);
  await page.goto('/conference/AAAAAAAAAAAAAAAAAAAAAA');
  await expect(page.getByRole('heading', { name: 'This meeting is not available' })).toBeVisible();
  await expect(page.getByLabel('Your name')).toHaveCount(0);
  await context.close();
});

test('S03: a direct link without a saved name asks for one, then shows the pre-join screen', async ({ browser }) => {
  const host = await newVisitor(browser);
  const guest = await newVisitor(browser);
  const url = await startMeeting(host.page, 'Host');

  await guest.page.goto(url);
  await expect(guest.page.getByRole('heading', { name: 'What should others call you?' })).toBeVisible();
  await setName(guest.page, 'Guest');

  await expect(guest.page.getByRole('heading', { name: 'Ready to join?' })).toBeVisible();
  await expect(guest.page.getByText('You will join as')).toContainText('Guest');
  await host.context.close();
  await guest.context.close();
});

test('Focus: a remote video can be enlarged while the others float as thumbnails', async ({ browser }) => {
  const alice = await newVisitor(browser);
  const bob = await newVisitor(browser);
  const url = await startMeeting(alice.page, 'Alice');
  await enterMeeting(alice.page);
  await joinFromLink(bob.page, url, 'Bob');
  await enterMeeting(bob.page);
  await alice.page.getByRole('button', { name: 'Camera: off' }).click();
  await expectVideoPlaying(bob.page, 'Alice');

  await bob.page.getByRole('button', { name: 'Focus Alice' }).click();

  const stage = bob.page.getByRole('group', { name: 'Focused video' });
  await expect(stage.getByLabel('Video of Alice', { exact: true })).toBeVisible();
  await expectVideoPlaying(bob.page, 'Alice');
  const thumbs = bob.page.getByRole('list', { name: 'Other participants' });
  await expect(thumbs.getByText('Bob (you)')).toBeVisible();
  const stageBox = await stage.boundingBox();
  const thumbBox = await thumbs.boundingBox();
  expect(stageBox && thumbBox && stageBox.width * stageBox.height > 4 * thumbBox.width * thumbBox.height).toBe(true);

  await bob.page.keyboard.press('Escape');
  await expect(bob.page.getByRole('list', { name: 'Participants' }).getByRole('listitem')).toHaveCount(2);
  await alice.context.close();
  await bob.context.close();
});

test('Long names stay inside tiles, thumbnails and the page (desktop and phone width)', async ({ browser }) => {
  const longName = 'W'.repeat(64); // 64 characters is the maximum; W is the widest letter
  const alice = await newVisitor(browser);
  const bob = await newVisitor(browser);
  const url = await startMeeting(alice.page, longName);
  await expect(alice.page.getByText('You will join as')).toBeVisible();
  await enterMeeting(alice.page);
  await joinFromLink(bob.page, url, 'Bob');
  await enterMeeting(bob.page);

  const page = alice.page;
  const contained = async (caption: import('@playwright/test').Locator) => {
    const tile = caption.locator('xpath=ancestor::*[contains(concat(" ", @class, " "), " tile ")][1]');
    const [c, t] = [await caption.boundingBox(), await tile.boundingBox()];
    return c !== null && t !== null && c.x >= t.x - 0.5 && c.x + c.width <= t.x + t.width + 0.5;
  };
  const noSideScroll = () => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth);
  const ownCaption = () => page.locator('.tile-name').filter({ hasText: longName });

  for (const width of [1100, 390]) {
    await page.setViewportSize({ width, height: 800 });
    // Grid
    await expect(ownCaption()).toBeVisible();
    expect(await contained(ownCaption())).toBe(true);
    expect(await noSideScroll()).toBe(true);
    // Focus on Bob: the long name is in a thumbnail now
    await page.getByRole('button', { name: 'Focus Bob' }).click();
    const thumbCaption = page.getByRole('list', { name: 'Other participants' }).locator('.tile-name');
    await expect(thumbCaption).toBeVisible();
    expect(await contained(thumbCaption)).toBe(true);
    expect(await noSideScroll()).toBe(true);
    await page.screenshot({ path: `${process.env.MEETY_E2E_SHOTS ?? 'test-results'}/long-name-${width}.png` });
    await page.getByRole('button', { name: 'Show all' }).click();
  }
  await expect(page.locator('.tile-label', { hasText: longName })).toHaveAttribute('title', `${longName} (you)`);
  await alice.context.close();
  await bob.context.close();
});

test('Video is not reloaded when other state changes (no flicker while people talk)', async ({ browser }) => {
  const alice = await newVisitor(browser);
  const bob = await newVisitor(browser);
  const url = await startMeeting(alice.page, 'Alice');
  await enterMeeting(alice.page);
  await joinFromLink(bob.page, url, 'Bob');
  await enterMeeting(bob.page);
  await bob.page.getByRole('button', { name: 'Camera: off' }).click();
  await expectVideoPlaying(alice.page, 'Bob');

  // Watch Bob's video element on Alice's screen: any reload empties it or swaps its stream.
  const video = alice.page.getByLabel('Video of Bob', { exact: true });
  await video.evaluate((element: HTMLVideoElement) => {
    const w = window as unknown as { __reloads: number; __stream: MediaProvider | null; __element: HTMLVideoElement };
    w.__reloads = 0;
    w.__stream = element.srcObject;
    w.__element = element;
    element.addEventListener('emptied', () => (w.__reloads += 1));
  });

  // Each microphone change makes Alice's client refresh its participant state, as speaking does.
  for (let i = 0; i < 3; i++) {
    await bob.page.getByRole('button', { name: 'Microphone: off' }).click();
    await expect(alice.page.getByText(', microphone on')).toHaveCount(1);
    await bob.page.getByRole('button', { name: 'Microphone: on' }).click();
    await expect(alice.page.getByText(', microphone off')).toHaveCount(2);
  }

  const result = await video.evaluate((element: HTMLVideoElement) => {
    const w = window as unknown as { __reloads: number; __stream: MediaProvider | null; __element: HTMLVideoElement };
    return { reloads: w.__reloads, sameElement: w.__element === element, sameStream: w.__stream === element.srcObject };
  });
  expect(result).toEqual({ reloads: 0, sameElement: true, sameStream: true });
  await alice.context.close();
  await bob.context.close();
});

test('Full view fills the window; controls float, fade and come back; captions stay inside', async ({ browser }) => {
  const alice = await newVisitor(browser);
  const bob = await newVisitor(browser);
  const url = await startMeeting(alice.page, 'Alice');
  await enterMeeting(alice.page);
  await joinFromLink(bob.page, url, 'Bob');
  await enterMeeting(bob.page);
  await bob.page.getByRole('button', { name: 'Camera: off' }).click();
  await bob.page.getByRole('button', { name: 'Microphone: off' }).click();
  await expectVideoPlaying(alice.page, 'Bob');
  const page = alice.page;
  const shots = process.env.MEETY_E2E_SHOTS ?? 'test-results';

  // The meeting opened in full view.
  await expect(page.getByRole('region', { name: 'Meeting' })).toHaveClass(/full-view/);
  // Captions keep one height with and without the muted badge (Alice muted, Bob talking).
  await expect(page.locator('.tile-name', { hasText: 'Bob' }).locator('.muted-badge')).toHaveCount(0);
  const heights = await page.locator('.grid .tile-name').evaluateAll((elements) => elements.map((element) => element.getBoundingClientRect().height));
  expect(new Set(heights).size, `caption heights ${heights.join(', ')}`).toBe(1);

  const inside = async (selector: string) => {
    const viewport = page.viewportSize()!;
    for (const box of await page.locator(selector).evaluateAll((elements) =>
      elements.map((element) => element.getBoundingClientRect().toJSON() as DOMRect),
    )) {
      if (box.left < 0 || box.top < 0 || box.right > viewport.width + 0.5 || box.bottom > viewport.height + 0.5) return false;
    }
    return true;
  };

  for (const viewport of [
    { width: 1280, height: 720 }, // two tiles side by side
    { width: 1280, height: 800 }, // stacked into strips wider than 16:9
    { width: 390, height: 844 },
  ]) {
    await page.setViewportSize(viewport);
    const meeting = page.getByRole('region', { name: 'Meeting' });
    if (!/full-view/u.test((await meeting.getAttribute('class')) ?? '')) {
      await page.getByRole('button', { name: 'Full view' }).click();
    }
    await expect(meeting).toHaveClass(/full-view/);
    expect(await meeting.boundingBox()).toEqual({ x: 0, y: 0, ...viewport });
    expect(await inside('.tile-name')).toBe(true);
    // Each video fills its tile (cropped around the middle), also in strips much wider than 16:9.
    for (const tile of await page.locator('.full-view .grid .tile').all()) {
      if ((await tile.locator('video').count()) === 0) continue; // camera off: initials, no video
      const [t, v] = [await tile.boundingBox(), await tile.locator('video').boundingBox()];
      if (!t || !v) continue;
      expect(Math.abs(v.height - t.height), `video ${JSON.stringify(v)} in tile ${JSON.stringify(t)}`).toBeLessThan(2);
      expect(Math.abs(v.y - t.y)).toBeLessThan(2);
    }
    await page.screenshot({ path: `${shots}/full-grid-${viewport.width}.png` });

    await page.getByRole('button', { name: 'Focus Bob' }).click();
    const main = page.getByRole('group', { name: 'Focused video' });
    const box = (await main.boundingBox())!;
    expect(box.width * box.height).toBeGreaterThan(0.95 * viewport.width * viewport.height);
    await expectVideoPlaying(page, 'Bob');
    expect(await inside('.tile-name, .show-all')).toBe(true);

    // Controls fade after inactivity (pointer away from them) and return near the bottom edge.
    await page.mouse.move(viewport.width / 2, 10);
    const controls = page.getByRole('toolbar', { name: 'Meeting controls' });
    await expect(controls).toHaveCSS('opacity', '0', { timeout: 6000 });
    await page.screenshot({ path: `${shots}/full-focus-idle-${viewport.width}.png` });
    await page.mouse.move(viewport.width / 2, viewport.height - 40);
    await expect(controls).toHaveCSS('opacity', '1');
    // Visible controls never cover a caption.
    const bar = (await controls.boundingBox())!;
    for (const caption of await page.locator('.tile-name').all()) {
      const c = await caption.boundingBox();
      if (!c) continue;
      const overlaps = c.x < bar.x + bar.width && c.x + c.width > bar.x && c.y < bar.y + bar.height && c.y + c.height > bar.y;
      expect(overlaps, `caption "${await caption.innerText()}" ${JSON.stringify(c)} under controls ${JSON.stringify(bar)} at ${viewport.width}px`).toBe(false);
    }
    await page.screenshot({ path: `${shots}/full-focus-${viewport.width}.png` });

    await page.keyboard.press('Escape'); // back to the grid
    await page.keyboard.press('Escape'); // out of full view
    await expect(meeting).not.toHaveClass(/full-view/);
  }
  await alice.context.close();
  await bob.context.close();
});

// ---- Lifecycle and capacity: need the short room timeouts and the 2-person cap of ci/e2e.sh ----

const emptyTimeout = Number(process.env.MEETY_E2E_EMPTY_TIMEOUT ?? 0);
const departureTimeout = Number(process.env.MEETY_E2E_DEPARTURE_TIMEOUT ?? 0);
const maxParticipants = Number(process.env.MEETY_E2E_MAX_PARTICIPANTS ?? 0);
const shortTimeouts = emptyTimeout > 0 && departureTimeout > 0;
const keyOf = (url: string) => new URL(url).pathname.split('/').pop()!;
const conferenceStatus = async (page: import('@playwright/test').Page, key: string) =>
  (await page.request.get(`/api/conferences/${key}`)).status();

test('S14: a meeting nobody joins ends after the empty timeout; its link shows the unavailable page', async ({ browser }) => {
  test.skip(!shortTimeouts, 'needs the short room timeouts of ci/e2e.sh');
  const { context, page } = await newVisitor(browser);
  const url = await startMeeting(page, 'Alice');
  const key = keyOf(url);
  expect(await conferenceStatus(page, key)).toBe(200);

  await expect.poll(() => conferenceStatus(page, key), { timeout: (emptyTimeout + 30) * 1000, intervals: [1000] }).toBe(404);

  await page.goto(url);
  await expect(page.getByRole('heading', { name: 'This meeting is not available' })).toBeVisible();
  await context.close();
});

test('S13: a meeting ends after everyone has left (departure timeout)', async ({ browser }) => {
  test.skip(!shortTimeouts, 'needs the short room timeouts of ci/e2e.sh');
  const alice = await newVisitor(browser);
  const bob = await newVisitor(browser);
  const url = await startMeeting(alice.page, 'Alice');
  await enterMeeting(alice.page);
  await joinFromLink(bob.page, url, 'Bob');
  await enterMeeting(bob.page);

  await alice.page.getByRole('button', { name: 'Leave' }).click();
  await bob.page.getByRole('button', { name: 'Leave' }).click();
  await expect(bob.page.getByRole('heading', { name: 'You left the meeting' })).toBeVisible();

  await expect
    .poll(() => conferenceStatus(bob.page, keyOf(url)), { timeout: (departureTimeout + 30) * 1000, intervals: [1000] })
    .toBe(404);
  await alice.context.close();
  await bob.context.close();
});

test('S15/S16: a pre-join screen left open cannot revive an ended meeting', async ({ browser }) => {
  test.skip(!shortTimeouts, 'needs the short room timeouts of ci/e2e.sh');
  const { context, page } = await newVisitor(browser);
  const url = await startMeeting(page, 'Alice');
  const key = keyOf(url);
  await expect.poll(() => conferenceStatus(page, key), { timeout: (emptyTimeout + 30) * 1000, intervals: [1000] }).toBe(404);

  await page.getByRole('button', { name: 'Join meeting' }).click();

  await expect(page.getByRole('heading', { name: 'This meeting is not available' })).toBeVisible();
  expect(await conferenceStatus(page, key)).toBe(404); // not recreated
  await context.close();
});

test('S17: a visitor beyond the participant cap is told the meeting is full', async ({ browser }) => {
  test.skip(maxParticipants < 2, 'needs the participant cap of ci/e2e.sh');
  const visitors = await Promise.all(Array.from({ length: maxParticipants + 1 }, () => newVisitor(browser)));
  const [first, ...others] = visitors;
  const late = others.pop();
  if (!first || !late) throw new Error('not enough visitors');
  const url = await startMeeting(first.page, 'Person 1');
  await enterMeeting(first.page);
  for (const [index, visitor] of others.entries()) {
    await joinFromLink(visitor.page, url, `Person ${index + 2}`);
    await enterMeeting(visitor.page);
  }

  await joinFromLink(late.page, url, 'Late');
  // LiveKit reports participant counts a few seconds late; joins closer together than that are still
  // refused by LiveKit, but only with the generic message.
  await late.page.waitForTimeout(5000);
  await late.page.getByRole('button', { name: 'Join meeting' }).click();

  await expect(late.page.getByRole('alert')).toHaveText('The meeting is full. Try again later.');
  await expect(late.page.getByRole('button', { name: 'Join meeting' })).toBeEnabled(); // can retry later
  await expect(first.page.getByRole('list', { name: 'Participants' }).getByRole('listitem')).toHaveCount(maxParticipants);
  for (const visitor of visitors) await visitor.context.close();
});

test('Three people see and hear each other; the other two continue when the creator leaves', async ({ browser }) => {
  test.skip(maxParticipants !== 0 && maxParticipants < 3, 'needs a participant cap of at least 3');
  const people = [
    { name: 'Alice', ...(await newVisitor(browser)) },
    { name: 'Bob', ...(await newVisitor(browser)) },
    { name: 'Carol', ...(await newVisitor(browser)) },
  ];
  const [alice, bob, carol] = people;
  if (!alice || !bob || !carol) throw new Error('three visitors expected');
  const url = await startMeeting(alice.page, 'Alice');
  await enterMeeting(alice.page);
  for (const person of [bob, carol]) {
    await joinFromLink(person.page, url, person.name);
    await enterMeeting(person.page);
  }
  for (const person of people) {
    await person.page.getByRole('button', { name: 'Microphone: off' }).click();
    await person.page.getByRole('button', { name: 'Camera: off' }).click();
  }

  for (const viewer of people) {
    await expect(viewer.page.getByRole('list', { name: 'Participants' }).getByRole('listitem')).toHaveCount(3);
    for (const other of people.filter((person) => person !== viewer)) {
      await expectVideoPlaying(viewer.page, other.name);
    }
    await expect.poll(() => liveRemoteAudio(viewer.page)).toBe(2);
  }

  await alice.page.getByRole('button', { name: 'Leave' }).click();
  for (const [viewer, other] of [[bob, carol], [carol, bob]] as const) {
    await expect(viewer.page.getByLabel('Video of Alice')).toHaveCount(0);
    await expect(viewer.page.getByRole('list', { name: 'Participants' }).getByRole('listitem')).toHaveCount(2);
    await expectVideoPlaying(viewer.page, other.name);
    await expect.poll(() => liveRemoteAudio(viewer.page)).toBe(1);
  }
  for (const person of people) await person.context.close();
});

/** Number of audio elements playing a live remote track. */
function liveRemoteAudio(page: import('@playwright/test').Page): Promise<number> {
  return page.evaluate(
    () =>
      [...document.querySelectorAll('audio')].filter((element) => {
        const stream = element.srcObject;
        return stream instanceof MediaStream && stream.getAudioTracks().some((track) => track.readyState === 'live');
      }).length,
  );
}

