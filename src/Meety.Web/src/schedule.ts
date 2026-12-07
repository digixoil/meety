/** Local-time helpers for scheduled meetings. The server works in UTC instants only; the browser
 * converts the visitor's local date and times and shows instants back in local time. */

export type Opening = 'start' | 'early15' | 'early60' | 'anytime';

export const openingChoices: { value: Opening; label: string }[] = [
  { value: 'early15', label: '15 minutes early' },
  { value: 'start', label: 'At the start' },
  { value: 'early60', label: '1 hour early' },
  { value: 'anytime', label: 'Any time before' },
];

/** Start and end from a local date ("2026-12-14") and local times ("10:00"). An end at or before
 * the start means the next day (23:00–01:00). A local time that does not exist (the hour skipped
 * when clocks go forward) or exists twice (when they go back) is resolved the way Date does:
 * forward in the gap, the first occurrence in the overlap. Null for unreadable input. */
export function localPeriod(
  date: string,
  from: string,
  to: string,
): { startsAt: Date; endsAt: Date } | null {
  const day = /^(\d{4})-(\d{2})-(\d{2})$/.exec(date);
  const start = /^(\d{2}):(\d{2})$/.exec(from);
  const end = /^(\d{2}):(\d{2})$/.exec(to);
  if (!day || !start || !end) return null;
  const [year, month, dayOfMonth] = [Number(day[1]), Number(day[2]) - 1, Number(day[3])];
  const startsAt = new Date(year, month, dayOfMonth, Number(start[1]), Number(start[2]));
  let endsAt = new Date(year, month, dayOfMonth, Number(end[1]), Number(end[2]));
  if (endsAt <= startsAt) {
    endsAt = new Date(year, month, dayOfMonth + 1, Number(end[1]), Number(end[2]));
  }
  if (Number.isNaN(startsAt.getTime()) || Number.isNaN(endsAt.getTime())) return null;
  return { startsAt, endsAt };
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

/** Today's date and the next full hour in local time, for the form's first values. */
export function defaultPlan(now: Date = new Date()): { date: string; from: string; to: string } {
  const start = new Date(now);
  start.setMinutes(0, 0, 0);
  start.setHours(start.getHours() + 1);
  const end = new Date(start.getTime() + 60 * 60_000);
  return { date: localDate(start), from: localTime(start), to: localTime(end) };
}

export function localDate(value: Date): string {
  return `${value.getFullYear()}-${pad(value.getMonth() + 1)}-${pad(value.getDate())}`;
}

function localTime(value: Date): string {
  return `${pad(value.getHours())}:${pad(value.getMinutes())}`;
}

function pad(value: number): string {
  return String(value).padStart(2, '0');
}

/** The browser's time zone name (for example Europe/Stockholm), or an empty string. */
export function timeZoneName(): string {
  try {
    return Intl.DateTimeFormat().resolvedOptions().timeZone ?? '';
  } catch {
    return '';
  }
}

const dayFormat: Intl.DateTimeFormatOptions = { weekday: 'short', day: 'numeric', month: 'short' };
const timeFormat: Intl.DateTimeFormatOptions = { hour: '2-digit', minute: '2-digit' };

/** "Mon 14 Dec, 10:00–11:00"; across midnight both days are named. */
export function formatPeriod(startsAt: Date, endsAt: Date, locale?: string): string {
  const startDay = startsAt.toLocaleDateString(locale, dayFormat);
  const endDay = endsAt.toLocaleDateString(locale, dayFormat);
  const startTime = startsAt.toLocaleTimeString(locale, timeFormat);
  const endTime = endsAt.toLocaleTimeString(locale, timeFormat);
  return startDay === endDay
    ? `${startDay}, ${startTime}–${endTime}`
    : `${startDay}, ${startTime} – ${endDay}, ${endTime}`;
}

/** "10:00" on the same day as <paramref name="reference"/>, otherwise "Mon 14 Dec, 10:00". */
export function formatMoment(value: Date, reference: Date, locale?: string): string {
  const time = value.toLocaleTimeString(locale, timeFormat);
  return value.toDateString() === reference.toDateString()
    ? time
    : `${value.toLocaleDateString(locale, dayFormat)}, ${time}`;
}

/** Longest single wait before asking the server again (browser timers overflow at 24.8 days). */
export const maxRecheckMs = 6 * 60 * 60_000;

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
