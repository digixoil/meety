import { useId, useRef, useState, type FormEvent } from 'react';
import { api, ApiError, describeError, ProblemTypes, type ConferenceInfo } from '../api';
import {
  defaultPlan,
  formatPeriod,
  localPeriod,
  openingChoices,
  openingTime,
  timeZoneName,
  type Opening,
} from '../schedule';
import { CopyLink } from './CopyLink';

/** "Plan for later": a date, two times and when the meeting may be opened; the server signs one
 * link for it and keeps nothing. The code is the start form's (same rule as starting). */
export function PlanMeeting({
  code,
  codeNeeded,
  onCodeNeeded,
  onClose,
}: {
  code: string;
  codeNeeded: boolean;
  onCodeNeeded: () => void;
  onClose: () => void;
}) {
  const ids = { date: useId(), from: useId(), to: useId(), opening: useId(), title: useId() };
  const [form, setForm] = useState(() => ({ ...defaultPlan(), opening: 'early15' as Opening }));
  const [planning, setPlanning] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [planned, setPlanned] = useState<ConferenceInfo | null>(null);
  const inFlight = useRef(false);
  const zone = timeZoneName();

  async function plan(event: FormEvent) {
    event.preventDefault();
    if (inFlight.current) return;
    const period = localPeriod(form.date, form.from, form.to);
    if (!period.ok) {
      setError(
        period.problem === 'skipped'
          ? `${period.time} does not exist that day (clocks go forward). Choose another time.`
          : period.problem === 'repeated'
            ? `${period.time} happens twice that day (clocks go back). Choose another time.`
            : 'Choose a date and both times.',
      );
      return;
    }
    if (codeNeeded && code.trim() === '') {
      setError('Enter the code above to plan a meeting.');
      onCodeNeeded();
      return;
    }
    inFlight.current = true;
    setPlanning(true);
    setError(null);
    try {
      const conference = await api.planMeeting({
        creationCode: codeNeeded ? code : undefined,
        opensAt: openingTime(form.opening, period.startsAt).toISOString(),
        startsAt: period.startsAt.toISOString(),
        endsAt: period.endsAt.toISOString(),
      });
      setPlanned(conference);
    } catch (caught) {
      if (caught instanceof ApiError && caught.type === ProblemTypes.creationCodeRequired) {
        onCodeNeeded();
      }
      setError(describeError(caught));
    } finally {
      inFlight.current = false;
      setPlanning(false);
    }
  }

  if (planned?.schedule) {
    const { startsAt, endsAt } = planned.schedule;
    return (
      <section className="plan-meeting stack" aria-labelledby={ids.title}>
        <h2 id={ids.title}>Planned: {formatPeriod(new Date(startsAt), new Date(endsAt))}</h2>
        <CopyLink
          url={planned.url}
          share
          note="Anyone with this link can join. Meety does not keep it: save it now."
        />
        <div className="actions">
          <button type="button" className="link" onClick={() => setPlanned(null)}>
            Plan another
          </button>
          <button type="button" className="link" onClick={onClose}>
            Close
          </button>
        </div>
      </section>
    );
  }

  return (
    <form
      className="plan-meeting stack"
      aria-labelledby={ids.title}
      onSubmit={(event) => void plan(event)}
      noValidate
    >
      <h2 id={ids.title}>Plan a meeting</h2>
      <div className="plan-times">
        <div>
          <label htmlFor={ids.date}>Date</label>
          <input
            id={ids.date}
            type="date"
            value={form.date}
            onChange={(event) => setForm({ ...form, date: event.target.value })}
          />
        </div>
        <div>
          <label htmlFor={ids.from}>From</label>
          <input
            id={ids.from}
            type="time"
            value={form.from}
            onChange={(event) => setForm({ ...form, from: event.target.value })}
          />
        </div>
        <div>
          <label htmlFor={ids.to}>To</label>
          <input
            id={ids.to}
            type="time"
            value={form.to}
            onChange={(event) => setForm({ ...form, to: event.target.value })}
          />
        </div>
      </div>
      {zone && <p className="hint">Times in {zone}.</p>}
      <fieldset className="plan-opening">
        <legend>Can be opened</legend>
        {openingChoices.map((choice) => (
          <label key={choice.value} className="choice">
            <input
              type="radio"
              name={ids.opening}
              value={choice.value}
              checked={form.opening === choice.value}
              onChange={() => setForm({ ...form, opening: choice.value })}
            />
            {choice.label}
          </label>
        ))}
      </fieldset>
      <div className="actions">
        <button type="submit" disabled={planning}>
          {planning ? 'Creating…' : 'Create link'}
        </button>
        <button type="button" className="link" onClick={onClose}>
          Cancel
        </button>
      </div>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
    </form>
  );
}
