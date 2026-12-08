import { useEffect, useId, useRef, useState, type FormEvent } from 'react';
import { api, ApiError, describeError, ProblemTypes } from '../api';
import { NameForm } from '../components/NameForm';
import { PlanMeeting } from '../components/PlanMeeting';
import { PageHeading } from '../components/PageHeading';
import { useIdentity } from '../identity';
import { setTimeZone } from '../timeZone';
import { invitationPath, navigate } from '../navigation';

export function HomePage() {
  const { state, setDisplayName, reload } = useIdentity();
  const [editing, setEditing] = useState(false);
  const [starting, setStarting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [codeNeeded, setCodeNeeded] = useState(false);
  const [code, setCode] = useState('');
  const [schedulingAvailable, setSchedulingAvailable] = useState(false);
  const [planning, setPlanning] = useState(false);
  const codeId = useId();
  const codeInput = useRef<HTMLInputElement>(null);
  // False once the page is gone (an invitation opened meanwhile): a late answer moves nowhere.
  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  // Some servers require a code to start meetings (joining with a link never needs one).
  useEffect(() => {
    const lookup = new AbortController();
    api
      .getFeatures(lookup.signal)
      .then((features) => {
        if (lookup.signal.aborted) return;
        setCodeNeeded(features.creationCodeRequired);
        setSchedulingAvailable(features.schedulingAvailable === true);
      })
      .catch(() => undefined);
    return () => lookup.abort();
  }, []);

  async function start(event?: FormEvent) {
    event?.preventDefault();
    if (codeNeeded && code.trim() === '') {
      setError('Enter the code to start a meeting.');
      return;
    }
    setStarting(true);
    setError(null);
    try {
      const conference = await api.createConference(codeNeeded ? code : undefined);
      // The meeting exists either way; unused, it ends by itself after a few minutes.
      if (mounted.current) navigate(`/conference/${conference.key}`);
    } catch (caught) {
      if (!mounted.current) return;
      if (caught instanceof ApiError && caught.type === ProblemTypes.creationCodeRequired) {
        setCodeNeeded(true);
      }
      setError(describeError(caught));
      setStarting(false);
    }
  }

  async function forget() {
    try {
      await api.forgetIdentity();
      setTimeZone(null);
      setDisplayName(null);
    } catch (caught) {
      setError(describeError(caught));
    }
  }

  return (
    <section aria-labelledby="home-title" className="stack">
      <div id="home-title">
        <p className="tagline">Meet, simply.</p>
        <PageHeading>Just share a link and meet.</PageHeading>
      </div>
      {state.status === 'loading' && <p aria-busy="true">Loading…</p>}
      {state.status === 'error' && (
        <div role="alert" className="notice">
          <p>The server cannot be reached.</p>
          <button type="button" onClick={reload}>
            Try again
          </button>
        </div>
      )}
      {state.status === 'ready' && (state.displayName === null || editing) && (
        <NameForm
          initialName={state.displayName ?? ''}
          submitLabel={state.displayName === null ? 'Continue' : 'Save name'}
          onSaved={(name) => {
            setDisplayName(name);
            setEditing(false);
          }}
          onCancel={state.displayName === null ? undefined : () => setEditing(false)}
        />
      )}
      {state.status === 'ready' && state.displayName !== null && !editing && (
        <>
          <p className="greeting">
            You are <strong>{state.displayName}</strong>.{' '}
            <button type="button" className="link" onClick={() => setEditing(true)}>
              Change name
            </button>{' '}
            <button type="button" className="link" onClick={() => void forget()}>
              Forget me
            </button>
          </p>
          <form className="start-form" onSubmit={(event) => void start(event)} noValidate>
            {codeNeeded && (
              <div>
                <label htmlFor={codeId}>Code to start a meeting</label>
                <input
                  id={codeId}
                  ref={codeInput}
                  type="password"
                  value={code}
                  autoComplete="off"
                  onChange={(event) => setCode(event.target.value)}
                />
                <p className="hint">
                  This server asks for a code to start meetings. Joining with a link needs none.
                </p>
              </div>
            )}
            <div className="actions">
              <button type="submit" disabled={starting}>
                {starting ? 'Starting…' : 'Start a meeting'}
              </button>
              {schedulingAvailable && !planning && (
                <button type="button" className="link" onClick={() => setPlanning(true)}>
                  Plan for later
                </button>
              )}
            </div>
          </form>
          {error && (
            <p className="error" role="alert">
              {error}
            </p>
          )}
          {schedulingAvailable && planning && (
            <PlanMeeting
              code={code}
              codeNeeded={codeNeeded}
              onCodeNeeded={() => {
                setCodeNeeded(true);
                codeInput.current?.focus();
              }}
              onClose={() => setPlanning(false)}
            />
          )}
          <OpenInvitation />
        </>
      )}
    </section>
  );
}

function OpenInvitation() {
  const inputId = useId();
  const [value, setValue] = useState('');
  const [error, setError] = useState<string | null>(null);

  function open(event: FormEvent) {
    event.preventDefault();
    const path = invitationPath(value);
    if (path === null) {
      setError('Paste a Meety invitation link from this site.');
      return;
    }
    navigate(path);
  }

  return (
    <form className="open-invitation" onSubmit={open} noValidate>
      <label htmlFor={inputId}>Have an invitation link?</label>
      <div className="copy-row">
        <input
          id={inputId}
          value={value}
          placeholder="Paste the link"
          onChange={(event) => {
            setValue(event.target.value);
            setError(null);
          }}
        />
        <button type="submit" className="secondary">
          Open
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
