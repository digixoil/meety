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

  it('converts local date and times to instants', () => {
    const period = localPeriod('2026-12-14', '10:00', '11:30');
    expect(period?.startsAt.toISOString()).toBe('2026-12-14T09:00:00.000Z');
    expect(period?.endsAt.toISOString()).toBe('2026-12-14T10:30:00.000Z');
  });

  it('reads an end at or before the start as the next day', () => {
    const period = localPeriod('2026-12-14', '23:00', '01:00');
    expect(period?.endsAt.toISOString()).toBe('2026-12-15T00:00:00.000Z');
    expect(localPeriod('2026-12-14', '10:00', '10:00')?.endsAt.toISOString()).toBe(
      '2026-12-15T09:00:00.000Z',
    );
  });

  it('measures a meeting across the spring change in real time', () => {
    // 29 March 2026: 02:00 local does not exist (clocks go to 03:00).
    const period = localPeriod('2026-03-29', '01:00', '04:00');
    expect(period && period.endsAt.getTime() - period.startsAt.getTime()).toBe(2 * 60 * 60_000);
  });

  it('moves a start in the spring gap forward, and takes the first one in the autumn overlap', () => {
    expect(localPeriod('2026-03-29', '02:30', '04:00')?.startsAt.toISOString()).toBe(
      '2026-03-29T01:30:00.000Z',
    );
    expect(localPeriod('2026-10-25', '02:30', '04:00')?.startsAt.toISOString()).toBe(
      '2026-10-25T00:30:00.000Z',
    );
  });

  it('refuses unreadable input', () => {
    expect(localPeriod('', '10:00', '11:00')).toBeNull();
    expect(localPeriod('2026-12-14', '10', '11:00')).toBeNull();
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
