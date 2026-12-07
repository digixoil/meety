import { useId, useMemo, useState, type KeyboardEvent } from 'react';
import {
  describeTimeZone,
  deviceTimeZone,
  readTimeZone,
  setTimeZone,
  timeZoneList,
  useTimeZone,
} from '../timeZone';

/** "Times in Europe/Stockholm (GMT+1). Change": the zone planned times are shown in, with a
 * picker. Used inside the planning form, so it is not a form itself and Enter saves the zone
 * instead of submitting the plan. */
export function TimeZoneLine() {
  const zone = useTimeZone();
  const [editing, setEditing] = useState(false);

  if (!editing) {
    return (
      <p className="hint time-zone-line">
        Times in {describeTimeZone(zone)}.{' '}
        <button
          type="button"
          className="link"
          aria-label="Change time zone"
          onClick={() => setEditing(true)}
        >
          Change
        </button>
      </p>
    );
  }
  return <TimeZonePicker zone={zone} onDone={() => setEditing(false)} />;
}

function TimeZonePicker({ zone, onDone }: { zone: string; onDone: () => void }) {
  const ids = { input: useId(), list: useId() };
  const zones = useMemo(() => timeZoneList(), []);
  const device = deviceTimeZone();
  const [text, setText] = useState(zone);
  const [invalid, setInvalid] = useState(false);

  function save() {
    const chosen = readTimeZone(text, zones);
    if (!chosen) {
      setInvalid(true);
      return;
    }
    setTimeZone(chosen);
    onDone();
  }

  function onKeyDown(event: KeyboardEvent<HTMLInputElement>) {
    if (event.key === 'Enter') {
      event.preventDefault();
      save();
    } else if (event.key === 'Escape') {
      event.preventDefault();
      onDone();
    }
  }

  return (
    <div className="time-zone-picker" role="group" aria-labelledby={ids.input}>
      <label htmlFor={ids.input}>Time zone</label>
      <div className="copy-row">
        <input
          id={ids.input}
          list={ids.list}
          value={text}
          autoComplete="off"
          spellCheck={false}
          aria-invalid={invalid || undefined}
          onChange={(event) => {
            setText(event.target.value);
            setInvalid(false);
          }}
          onFocus={(event) => event.target.select()}
          onKeyDown={onKeyDown}
          autoFocus
        />
        <button type="button" onClick={save}>
          Save
        </button>
        <button type="button" className="secondary" onClick={onDone}>
          Cancel
        </button>
      </div>
      <datalist id={ids.list}>
        {zones.map((name) => (
          <option key={name} value={name} />
        ))}
      </datalist>
      {invalid && (
        <p className="error" role="alert">
          Unknown time zone. Pick one from the list.
        </p>
      )}
      {zone !== device && (
        <p>
          <button
            type="button"
            className="link"
            onClick={() => {
              setTimeZone(null);
              onDone();
            }}
          >
            Use this device&apos;s ({device.replaceAll('_', ' ')})
          </button>
        </p>
      )}
    </div>
  );
}
