import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expectNoMediaAccess, json, mockApi, problem, watchMediaDevices } from '../test-utils';
import { FakeSession } from '../meeting/fakeSession';
import type { ScheduleInfo } from '../api';
import { ConferencePage } from './ConferencePage';

const key = 'ARAREhMUFRYXGBkaGxwdHh9rH7AQax-3GGsfxShC0yX24BZTw0ok61rUG25K-7JLqrqHBe3Zx4UcrTS8mA';
const url = `https://meet.example.test/conference/${key}`;
const times = {
  opensAt: '2026-12-14T08:45:00Z',
  startsAt: '2026-12-14T09:00:00Z',
  endsAt: '2026-12-14T10:00:00Z',
};

function schedule(change: Partial<ScheduleInfo>): ScheduleInfo {
  return { ...times, now: '2026-12-14T08:00:00Z', state: 'notYetOpen', running: false, ...change };
}

const conference = (change: Partial<ScheduleInfo>) => () =>
  json({ key, url, schedule: schedule(change) });

const joinInfo = () =>
  json({
    serverUrl: 'wss://rtc.example.test',
    accessToken: 't',
    participantId: 'p',
    displayName: 'Alice',
  });

const lookups = (calls: { method: string; path: string }[]) =>
  calls.filter((call) => call.method === 'GET' && call.path === `/api/conferences/${key}`).length;

/** The visitor comes back to the page `awayMs` later: the clock jumped, no timer fired. The page
 * listens for the return in an effect, which a busy machine may run only after the text a test
 * waited for; until a lookup follows, the visitor comes back again (as a visitor could). */
async function returnToPage(calls: { method: string; path: string }[], awayMs: number) {
  const before = lookups(calls);
  for (let attempt = 0; attempt < 40; attempt += 1) {
    const clock = vi.spyOn(performance, 'now').mockReturnValue(performance.now() + awayMs);
    act(() => {
      document.dispatchEvent(new Event('visibilitychange'));
    });
    clock.mockRestore();
    if (lookups(calls) > before) return;
    await new Promise((resolve) => setTimeout(resolve, 25));
  }
}

describe('ConferencePage with a scheduled meeting', () => {
  it('before the opening: shows when it opens, Join disabled, no device touched', async () => {
    const media = watchMediaDevices();
    mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      [`GET /api/conferences/${key}`]: conference({}),
    });

    render(<ConferencePage conferenceKey={key} />);

    expect(await screen.findByRole('heading', { name: 'Not open yet' })).toBeInTheDocument();
    expect(screen.getByRole('status')).toHaveTextContent('It can be opened from');
    expect(screen.getByRole('button', { name: 'Join meeting' })).toBeDisabled();
    expectNoMediaAccess(media);
  });

  it('early: says so and allows joining; the link note fits a scheduled meeting', async () => {
    mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      [`GET /api/conferences/${key}`]: conference({ state: 'early', now: '2026-12-14T08:50:00Z' }),
    });

    render(<ConferencePage conferenceKey={key} />);

    expect(await screen.findByRole('heading', { name: 'Ready to join?' })).toBeInTheDocument();
    expect(screen.getByRole('status')).toHaveTextContent('You are early');
    expect(screen.getByRole('button', { name: 'Join meeting' })).toBeEnabled();
    expect(screen.getByText('Anyone with this link can join.')).toBeInTheDocument();
  });

  it('after the end while running: allows joining with a note', async () => {
    mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      [`GET /api/conferences/${key}`]: conference({
        state: 'overtime',
        running: true,
        now: '2026-12-14T10:20:00Z',
      }),
    });

    render(<ConferencePage conferenceKey={key} />);

    expect(await screen.findByRole('status')).toHaveTextContent('The planned time has ended');
    expect(screen.getByRole('button', { name: 'Join meeting' })).toBeEnabled();
  });

  it('after the end and not running: explains that it can no longer be started', async () => {
    mockApi({
      'GET /api/identity': () => json({ displayName: null }),
      [`GET /api/conferences/${key}`]: conference({ state: 'ended', now: '2026-12-14T11:00:00Z' }),
    });

    render(<ConferencePage conferenceKey={key} />);

    expect(
      await screen.findByRole('heading', { name: 'This meeting has ended' }),
    ).toBeInTheDocument();
    expect(screen.getByText(/can no longer be started/u)).toBeInTheDocument();
    expect(screen.queryByLabelText('Your name')).not.toBeInTheDocument();
  });

  it('asks again once when the opening passes, without polling', async () => {
    let round = 0;
    const { calls } = mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      [`GET /api/conferences/${key}`]: () => {
        round += 1;
        return round === 1
          ? json({ key, url, schedule: schedule({ now: '2026-12-14T08:44:59.900Z' }) })
          : json({ key, url, schedule: schedule({ state: 'early', now: '2026-12-14T08:45:01Z' }) });
      },
    });

    render(<ConferencePage conferenceKey={key} />);
    expect(await screen.findByRole('heading', { name: 'Not open yet' })).toBeInTheDocument();

    expect(
      await screen.findByRole('heading', { name: 'Ready to join?' }, { timeout: 3000 }),
    ).toBeInTheDocument();
    expect(lookups(calls)).toBe(2);
  });

  it('asks again on return to a hidden page only when a boundary may have passed', async () => {
    const { calls } = mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      [`GET /api/conferences/${key}`]: conference({}),
    });
    render(<ConferencePage conferenceKey={key} />);
    await screen.findByRole('heading', { name: 'Not open yet' });

    act(() => {
      document.dispatchEvent(new Event('visibilitychange'));
    });
    expect(lookups(calls)).toBe(1); // nothing can have changed yet

    // The laptop slept past the opening (45 minutes away): the clock jumps, the timer has not fired.
    await returnToPage(calls, 2 * 60 * 60_000);
    expect(lookups(calls)).toBe(2);
  });

  it('in overtime, asks again on return to the page once a few minutes have passed', async () => {
    let round = 0;
    const { calls } = mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      [`GET /api/conferences/${key}`]: () => {
        round += 1;
        return round === 1
          ? json({
              key,
              url,
              schedule: schedule({ state: 'overtime', running: true, now: '2026-12-14T10:30:00Z' }),
            })
          : json({ key, url, schedule: schedule({ state: 'ended', now: '2026-12-14T10:40:00Z' }) });
      },
    });
    render(<ConferencePage conferenceKey={key} />);
    await screen.findByText('The planned time has ended. You can still join.');

    await returnToPage(calls, 10 * 60_000);

    expect(
      await screen.findByRole('heading', { name: 'This meeting has ended' }),
    ).toBeInTheDocument();
    expect(lookups(calls)).toBe(2);
  });

  it('a join refused as not open shows the state from the answer without another lookup', async () => {
    const { calls } = mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      [`GET /api/conferences/${key}`]: conference({ state: 'early', now: '2026-12-14T08:50:00Z' }),
      [`POST /api/conferences/${key}/join`]: () =>
        json(
          {
            status: 409,
            type: 'urn:meety:meeting-ended',
            title: 'Meeting ended',
            schedule: schedule({ state: 'ended', now: '2026-12-14T10:00:01Z' }),
          },
          409,
        ),
    });

    render(<ConferencePage conferenceKey={key} />);
    await userEvent.click(await screen.findByRole('button', { name: 'Join meeting' }));

    expect(
      await screen.findByRole('heading', { name: 'This meeting has ended' }),
    ).toBeInTheDocument();
    expect(lookups(calls)).toBe(1);
  });

  it('when its room closes during the meeting, asks again instead of assuming the end', async () => {
    const session = new FakeSession();
    const { calls } = mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      [`GET /api/conferences/${key}`]: conference({ state: 'open', now: '2026-12-14T09:10:00Z' }),
      [`POST /api/conferences/${key}/join`]: joinInfo,
    });

    render(<ConferencePage conferenceKey={key} createSession={() => session} />);
    await userEvent.click(await screen.findByRole('button', { name: 'Join meeting' }));
    act(() => session.emit({ status: 'disconnected', endReason: 'ended' }));
    await userEvent.click(await screen.findByRole('button', { name: 'OK' }));

    expect(await screen.findByRole('heading', { name: 'Ready to join?' })).toBeInTheDocument();
    expect(lookups(calls)).toBe(2);
  });

  it('a late lookup answer cannot end an established meeting; returning asks again', async () => {
    let round = 0;
    let answerLate: (response: Response) => void = () => undefined;
    const { calls } = mockApi({
      'GET /api/identity': () => json({ displayName: 'Alice' }),
      [`GET /api/conferences/${key}`]: () => {
        round += 1;
        if (round === 2) return new Promise<Response>((resolve) => (answerLate = resolve));
        return json({
          key,
          url,
          schedule: schedule({
            state: round === 1 ? 'early' : 'overtime',
            now: '2026-12-14T08:50:00Z',
          }),
        });
      },
      [`POST /api/conferences/${key}/join`]: joinInfo,
    });
    render(<ConferencePage conferenceKey={key} createSession={() => new FakeSession()} />);
    await screen.findByRole('heading', { name: 'Ready to join?' });

    // A check starts (the page became visible after a long sleep), then the visitor joins.
    await returnToPage(calls, 2 * 60 * 60_000);
    expect(lookups(calls)).toBe(2);
    await userEvent.click(screen.getByRole('button', { name: 'Join meeting' }));
    expect(await screen.findByRole('toolbar', { name: 'Meeting controls' })).toBeInTheDocument();

    // The check fails late: the meeting stays.
    await act(async () => {
      answerLate(problem(503, 'urn:meety:media-unavailable'));
      await Promise.resolve();
    });
    expect(screen.getByRole('toolbar', { name: 'Meeting controls' })).toBeInTheDocument();
    expect(
      screen.queryByRole('heading', { name: 'Meeting not reachable right now' }),
    ).not.toBeInTheDocument();

    // Back on the pre-join screen, the state is asked again instead of trusting the old one.
    await userEvent.click(screen.getByRole('button', { name: 'Leave' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Rejoin' }));
    await waitFor(() => expect(lookups(calls)).toBe(3));
    expect(await screen.findByRole('status')).toHaveTextContent('The planned time has ended');
  });

  it("shows the planned time in the visitor's chosen zone", async () => {
    vi.stubEnv('TZ', 'Europe/Stockholm');
    localStorage.setItem('meety.timeZone', 'America/New_York');
    try {
      mockApi({
        'GET /api/identity': () => json({ displayName: 'Alice' }),
        [`GET /api/conferences/${key}`]: conference({}),
      });
      render(<ConferencePage conferenceKey={key} />);

      const note = await screen.findByText(/^Planned for/u);
      expect(note.textContent).toMatch(/04:00/u);
      expect(note.textContent).toMatch(/03:45/u);
      expect(screen.getByText(/^Times in America\/New York/u)).toBeInTheDocument();
    } finally {
      localStorage.clear();
      vi.unstubAllEnvs();
    }
  });
});
