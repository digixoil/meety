import type { ScheduleInfo } from './api';
import { currentTimeZone } from './timeZone';

/** Local-time helpers for scheduled meetings. The server works in UTC instants only; the browser
 * converts the visitor's local date and times and shows instants back in local time. "Local" is
 * the visitor's time zone (timeZone.ts): the device's unless they chose another. */

export type Opening = 'start' | 'early15' | 'early60' | 'anytime';

export const openingChoices: { value: Opening; label: string }[] = [
  { value: 'start', label: 'At the start' },
  { value: 'early15', label: '15 min early' },
  { value: 'early60', label: '1 hour early' },
  { value: 'anytime', label: 'Any time' },
];

export type LocalPeriod =
  | { ok: true; startsAt: Date; endsAt: Date }
  | { ok: false; problem: 'unreadable' }
  /** The time does not exist that day (clocks go forward) or exists twice (clocks go back). */
  | { ok: false; problem: 'skipped' | 'repeated'; time: string };

/** Start and end from a local date ("2026-12-14") and local times ("10:00") in a time zone. An
 * end at or before the start means the next day (23:00–01:00). A local time that does not exist on
 * its day (the hour skipped when clocks go forward) or exists twice (when they go back) is refused
 * rather than guessed, so a meeting is never planned at a time the visitor did not mean. */
export function localPeriod(
  date: string,
  from: string,
  to: string,
  zone: string = currentTimeZone(),
): LocalPeriod {
  const day = /^(\d{4})-(\d{2})-(\d{2})$/.exec(date);
  const start = /^(\d{2}):(\d{2})$/.exec(from);
  const end = /^(\d{2}):(\d{2})$/.exec(to);
  if (!day || !start || !end) return { ok: false, problem: 'unreadable' };
  const [year, month, dayOfMonth] = [Number(day[1]), Number(day[2]) - 1, Number(day[3])];
  const [startHour, startMinute] = [Number(start[1]), Number(start[2])];
  const [endHour, endMinute] = [Number(end[1]), Number(end[2])];
  if (startHour > 23 || endHour > 23 || startMinute > 59 || endMinute > 59) {
    return { ok: false, problem: 'unreadable' };
  }
  // Date.UTC rolls a day that does not exist (30 February) into the next month and reads years
  // 0–99 as 1900–1999: a date that does not come back unchanged is not a real date.
  const calendar = new Date(Date.UTC(year, month, dayOfMonth));
  if (
    calendar.getUTCFullYear() !== year ||
    calendar.getUTCMonth() !== month ||
    calendar.getUTCDate() !== dayOfMonth
  ) {
    return { ok: false, problem: 'unreadable' };
  }
  const endDay =
    endHour * 60 + endMinute <= startHour * 60 + startMinute ? dayOfMonth + 1 : dayOfMonth;
  const startsAt = wallTime(Date.UTC(year, month, dayOfMonth, startHour, startMinute), zone);
  const endsAt = wallTime(Date.UTC(year, month, endDay, endHour, endMinute), zone);
  if (!startsAt || !endsAt) return { ok: false, problem: 'unreadable' };
  if (startsAt.problem) return { ok: false, problem: startsAt.problem, time: from };
  if (endsAt.problem) return { ok: false, problem: endsAt.problem, time: to };
  return { ok: true, startsAt: startsAt.at, endsAt: endsAt.at };
}

/** A wall clock reading as numbers, comparable across zones. */
type Wall = { year: number; month: number; day: number; hour: number; minute: number };

const wallFormats = new Map<string, Intl.DateTimeFormat>();

/** What a clock in the zone shows at the instant (to the minute). */
function wallIn(instant: number, zone: string): Wall {
  let format = wallFormats.get(zone);
  if (!format) {
    format = new Intl.DateTimeFormat('en-US', {
      timeZone: zone,
      hourCycle: 'h23',
      year: 'numeric',
      month: 'numeric',
      day: 'numeric',
      hour: 'numeric',
      minute: 'numeric',
    });
    wallFormats.set(zone, format);
  }
  const parts = Object.fromEntries(
    format.formatToParts(instant).map((part) => [part.type, Number(part.value)]),
  );
  return {
    year: parts.year ?? 0,
    month: parts.month ?? 0,
    day: parts.day ?? 0,
    hour: (parts.hour ?? 0) % 24,
    minute: parts.minute ?? 0,
  };
}

/** A wall reading written as if it were UTC: lets wall times be added and compared as numbers. */
function wallAsUtc(wall: Wall): number {
  return Date.UTC(wall.year, wall.month - 1, wall.day, wall.hour, wall.minute);
}

/** The zone's offset from UTC at the instant, in milliseconds. */
function offsetAt(instant: number, zone: string): number {
  return wallAsUtc(wallIn(instant, zone)) - Math.floor(instant / 60_000) * 60_000;
}

/** The instant a wall time (written as UTC) happens in the zone, and whether that wall time is
 * skipped or repeated there. Every offset in use around that day is tried: no match means
 * skipped, two mean repeated. Null when the zone cannot be read. */
function wallTime(
  wall: number,
  zone: string,
): { at: Date; problem?: 'skipped' | 'repeated' } | null {
  try {
    const matches = new Set<number>();
    for (const probe of [wall - 86_400_000, wall, wall + 86_400_000]) {
      const instant = wall - offsetAt(probe, zone);
      if (wallAsUtc(wallIn(instant, zone)) === wall) matches.add(instant);
    }
    const [first] = [...matches].sort((a, b) => a - b);
    if (first === undefined) {
      return { at: new Date(wall - offsetAt(wall, zone)), problem: 'skipped' };
    }
    return matches.size > 1
      ? { at: new Date(first), problem: 'repeated' }
      : { at: new Date(first) };
  } catch {
    return null;
  }
}

/** The opening for a choice; "any time before" opens now (the server never opens in the past). */
export function openingTime(choice: Opening, startsAt: Date, now: Date = new Date()): Date {
  switch (choice) {
    case 'start':
      return startsAt;
    case 'early15':
      return new Date(startsAt.getTime() - 15 * 60_000);
    case 'early60':
      return new Date(startsAt.getTime() - 60 * 60_000);
    case 'anytime':
      return now < startsAt ? now : startsAt;
  }
}

/** Today's date and the next full hour in the zone, for the form's first values. */
export function defaultPlan(
  now: Date = new Date(),
  zone: string = currentTimeZone(),
): { date: string; from: string; to: string } {
  const wall = wallIn(now.getTime(), zone);
  const start = new Date(Date.UTC(wall.year, wall.month - 1, wall.day, wall.hour + 1, 0));
  const end = new Date(start.getTime() + 60 * 60_000);
  return { date: utcDate(start), from: utcTime(start), to: utcTime(end) };
}

function utcDate(value: Date): string {
  return `${value.getUTCFullYear()}-${pad(value.getUTCMonth() + 1)}-${pad(value.getUTCDate())}`;
}

function utcTime(value: Date): string {
  return `${pad(value.getUTCHours())}:${pad(value.getUTCMinutes())}`;
}

function pad(value: number): string {
  return String(value).padStart(2, '0');
}

const dayFormat: Intl.DateTimeFormatOptions = { weekday: 'short', day: 'numeric', month: 'short' };
const timeFormat: Intl.DateTimeFormatOptions = { hour: '2-digit', minute: '2-digit' };

/** "Mon 14 Dec, 10:00–11:00" in the zone; across midnight both days are named. */
export function formatPeriod(
  startsAt: Date,
  endsAt: Date,
  locale?: string,
  zone: string = currentTimeZone(),
): string {
  const startDay = startsAt.toLocaleDateString(locale, { ...dayFormat, timeZone: zone });
  const endDay = endsAt.toLocaleDateString(locale, { ...dayFormat, timeZone: zone });
  const startTime = startsAt.toLocaleTimeString(locale, { ...timeFormat, timeZone: zone });
  const endTime = endsAt.toLocaleTimeString(locale, { ...timeFormat, timeZone: zone });
  return startDay === endDay
    ? `${startDay}, ${startTime}–${endTime}`
    : `${startDay}, ${startTime} – ${endDay}, ${endTime}`;
}

/** "10:00" on the same day (in the zone) as the reference, otherwise "Mon 14 Dec, 10:00". */
export function formatMoment(
  value: Date,
  reference: Date,
  locale?: string,
  zone: string = currentTimeZone(),
): string {
  const time = value.toLocaleTimeString(locale, { ...timeFormat, timeZone: zone });
  const day = (date: Date) => date.toLocaleDateString('en-CA', { timeZone: zone });
  return day(value) === day(reference)
    ? time
    : `${value.toLocaleDateString(locale, { ...dayFormat, timeZone: zone })}, ${time}`;
}

/** Longest single wait before asking the server again (browser timers overflow at 24.8 days). */
export const maxRecheckMs = 6 * 60 * 60_000;

/** How often a meeting running past its planned end is asked about again while its page is open:
 * it ends when the last participant leaves, which no boundary announces. */
export const overtimeRecheckMs = 5 * 60_000;

/** Milliseconds from the server's "now" to the next of the three boundaries, or null when all have
 * passed. Measured from the server's clock, so the visitor's clock does not matter. */
export function nextBoundaryDelay(schedule: {
  opensAt: string;
  startsAt: string;
  endsAt: string;
  now: string;
}): number | null {
  const now = Date.parse(schedule.now);
  const next = [schedule.opensAt, schedule.startsAt, schedule.endsAt]
    .map((value) => Date.parse(value))
    .filter((value) => value > now)
    .sort((a, b) => a - b)[0];
  return next === undefined ? null : next - now;
}

/** When to ask the server again about a shown schedule: just after its next boundary (capped), every
 * overtimeRecheckMs while it runs past its end, and never once it has ended. */
export function recheckDelay(schedule: ScheduleInfo): number | null {
  if (schedule.state === 'ended') return null;
  const delay = nextBoundaryDelay(schedule);
  if (delay !== null) return Math.min(delay + 500, maxRecheckMs);
  return schedule.state === 'overtime' ? overtimeRecheckMs : null;
}
