/** Local-time helpers for scheduled meetings. The server works in UTC instants only; the browser
 * converts the visitor's local date and times and shows instants back in local time. */

export type Opening = 'start' | 'early15' | 'early60' | 'anytime';

export const openingChoices: { value: Opening; label: string }[] = [
  { value: 'early15', label: '15 minutes early' },
  { value: 'start', label: 'At the start' },
  { value: 'early60', label: '1 hour early' },
  { value: 'anytime', label: 'Any time before' },
];

export type LocalPeriod =
  | { ok: true; startsAt: Date; endsAt: Date }
  | { ok: false; problem: 'unreadable' }
  /** The time does not exist that day (clocks go forward) or exists twice (clocks go back). */
  | { ok: false; problem: 'skipped' | 'repeated'; time: string };

/** Start and end from a local date ("2026-12-14") and local times ("10:00"). An end at or before
 * the start means the next day (23:00–01:00). A local time that does not exist on its day (the
 * hour skipped when clocks go forward) or exists twice (when they go back) is refused rather than
 * guessed, so a meeting is never planned at a time the visitor did not mean. */
export function localPeriod(date: string, from: string, to: string): LocalPeriod {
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
  const endDay =
    endHour * 60 + endMinute <= startHour * 60 + startMinute ? dayOfMonth + 1 : dayOfMonth;
  const startsAt = wallTime(year, month, dayOfMonth, startHour, startMinute);
  const endsAt = wallTime(year, month, endDay, endHour, endMinute);
  if (startsAt.problem) return { ok: false, problem: startsAt.problem, time: from };
  if (endsAt.problem) return { ok: false, problem: endsAt.problem, time: to };
  if (Number.isNaN(startsAt.at.getTime()) || Number.isNaN(endsAt.at.getTime())) {
    return { ok: false, problem: 'unreadable' };
  }
  return { ok: true, startsAt: startsAt.at, endsAt: endsAt.at };
}

/** The instant of a local wall time, and whether that wall time is skipped or repeated that day. */
function wallTime(
  year: number,
  month: number,
  day: number,
  hour: number,
  minute: number,
): { at: Date; problem?: 'skipped' | 'repeated' } {
  const at = new Date(year, month, day, hour, minute);
  // Date moves a skipped time forward: the clock then shows something else.
  if (at.getHours() !== hour || at.getMinutes() !== minute) return { at, problem: 'skipped' };
  // Repeated: another nearby UTC offset gives a second instant with the same clock time.
  const offset = at.getTimezoneOffset();
  for (const near of [at.getTime() - 86_400_000, at.getTime() + 86_400_000]) {
    const otherOffset = new Date(near).getTimezoneOffset();
    if (otherOffset === offset) continue;
    const other = new Date(at.getTime() + (otherOffset - offset) * 60_000);
    if (
      other.getTimezoneOffset() === otherOffset &&
      other.getHours() === hour &&
      other.getMinutes() === minute
    ) {
      return { at, problem: 'repeated' };
    }
  }
  return { at };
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
