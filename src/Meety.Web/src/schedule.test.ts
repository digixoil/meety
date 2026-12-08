import {
  defaultPlan,
  formatMoment,
  formatPeriod,
  localPeriod,
  nextBoundaryDelay,
  openingTime,
  overtimeRecheckMs,
  recheckDelay,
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

  it('refuses dates that do not exist instead of rolling them over', () => {
    for (const date of [
      '2027-02-29',
      '2026-02-30',
      '2026-04-31',
      '2026-13-01',
      '2026-00-10',
      '0099-01-01',
    ]) {
      expect(iso(date, '10:00', '11:00')).toEqual({ ok: false, problem: 'unreadable' });
    }
    expect((iso('2028-02-29', '10:00', '11:00') as string[])[0]).toBe('2028-02-29T09:00:00.000Z');
    // The intended rollover of an end after midnight still crosses months.
    expect((iso('2026-12-31', '23:00', '01:00') as string[])[1]).toBe('2027-01-01T00:00:00.000Z');
  });

  it('asks again after the next boundary, every few minutes in overtime, never after the end', () => {
    const times = {
      opensAt: '2026-12-14T08:45:00Z',
      startsAt: '2026-12-14T09:00:00Z',
      endsAt: '2026-12-14T10:00:00Z',
      running: true,
    };
    expect(recheckDelay({ ...times, now: '2026-12-14T08:44:00Z', state: 'notYetOpen' })).toBe(
      60_500,
    );
    expect(recheckDelay({ ...times, now: '2026-12-14T10:30:00Z', state: 'overtime' })).toBe(
      overtimeRecheckMs,
    );
    expect(recheckDelay({ ...times, now: '2026-12-14T10:30:00Z', state: 'ended' })).toBeNull();
  });

  describe("in a chosen zone, not the device's", () => {
    const inZone = (zone: string, date: string, from: string, to: string) => {
      const period = localPeriod(date, from, to, zone);
      return period.ok ? [period.startsAt.toISOString(), period.endsAt.toISOString()] : period;
    };

    it('converts wall times of another zone', () => {
      expect(inZone('America/New_York', '2026-12-14', '10:00', '11:00')).toEqual([
        '2026-12-14T15:00:00.000Z',
        '2026-12-14T16:00:00.000Z',
      ]);
      expect(inZone('Asia/Kolkata', '2026-12-14', '10:00', '10:30')).toEqual([
        '2026-12-14T04:30:00.000Z',
        '2026-12-14T05:00:00.000Z',
      ]);
      expect(inZone('UTC', '2026-12-14', '23:30', '00:30')).toEqual([
        '2026-12-14T23:30:00.000Z',
        '2026-12-15T00:30:00.000Z',
      ]);
    });

    it("refuses that zone's skipped and repeated times, not the device's", () => {
      // New York: 8 March 2026 02:00 → 03:00; 1 November 2026 01:00–02:00 twice.
      expect(inZone('America/New_York', '2026-03-08', '02:30', '04:00')).toEqual({
        ok: false,
        problem: 'skipped',
        time: '02:30',
      });
      expect(inZone('America/New_York', '2026-11-01', '01:30', '03:00')).toEqual({
        ok: false,
        problem: 'repeated',
        time: '01:30',
      });
      // The same wall times are ordinary in Stockholm on those days.
      expect((inZone('Europe/Stockholm', '2026-03-08', '02:30', '04:00') as string[])[0]).toBe(
        '2026-03-08T01:30:00.000Z',
      );
      // Southern hemisphere: Sydney goes back on 5 April 2026 (03:00 → 02:00).
      expect(inZone('Australia/Sydney', '2026-04-05', '02:30', '04:00')).toMatchObject({
        problem: 'repeated',
      });
    });

    it('starts the form at the next full hour of that zone', () => {
      const now = new Date('2026-12-14T23:20:00Z');
      expect(defaultPlan(now, 'America/New_York')).toEqual({
        date: '2026-12-14',
        from: '19:00',
        to: '20:00',
      });
      expect(defaultPlan(now, 'Asia/Tokyo')).toEqual({
        date: '2026-12-15',
        from: '09:00',
        to: '10:00',
      });
    });

    it('shows instants in that zone', () => {
      const startsAt = new Date('2026-12-14T15:00:00Z');
      const endsAt = new Date('2026-12-14T16:00:00Z');
      expect(formatPeriod(startsAt, endsAt, 'en-GB', 'America/New_York')).toBe(
        'Mon 14 Dec, 10:00–11:00',
      );
      expect(formatPeriod(startsAt, endsAt, 'en-GB', 'Asia/Tokyo')).toBe('Tue 15 Dec, 00:00–01:00');
      // Same day in Tokyo as the reference only when Tokyo's dates agree.
      expect(formatMoment(new Date('2026-12-14T14:30:00Z'), startsAt, 'en-GB', 'Asia/Tokyo')).toBe(
        'Mon 14 Dec, 23:30',
      );
    });
  });
});
