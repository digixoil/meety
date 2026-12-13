import { spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { expect, test, type Page } from '@playwright/test';
import { enterMeeting, joinFromLink, media, newVisitor, setName } from './helpers';

// ci/e2e.sh sets an integration key and turns the reference page on for the run.
const apiKey = process.env.MEETY_E2E_INTEGRATION_KEY ?? '';

test('Integration API: a launch link joins at once with camera and microphone; a forged one does nothing', async ({ browser }) => {
  test.skip(!apiKey, 'needs the integration key of ci/e2e.sh');
  const { context, page } = await newVisitor(browser);
  const started = await page.request.post('/integration/v1/meetings', {
    headers: { Authorization: `Bearer ${apiKey}` },
    data: { camera: true, microphone: true, joinDirectly: true },
  });
  expect(started.status()).toBe(201);
  const { key, url } = (await started.json()) as { key: string; url: string };
  const link = new URL(url);
  expect(link.searchParams.get('launch')).toBeTruthy();

  // A visitor with a saved name: no pre-join screen, both devices on, a clean address.
  await page.goto('/');
  await setName(page, 'Dana');
  // Saved before the link opens.
  await expect(page.getByRole('button', { name: 'Start a meeting' })).toBeVisible();
  await page.goto(link.pathname + link.search);
  await expect(page.getByRole('button', { name: 'Microphone: on' })).toBeEnabled();
  await expect(page.getByRole('button', { name: 'Camera: on' })).toBeEnabled();
  await expect(page.getByText('You joined with your camera and microphone on.')).toBeVisible();
  expect(new URL(page.url()).search).toBe('');
  const record = await media(page);
  expect(record.liveTracks.map((track) => track.kind).sort()).toEqual(['audio', 'video']);
  await context.close();

  // The same meeting with a made-up launch value: the ordinary pre-join screen, nothing touched.
  const other = await newVisitor(browser);
  await other.page.goto('/');
  await setName(other.page, 'Eve');
  await other.page.goto(`/conference/${key}?launch=AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA`);
  await expect(other.page.getByRole('heading', { name: 'Ready to join?' })).toBeVisible();
  await expect(other.page.getByRole('switch', { name: 'Camera' })).toHaveAttribute('aria-checked', 'false');
  await expect(other.page.getByRole('switch', { name: 'Microphone' })).toHaveAttribute('aria-checked', 'false');
  expect((await media(other.page)).calls).toEqual([]);
  await other.context.close();
});

test('Integration API: closeOnLeave closes a tab opened for the meeting, and otherwise says it can be closed', async ({ browser }) => {
  test.skip(!apiKey, 'needs the integration key of ci/e2e.sh');
  const startLink = async (page: Page) => {
    const started = await page.request.post('/integration/v1/meetings', {
      headers: { Authorization: `Bearer ${apiKey}` },
      data: { joinDirectly: true, closeOnLeave: true },
    });
    expect(started.status()).toBe(201);
    const url = new URL(((await started.json()) as { url: string }).url);
    return url.pathname + url.search;
  };
  const leave = async (page: Page) => {
    const controls = page.getByRole('toolbar', { name: 'Meeting controls' });
    await expect(page.getByRole('button', { name: 'Microphone: off' })).toBeEnabled();
    await controls.hover();
    await page.getByRole('button', { name: 'Leave' }).click();
  };

  // As from another application: a tab opened by a script, without a way back to its opener.
  const { context, page } = await newVisitor(browser);
  await page.goto('/');
  await setName(page, 'Dana');
  await expect(page.getByRole('button', { name: 'Start a meeting' })).toBeVisible();
  const link = await startLink(page);
  const [opened] = await Promise.all([
    context.waitForEvent('page'),
    page.evaluate((target) => void window.open(target, '_blank', 'noopener'), link),
  ]);
  const closed = opened.waitForEvent('close');
  await leave(opened);
  await closed;

  // A tab with a history of its own stays open: the exit page, with camera and microphone released.
  const kept = await context.newPage();
  await kept.goto('/');
  await kept.goto(await startLink(kept));
  await leave(kept);
  await expect(kept.getByText('You can close this tab.')).toBeVisible();
  await expect(kept.getByRole('button', { name: 'Rejoin' })).toBeVisible();
  expect((await media(kept)).liveTracks).toEqual([]);
  await context.close();
});

test('Integration reference: works under the CSP, requests go to this server only, the key is not kept', async ({ browser, baseURL }) => {
  test.skip(!apiKey, 'needs the integration key of ci/e2e.sh');
  const context = await browser.newContext();
  await context.addInitScript(() => {
    const violations: string[] = [];
    (window as unknown as { __csp: string[] }).__csp = violations;
    document.addEventListener('securitypolicyviolation', (event) => violations.push(`${event.violatedDirective} ${event.blockedURI}`));
  });
  const page = await context.newPage();
  const origin = new URL(baseURL ?? '').origin;
  const elsewhere: string[] = [];
  page.on('request', (request) => {
    const target = new URL(request.url());
    if (!['data:', 'blob:'].includes(target.protocol) && target.origin !== origin) elsewhere.push(request.url());
  });

  await page.goto('/integration/reference');
  await expect(page.getByRole('heading', { name: 'Meety integration API' }).first()).toBeVisible();
  await expect(page.getByText(/Served by Meety v\S+/u).first()).toBeVisible();

  // Try "Start an ordinary meeting now" from the page with the key typed in.
  await page.getByPlaceholder('Token').first().fill(apiKey);
  // Operations further down are drawn when reached: open it from the sidebar.
  await page.getByRole('link', { name: 'Start an ordinary meeting now' }).first().click();
  await page.getByRole('button', { name: /Test Request.*post \/integration\/v1\/meetings\b/u }).click();
  const answered = page.waitForResponse((response) => response.url() === `${origin}/integration/v1/meetings`);
  await page.getByRole('dialog').getByRole('button', { name: /Send post request to/u }).click();
  const response = await answered;
  expect(response.status()).toBe(201);
  expect(response.request().headers()['authorization']).toBe(`Bearer ${apiKey}`);
  await expect(page.getByRole('dialog').getByText(/\/conference\//u).first()).toBeVisible();

  // Nothing keeps the key: browser storage, cookies, and the field after a reload.
  const stored = await page.evaluate(() => JSON.stringify([Object.entries(localStorage), Object.entries(sessionStorage), document.cookie]));
  expect(stored).not.toContain(apiKey);
  expect((await context.cookies()).some((cookie) => cookie.value.includes(apiKey))).toBe(false);
  await page.reload();
  await expect(page.getByPlaceholder('Token').first()).toHaveValue('');

  expect(await page.evaluate(() => (window as unknown as { __csp: string[] }).__csp)).toEqual([]);
  expect(elsewhere).toEqual([]);
  await context.close();
});

test('Integration API: the status follows a meeting from its start to its end, and asking does not prolong it', async ({ request }) => {
  test.skip(!apiKey, 'needs the integration key of ci/e2e.sh');
  const headers = { Authorization: `Bearer ${apiKey}` };
  const { key } = (await (await request.post('/integration/v1/meetings', { headers })).json()) as { key: string };
  const ask = async () => {
    const response = await request.get(`/integration/v1/meetings/${key}`, { headers });
    expect(response.status()).toBe(200);
    return (await response.json()) as { key: string; running: boolean; schedule: unknown };
  };

  expect(await ask()).toEqual({ key, running: true, schedule: null });

  // Nobody joins: the meeting ends although it is asked about every second.
  const emptyTimeout = Number(process.env.MEETY_E2E_EMPTY_TIMEOUT ?? 10);
  await expect.poll(async () => (await ask()).running, { intervals: [1_000], timeout: (emptyTimeout + 20) * 1000 }).toBe(false);
});

/** The published example, a client without a browser: what it has printed so far. */
function exampleClient(baseURL: string, ...options: string[]) {
  const script = fileURLToPath(new URL('../../../doc/api/example-media-client.py', import.meta.url));
  const client = spawn('python3', [script, ...options], { env: { ...process.env, MEETY_URL: baseURL, MEETY_API_KEY: apiKey } });
  const printed = { text: '' };
  for (const stream of [client.stdout, client.stderr]) stream.on('data', (chunk: Buffer) => (printed.text += chunk.toString()));
  return { printed, stop: () => client.kill() };
}

/** Sound arrives, not only a track. */
async function expectSound(page: Page): Promise<void> {
  await expect
    .poll(() =>
      page.evaluate(async () => {
        const context = new AudioContext();
        const analyser = context.createAnalyser();
        for (const element of document.querySelectorAll('audio')) {
          if (element.srcObject instanceof MediaStream) context.createMediaStreamSource(element.srcObject).connect(analyser);
        }
        const samples = new Uint8Array(analyser.fftSize);
        let loudest = 0;
        for (let i = 0; i < 10; i++) {
          await new Promise((resolve) => setTimeout(resolve, 50));
          analyser.getByteTimeDomainData(samples);
          loudest = Math.max(loudest, ...samples.map((sample) => Math.abs(sample - 128)));
        }
        await context.close();
        return loudest;
      }),
    )
    .toBeGreaterThan(5);
}

test("Media credentials: a client without a browser and Meety's page hear each other; only entering replaces", async ({
  browser,
  baseURL,
  request,
}) => {
  test.skip(!apiKey, 'needs the integration key of ci/e2e.sh');
  const headers = { Authorization: `Bearer ${apiKey}` };
  const { key } = (await (await request.post('/integration/v1/meetings', { headers })).json()) as { key: string };
  const ask = (participant: string) =>
    request.post(`/integration/v1/meetings/${key}/media-credentials`, { headers, data: { displayName: 'Robin', participant } });

  const { context, page } = await newVisitor(browser);
  await joinFromLink(page, `/conference/${key}`, 'Dana');
  await enterMeeting(page);
  await page.getByRole('button', { name: 'Microphone: off' }).click();

  const first = exampleClient(baseURL ?? '', '--key', key, '--name', 'Robin', '--participant', 'robin');
  await expect.poll(() => first.printed.text).toContain('hears Dana');
  await expect(page.getByText('Robin').first()).toBeVisible();
  await expectSound(page);

  // Asking disturbs nobody, however often and at the same time.
  const answers = await Promise.all(Array.from({ length: 10 }, () => ask('robin')));
  expect(answers.map((answer) => answer.status())).toEqual(Array(10).fill(200));

  // The meeting is full (3): no place for a further participant, but for somebody who is inside.
  const other = await newVisitor(browser);
  await joinFromLink(other.page, `/conference/${key}`, 'Eve');
  await enterMeeting(other.page);
  // LiveKit counts a new participant a moment later.
  await expect.poll(async () => (await ask('sam')).status()).toBe(409);
  expect(((await (await ask('sam')).json()) as { type: string }).type).toBe('urn:meety:conference-full');
  expect((await ask('robin')).status()).toBe(200);
  expect(first.printed.text).not.toMatch(/elsewhere|over/u);

  // A second connection of the same participant takes over, also into the full meeting.
  const second = exampleClient(baseURL ?? '', '--key', key, '--name', 'Robin', '--participant', 'robin');
  await expect.poll(() => second.printed.text).toContain('hears Dana');
  await expect.poll(() => first.printed.text).toContain('connected elsewhere');
  await expectSound(page);
  expect(second.printed.text).not.toMatch(/elsewhere|over/u);

  first.stop();
  second.stop();
  await other.context.close();
  await context.close();
});
