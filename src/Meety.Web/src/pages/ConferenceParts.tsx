import type { ReactNode } from 'react';
import type { ScheduleInfo } from '../api';
import { PageHeading } from '../components/PageHeading';
import { TimeZoneLine } from '../components/TimeZoneLine';
import { formatMoment, formatPeriod } from '../schedule';
import { useTimeZone } from '../timeZone';

// What the conference page shows in each state. No state of its own beyond the visitor's time
// zone: the page (ConferencePage) decides which part to show.

/** The meeting could not be checked (server or network); reloading asks again. */
export function NotReachable({ message }: { message: string }) {
  return (
    <section className="stack" aria-labelledby="temporary-title">
      <div id="temporary-title">
        <PageHeading>Meeting not reachable right now</PageHeading>
      </div>
      <p role="alert">{message}</p>
      <div className="actions">
        <button type="button" onClick={() => window.location.reload()}>
          Try again
        </button>
        <a href="/">Back to start</a>
      </div>
    </section>
  );
}

/** Where a scheduled meeting stands, in the visitor's time zone. */
export function ScheduleNote({ schedule }: { schedule: ScheduleInfo }) {
  const zone = useTimeZone();
  const period = formatPeriod(
    new Date(schedule.startsAt),
    new Date(schedule.endsAt),
    undefined,
    zone,
  );
  const opens = formatMoment(new Date(schedule.opensAt), new Date(schedule.now), undefined, zone);
  return (
    <p className="schedule-note" role="status">
      {schedule.state === 'notYetOpen' && `Planned for ${period}. It can be opened from ${opens}.`}
      {schedule.state === 'early' &&
        `Planned for ${period}. You are early: you can check your camera and microphone.`}
      {schedule.state === 'open' && `Planned for ${period}.`}
      {schedule.state === 'overtime' && 'The planned time has ended. You can still join.'}
    </p>
  );
}

export function ScheduledEnded({ schedule }: { schedule: ScheduleInfo }) {
  const zone = useTimeZone();
  return (
    <section className="stack" aria-labelledby="ended-title">
      <div id="ended-title">
        <PageHeading>This meeting has ended</PageHeading>
      </div>
      <p>
        It was planned for{' '}
        {formatPeriod(new Date(schedule.startsAt), new Date(schedule.endsAt), undefined, zone)} and
        can no longer be started.
      </p>
      <TimeZoneLine />
      <a href="/">Back to start</a>
    </section>
  );
}

/** A pre-join switch: records the choice only; no device is touched until the meeting connects. */
export function DeviceSwitch({
  label,
  icon,
  on,
  disabled,
  onChange,
}: {
  label: string;
  icon: (on: boolean) => ReactNode;
  on: boolean;
  disabled: boolean;
  onChange: (on: boolean) => void;
}) {
  return (
    <button
      type="button"
      role="switch"
      aria-checked={on}
      disabled={disabled}
      className={on ? 'device-switch on' : 'device-switch'}
      onClick={() => onChange(!on)}
    >
      <span className="device-switch-icon">{icon(on)}</span>
      <span>{label}</span>
      <span className="device-switch-state" aria-hidden="true">
        {on ? 'On' : 'Off'}
      </span>
    </button>
  );
}

/** The server's test meeting: a fixed link for testing, which works until the operator removes it. */
export function TestMeetingNote() {
  return (
    <p className="test-meeting-note" role="note">
      Test meeting: this link stays valid.
    </p>
  );
}

export function Unavailable() {
  return (
    <section className="stack" aria-labelledby="unavailable-title">
      <div id="unavailable-title">
        <PageHeading>This meeting is not available</PageHeading>
      </div>
      <p>
        The meeting has ended, or the link is not complete. Meetings end shortly after everyone has
        left.
      </p>
      <a href="/">Back to start</a>
    </section>
  );
}
