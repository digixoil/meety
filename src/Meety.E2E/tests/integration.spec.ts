import { expect, test } from '@playwright/test';
import { media, newVisitor, setName } from './helpers';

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
