import {
  formatMoment,
  formatPeriod,
  localPeriod,
  nextBoundaryDelay,
  openingTime,
} from './schedule';

describe('schedule helpers', () => {
  beforeAll(() => {
    vi.stubEnv('TZ', 'Europe/Stockholm');
  });
  afterAll(() => {
    vi.unstubAllEnvs();
  });

  /** The period's instants, or the refusal. */
  const iso = (date: string, from: string, to: string) => {
    const period = localPeriod(date, from, to);
    return period.ok ? [period.startsAt.toISOString(), period.endsAt.toISOString()] : period;
  };

  it('converts local date and times to instants', () => {
    expect(iso('2026-12-14', '10:00', '11:30')).toEqual([
      '2026-12-14T09:00:00.000Z',
      '2026-12-14T10:30:00.000Z',
    ]);
  });

  it('reads an end at or before the start as the next day', () => {
    expect((iso('2026-12-14', '23:00', '01:00') as string[])[1]).toBe('2026-12-15T00:00:00.000Z');
    expect((iso('2026-12-14', '10:00', '10:00') as string[])[1]).toBe('2026-12-15T09:00:00.000Z');
  });

  it('measures a meeting across the spring change in real time', () => {
    // 29 March 2026: 02:00 local does not exist (clocks go to 03:00).
    expect(iso('2026-03-29', '01:00', '04:00')).toEqual([
      '2026-03-29T00:00:00.000Z',
      '2026-03-29T02:00:00.000Z',
    ]);
  });

  it('refuses a time skipped in spring instead of moving it', () => {
    expect(iso('2026-03-29', '02:30', '04:00')).toEqual({
      ok: false,
      problem: 'skipped',
      time: '02:30',
    });
    expect(iso('2026-03-29', '01:00', '02:00')).toEqual({
      ok: false,
      problem: 'skipped',
      time: '02:00',
    });
    // The end on the next day is checked on that day.
    expect(iso('2026-03-28', '23:00', '02:15')).toMatchObject({ problem: 'skipped' });
  });

  it('refuses a time repeated in autumn instead of guessing which one', () => {
    // 25 October 2026: 02:00–02:59 local happen twice (clocks go back from 03:00 to 02:00).
    expect(iso('2026-10-25', '02:30', '04:00')).toEqual({
      ok: false,
      problem: 'repeated',
      time: '02:30',
    });
    expect(iso('2026-10-25', '01:00', '02:00')).toMatchObject({
      problem: 'repeated',
      time: '02:00',
    });
    // Just outside the repeated hour, and the same clock times on other days, are fine.
    expect(iso('2026-10-25', '01:59', '03:00')).toEqual([
      '2026-10-24T23:59:00.000Z',
      '2026-10-25T02:00:00.000Z',
    ]);
    expect(iso('2026-10-24', '02:30', '03:00')).toHaveLength(2);
    expect(iso('2026-03-30', '02:30', '03:00')).toHaveLength(2);
  });

  it('refuses unreadable input', () => {
    expect(iso('', '10:00', '11:00')).toEqual({ ok: false, problem: 'unreadable' });
    expect(iso('2026-12-14', '10', '11:00')).toEqual({ ok: false, problem: 'unreadable' });
    expect(iso('2026-12-14', '24:00', '11:00')).toEqual({ ok: false, problem: 'unreadable' });
  });

  it('computes openings, never after the start', () => {
    const start = new Date('2026-12-14T09:00:00Z');
    expect(openingTime('start', start).toISOString()).toBe('2026-12-14T09:00:00.000Z');
    expect(openingTime('early15', start).toISOString()).toBe('2026-12-14T08:45:00.000Z');
    expect(openingTime('early60', start).toISOString()).toBe('2026-12-14T08:00:00.000Z');
    const now = new Date('2026-12-07T12:00:00Z');
    expect(openingTime('anytime', start, now)).toEqual(now);
    expect(openingTime('anytime', start, new Date('2026-12-15T00:00:00Z'))).toEqual(start);
  });

  it('formats periods in local time, naming both days across midnight', () => {
    expect(
      formatPeriod(new Date('2026-12-14T09:00:00Z'), new Date('2026-12-14T10:00:00Z'), 'en-GB'),
    ).toBe('Mon 14 Dec, 10:00–11:00');
    expect(
      formatPeriod(new Date('2026-12-14T22:00:00Z'), new Date('2026-12-15T00:00:00Z'), 'en-GB'),
    ).toBe('Mon 14 Dec, 23:00 – Tue 15 Dec, 01:00');
    expect(
      formatMoment(new Date('2026-12-14T08:45:00Z'), new Date('2026-12-14T08:00:00Z'), 'en-GB'),
    ).toBe('09:45');
    expect(
      formatMoment(new Date('2026-12-14T08:45:00Z'), new Date('2026-12-10T08:00:00Z'), 'en-GB'),
    ).toBe('Mon 14 Dec, 09:45');
  });

  it('measures the next boundary from the server clock', () => {
    const times = {
      opensAt: '2026-12-14T08:45:00Z',
      startsAt: '2026-12-14T09:00:00Z',
      endsAt: '2026-12-14T10:00:00Z',
    };
    expect(nextBoundaryDelay({ ...times, now: '2026-12-14T08:44:00Z' })).toBe(60_000);
    expect(nextBoundaryDelay({ ...times, now: '2026-12-14T08:45:00Z' })).toBe(15 * 60_000);
    expect(nextBoundaryDelay({ ...times, now: '2026-12-14T09:59:59Z' })).toBe(1_000);
    expect(nextBoundaryDelay({ ...times, now: '2026-12-14T10:00:00Z' })).toBeNull();
  });
});
