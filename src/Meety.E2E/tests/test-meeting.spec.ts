import { expect, test, type Page } from '@playwright/test';
import { enterMeeting, joinFromLink, newVisitor } from './helpers';

// The test meeting of ci/e2e.sh: a fixed key set for the run (Meety:TestMeeting:Key).
const key = process.env.MEETY_E2E_TEST_MEETING_KEY ?? '';
const departureTimeout = Number(process.env.MEETY_E2E_DEPARTURE_TIMEOUT ?? 0);
const people = (page: Page) => page.getByRole('list', { name: 'Participants' }).getByRole('listitem');

test('Test meeting: the fixed link is marked, and works again after the meeting has ended', async ({ browser }) => {
  test.skip(!key || departureTimeout <= 0, 'needs the test meeting key and short room timeouts of ci/e2e.sh');
  test.setTimeout((departureTimeout + 90) * 1000);
  const alice = await newVisitor(browser);
  const bob = await newVisitor(browser);

  // Nobody started it: the link opens the pre-join screen, marked as the test meeting.
  await joinFromLink(alice.page, `/conference/${key}`, 'Alice');
  await expect(alice.page.getByRole('note')).toHaveText('Test meeting: this link stays valid.');
  await enterMeeting(alice.page);
  await expect(alice.page.getByRole('note')).toHaveText('Test meeting');

  await joinFromLink(bob.page, `/conference/${key}`, 'Bob');
  await enterMeeting(bob.page);
  await expect(people(alice.page)).toHaveCount(2);

  // Everyone leaves; LiveKit closes the room after the departure timeout.
  await alice.page.getByRole('button', { name: 'Leave' }).click();
  await bob.page.getByRole('button', { name: 'Leave' }).click();
  await expect(bob.page.getByRole('heading', { name: 'You left the meeting' })).toBeVisible();
  await bob.page.waitForTimeout((departureTimeout + 10) * 1000);

  // The same link starts the meeting again, and both meet there.
  for (const visitor of [alice, bob]) {
    await visitor.page.goto(`/conference/${key}`);
    await expect(visitor.page.getByRole('heading', { name: 'Ready to join?' })).toBeVisible();
    await enterMeeting(visitor.page);
  }
  for (const visitor of [alice, bob]) {
    await expect(people(visitor.page)).toHaveCount(2);
  }
  await alice.context.close();
  await bob.context.close();
});

test('Test meeting: a different key is not a meeting', async ({ browser }) => {
  test.skip(!key, 'needs the test meeting key of ci/e2e.sh');
  const { context, page } = await newVisitor(browser);
  // Same length and form, last data character changed.
  const other = key.slice(0, 20) + (key[20] === 'A' ? 'B' : 'A') + key[21];
  expect((await page.request.get(`/api/conferences/${other}`)).status()).toBe(404);
  await context.close();
});
