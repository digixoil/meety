import { useId, useState, type FormEvent } from 'react';
import { api, describeError } from '../api';
import { NameForm } from '../components/NameForm';
import { PageHeading } from '../components/PageHeading';
import { useIdentity } from '../identity';
import { invitationPath, navigate } from '../navigation';

export function HomePage() {
  const { state, setDisplayName, reload } = useIdentity();
  const [editing, setEditing] = useState(false);
  const [starting, setStarting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function start() {
    setStarting(true);
    setError(null);
    try {
      const conference = await api.createConference();
      navigate(`/conference/${conference.key}`);
    } catch (caught) {
      setError(describeError(caught));
      setStarting(false);
    }
  }

  async function forget() {
    try {
      await api.forgetIdentity();
      setDisplayName(null);
    } catch (caught) {
      setError(describeError(caught));
    }
  }

  return (
    <section aria-labelledby="home-title" className="stack">
      <div id="home-title">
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
          <div className="actions">
            <button type="button" onClick={() => void start()} disabled={starting}>
              {starting ? 'Starting…' : 'Start a meeting'}
            </button>
          </div>
          {error && (
            <p className="error" role="alert">
              {error}
            </p>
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
