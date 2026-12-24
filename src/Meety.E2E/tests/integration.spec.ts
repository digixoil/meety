import { expect, test, type APIRequestContext } from '@playwright/test';
import { enterMeeting, expectRemoteAudio, expectVideoPlaying, newVisitor, setName } from './helpers';

// ci/e2e.sh sets an integration key and turns the reference page on for the run.
const apiKey = process.env.MEETY_E2E_INTEGRATION_KEY ?? '';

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

  // Try "Create a meeting, or find it again" from the page with the key typed in.
  await page.getByPlaceholder('Token').first().fill(apiKey);
  // Operations further down are drawn when reached: open it from the sidebar.
  await page.getByRole('link', { name: 'Create a meeting, or find it again' }).first().click();
  await page.getByRole('button', { name: /Test Request.*post \/integration\/v1\/meetings\b/u }).click();
  const answered = page.waitForResponse((response) => response.url() === `${origin}/integration/v1/meetings`);
  await page.getByRole('dialog').getByRole('button', { name: /Send post request to/u }).click();
  const response = await answered;
  expect(response.status()).toBe(201);
  expect(response.request().headers()['authorization']).toBe(`Bearer ${apiKey}`);
  await expect(page.getByRole('dialog').getByText(/"occurrence"/u).first()).toBeVisible();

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

test('Integration API: the status follows a meeting from its creation to its end, and asking does not prolong it', async ({ request }) => {
  test.skip(!apiKey, 'needs the integration key of ci/e2e.sh');
  const headers = { Authorization: `Bearer ${apiKey}` };
  const reference = `e2e-${Date.now()}`;
  const created = await request.post('/integration/v1/meetings', { headers, data: { reference, startTimeoutSeconds: 10 } });
  expect(created.status()).toBe(201);
  const { occurrence } = (await created.json()) as { occurrence: string };
  const ask = async () => {
    const response = await request.get(`/integration/v1/meetings/${reference}`, { headers });
    expect(response.status()).toBe(200);
    return (await response.json()) as { id: string; state: string; occurrence: string | null; connections: unknown[] | null };
  };

  expect(await ask()).toMatchObject({ id: reference, state: 'running', occurrence, connections: [] });

  // The same request finds it again; nobody joins, so it ends although it is asked about every second.
  expect((await request.post('/integration/v1/meetings', { headers, data: { reference, startTimeoutSeconds: 10 } })).status()).toBe(200);
  await expect.poll(async () => (await ask()).state, { intervals: [1_000], timeout: 40_000 }).toBe('absent');
  expect((await request.delete(`/integration/v1/meetings/${reference}?occurrence=${occurrence}`, { headers })).status()).toBe(204);
});

/** Creates an open meeting and returns its id and common link. */
async function createMeeting(request: APIRequestContext) {
  const created = await request.post('/integration/v1/meetings', { headers: { Authorization: `Bearer ${apiKey}` }, data: {} });
  expect(created.status()).toBe(201);
  return (await created.json()) as { id: string; link: string };
}

async function admit(request: APIRequestContext, id: string, data: Record<string, unknown>) {
  const admitted = await request.post(`/integration/v1/meetings/${id}/admissions`, {
    headers: { Authorization: `Bearer ${apiKey}` },
    data,
  });
  expect(admitted.status()).toBe(200);
  return ((await admitted.json()) as { link: string }).link;
}

test('Admission links: a personal link joins at once with its devices, the common link after a name, and they see and hear each other', async ({ browser, request }) => {
  test.skip(!apiKey, 'needs the integration key of ci/e2e.sh');
  const { id, link } = await createMeeting(request);
  const personal = await admit(request, id, { displayName: 'Alice', camera: true, microphone: true, joinDirectly: true });

  const alice = await newVisitor(browser);
  await alice.page.goto(personal);
  await expect(alice.page.getByRole('button', { name: 'Microphone: on' })).toBeEnabled();
  await expect(alice.page.getByRole('button', { name: 'Copy link' })).toHaveCount(0);

  const bob = await newVisitor(browser);
  await bob.page.goto(link);
  await setName(bob.page, 'Bob');
  await enterMeeting(bob.page);

  await expectVideoPlaying(bob.page, 'Alice');
  await expectRemoteAudio(bob.page);
  await bob.page.getByRole('button', { name: 'Microphone: off' }).click();
  await expectRemoteAudio(alice.page);
  await alice.context.close();
  await bob.context.close();
});

test('Admission links: forged and expired links are refused, leaving can close the page', async ({ browser, request }) => {
  test.skip(!apiKey, 'needs the integration key of ci/e2e.sh');
  const { id } = await createMeeting(request);
  const { context, page } = await newVisitor(browser);

  const closing = await admit(request, id, { displayName: 'Carol', joinDirectly: true, onLeave: 'close' });
  await page.goto(`${closing.slice(0, -4)}AAAA`);
  await expect(page.getByRole('heading', { name: 'This link is not valid.' })).toBeVisible();

  const expiring = await admit(request, id, { displayName: 'Carol', expiresInSeconds: 1 });
  await page.waitForTimeout(2_000);
  await page.goto(expiring);
  await expect(page.getByRole('heading', { name: 'This link has expired.' })).toBeVisible();

  // Opened by a script, as an application does: the browser lets the page close itself.
  const [opened] = await Promise.all([context.waitForEvent('page'), page.evaluate((url) => window.open(url), closing)]);
  await expect(opened.getByRole('button', { name: 'Leave' })).toBeEnabled();
  await opened.getByRole('button', { name: 'Leave' }).click();
  await opened.waitForEvent('close');
  await context.close();
});
