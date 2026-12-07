import { expect, test, type Page } from '@playwright/test';
import { enterMeeting, expectAccessible, media, newVisitor, setName } from './helpers';

// ci/e2e.sh sets a signing secret and an integration key for the run.
const apiKey = process.env.MEETY_E2E_INTEGRATION_KEY ?? '';
const people = (page: Page) => page.getByRole('list', { name: 'Participants' }).getByRole('listitem');

/** Home → name → Plan for later with the given opening; returns the link shown. */
async function plan(page: Page, opening: string): Promise<string> {
  await page.goto('/');
  await setName(page, 'Alice');
  await page.getByRole('button', { name: 'Plan for later' }).click();
  await page.getByRole('radio', { name: opening }).check();
  await page.getByRole('button', { name: 'Create link' }).click();
  await expect(page.getByRole('heading', { name: /^Planned: / })).toBeVisible();
  return page.getByLabel('Invitation link', { exact: true }).inputValue();
}

test('Scheduled: a meeting planned for later is not open yet, and opening it touches nothing', async ({ browser }) => {
  const alice = await newVisitor(browser);
  const page = alice.page;
  await page.goto('/');
  await setName(page, 'Alice');
  await page.getByRole('button', { name: 'Plan for later' }).click();
  await expectAccessible(page, 'plan form');
  await page.getByRole('radio', { name: 'At the start' }).check();
  await page.getByRole('button', { name: 'Create link' }).click();
  await expect(page.getByRole('heading', { name: /^Planned: / })).toBeVisible();
  await expect(page.getByText('Meety does not keep it')).toBeVisible();
  await expectAccessible(page, 'planned link');
  const url = await page.getByLabel('Invitation link', { exact: true }).inputValue();
  expect(url).toMatch(/\/conference\/[A-Za-z0-9_-]{82}$/u);

  await page.goto(url);
  await expect(page.getByRole('heading', { name: 'Not open yet' })).toBeVisible();
  await expect(page.getByRole('status')).toContainText('It can be opened from');
  await expect(page.getByRole('button', { name: 'Join meeting' })).toBeDisabled();
  await expectAccessible(page, 'scheduled, not open yet');
  expect((await media(page)).calls).toEqual([]);
  await alice.context.close();
});

test('Scheduled: opened early, two people meet through the planned link', async ({ browser }) => {
  const alice = await newVisitor(browser);
  const bob = await newVisitor(browser);
  const url = await plan(alice.page, 'Any time');

  await alice.page.goto(url);
  await expect(alice.page.getByRole('status')).toContainText('You are early');
  await enterMeeting(alice.page);
  await bob.page.goto(url);
  await setName(bob.page, 'Bob');
  await expect(bob.page.getByRole('heading', { name: 'Ready to join?' })).toBeVisible();
  await enterMeeting(bob.page);

  await expect(people(alice.page)).toHaveCount(2);
  await expect(people(bob.page)).toHaveCount(2);
  await alice.context.close();
  await bob.context.close();
});

test('Integration API: instant and scheduled meetings by key; a wrong key is refused', async ({ browser }) => {
  test.skip(!apiKey, 'needs the integration key of ci/e2e.sh');
  const { context, page } = await newVisitor(browser);
  const headers = { Authorization: `Bearer ${apiKey}` };

  const refused = await page.request.post('/integration/v1/meetings', { headers: { Authorization: 'Bearer wrong-key-wrong-key-wrong-key-00' } });
  expect(refused.status()).toBe(401);

  const instant = await page.request.post('/integration/v1/meetings', { headers });
  expect(instant.status()).toBe(201);
  const { url } = (await instant.json()) as { url: string };
  await page.goto(new URL(url).pathname);
  await setName(page, 'Carol');
  await expect(page.getByRole('heading', { name: 'Ready to join?' })).toBeVisible();
  await enterMeeting(page);
  await expect(people(page)).toHaveCount(1);

  const start = new Date(Date.now() + 60 * 60_000);
  const scheduled = await page.request.post('/integration/v1/scheduled-meetings', {
    headers,
    data: { startsAt: start.toISOString(), endsAt: new Date(start.getTime() + 60 * 60_000).toISOString(), opensAt: start.toISOString() },
  });
  expect(scheduled.status()).toBe(201);
  const body = (await scheduled.json()) as { key: string; schedule: { state: string } };
  expect(body.schedule.state).toBe('notYetOpen');
  const lookup = await page.request.get(`/api/conferences/${body.key}`);
  expect(lookup.status()).toBe(200);
  expect(((await lookup.json()) as { schedule: { running: boolean } }).schedule.running).toBe(false);
  await context.close();
});

test('Scheduled: planned in a chosen time zone, shown in each visitor\'s own zone', async ({ browser }) => {
  const alice = await newVisitor(browser, { timezoneId: 'Europe/Stockholm', locale: 'en-GB' });
  const bob = await newVisitor(browser, { timezoneId: 'Asia/Tokyo', locale: 'en-GB' });
  const page = alice.page;
  const day = new Date(Date.now() + 5 * 86_400_000).toISOString().slice(0, 10);

  await page.goto('/');
  await setName(page, 'Alice');
  await page.getByRole('button', { name: 'Plan for later' }).click();
  await expect(page.getByText(/^Times in Europe\/Stockholm/u)).toBeVisible();
  await page.getByLabel('Date').fill(day);
  await page.getByLabel('From').fill('10:00');
  await page.getByLabel('To').fill('11:00');
  await page.getByRole('button', { name: 'Change time zone' }).click();
  await page.getByLabel('Time zone').fill('America/New_York');
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText(/^Times in America\/New York/u)).toBeVisible();
  await expectAccessible(page, 'plan form with a chosen zone');
  await page.getByRole('button', { name: 'Create link' }).click();
  await expect(page.getByRole('heading', { name: /^Planned: .*10:00–11:00/u })).toBeVisible();
  const url = await page.getByLabel('Invitation link', { exact: true }).inputValue();

  // The link carries an instant: 10:00 in New York, whatever the planner's device zone.
  const lookup = await page.request.get(`/api/conferences/${url.split('/').pop() ?? ''}`);
  const startsAt = new Date(((await lookup.json()) as { schedule: { startsAt: string } }).schedule.startsAt);
  const clock = (zone: string) =>
    startsAt.toLocaleTimeString('en-GB', { timeZone: zone, hour: '2-digit', minute: '2-digit' });
  expect(clock('America/New_York')).toBe('10:00');

  // Bob's device is in Tokyo and he chose nothing: the page shows Tokyo time.
  await bob.page.goto(url);
  await setName(bob.page, 'Bob');
  await expect(bob.page.getByRole('status')).toContainText(clock('Asia/Tokyo'));
  await expect(bob.page.getByText(/^Times in Asia\/Tokyo/u)).toBeVisible();
  await alice.context.close();
  await bob.context.close();
});
