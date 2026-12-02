import { expect, type Browser, type BrowserContext, type Page } from '@playwright/test';

/** Records every media API call and every captured track, before any page script runs. */
const mediaInstrumentation = () => {
  const record = { calls: [] as string[], tracks: [] as MediaStreamTrack[] };
  (window as unknown as { __media: typeof record }).__media = record;
  const devices = navigator.mediaDevices;
  if (!devices) return;
  for (const name of ['getUserMedia', 'getDisplayMedia', 'enumerateDevices'] as const) {
    const original = (devices[name] as ((...args: unknown[]) => Promise<unknown>) | undefined)?.bind(devices);
    if (!original) continue;
    Object.defineProperty(devices, name, {
      configurable: true,
      value: async (...args: unknown[]) => {
        record.calls.push(name);
        const result = await original(...args);
        if (result instanceof MediaStream) record.tracks.push(...result.getTracks());
        return result;
      },
    });
  }
};

export interface MediaRecord {
  calls: string[];
  liveTracks: { kind: string; label: string }[];
  endedTracks: number;
}

export async function newVisitor(browser: Browser): Promise<{ context: BrowserContext; page: Page }> {
  const context = await browser.newContext();
  await context.addInitScript(mediaInstrumentation);
  const page = await context.newPage();
  return { context, page };
}

export function media(page: Page): Promise<MediaRecord> {
  return page.evaluate(() => {
    const record = (window as unknown as { __media: { calls: string[]; tracks: MediaStreamTrack[] } }).__media;
    return {
      calls: [...record.calls],
      liveTracks: record.tracks.filter((track) => track.readyState === 'live').map((track) => ({ kind: track.kind, label: track.label })),
      endedTracks: record.tracks.filter((track) => track.readyState === 'ended').length,
    };
  });
}

export async function setName(page: Page, name: string): Promise<void> {
  await page.getByLabel('Your name').fill(name);
  await page.getByRole('button', { name: 'Continue' }).click();
}

/** Home → name → start; returns the invitation URL shown on the pre-join screen. */
export async function startMeeting(page: Page, name: string): Promise<string> {
  await page.goto('/');
  await setName(page, name);
  await page.getByRole('button', { name: 'Start a meeting' }).click();
  await expect(page.getByRole('heading', { name: 'Ready to join?' })).toBeVisible();
  return page.getByLabel('Invitation link').inputValue();
}

export async function joinFromLink(page: Page, url: string, name: string): Promise<void> {
  await page.goto(url);
  await setName(page, name);
  await expect(page.getByRole('heading', { name: 'Ready to join?' })).toBeVisible();
}

export async function enterMeeting(page: Page): Promise<void> {
  await page.getByRole('button', { name: 'Join meeting' }).click();
  await expect(page.getByRole('button', { name: 'Microphone: off' })).toBeEnabled();
}

/** The remote video of `name` is playing and its frames advance. */
export async function expectVideoPlaying(page: Page, name: string): Promise<void> {
  const video = page.getByLabel(`Video of ${name}`, { exact: true });
  await expect(video).toBeVisible();
  await expect
    .poll(() => video.evaluate((element: HTMLVideoElement) => element.readyState >= 2 && element.videoWidth > 0))
    .toBe(true);
  const first = await video.evaluate((element: HTMLVideoElement) => element.currentTime);
  await expect.poll(() => video.evaluate((element: HTMLVideoElement) => element.currentTime)).toBeGreaterThan(first);
}

/** At least one remote audio element carries a live audio track. */
export async function expectRemoteAudio(page: Page): Promise<void> {
  await expect
    .poll(() =>
      page.evaluate(() =>
        [...document.querySelectorAll('audio')].some((element) => {
          const stream = element.srcObject;
          return stream instanceof MediaStream && stream.getAudioTracks().some((track) => track.readyState === 'live');
        }),
      ),
    )
    .toBe(true);
}
