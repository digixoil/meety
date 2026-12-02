import { useEffect, useState } from 'react';
import {
  api,
  ApiError,
  describeError,
  ProblemTypes,
  type ConferenceInfo,
  type JoinInfo,
} from '../api';
import { CopyLink } from '../components/CopyLink';
import { NameForm } from '../components/NameForm';
import { PageHeading } from '../components/PageHeading';
import { useIdentity } from '../identity';

type Lookup =
  | { status: 'loading' }
  | { status: 'found'; conference: ConferenceInfo }
  | { status: 'notFound' }
  | { status: 'unavailable'; message: string };

/** Conference page: checks the meeting, asks for a missing name, then shows the pre-join screen.
 * Nothing here touches camera or microphone; joining starts with both off. */
export function ConferencePage({ conferenceKey }: { conferenceKey: string }) {
  const { state: identity, setDisplayName } = useIdentity();
  const [lookup, setLookup] = useState<Lookup>({ status: 'loading' });
  const [editingName, setEditingName] = useState(false);
  const [joining, setJoining] = useState(false);
  const [joinError, setJoinError] = useState<string | null>(null);
  const [joined, setJoined] = useState<JoinInfo | null>(null);

  useEffect(() => {
    let active = true;
    api
      .getConference(conferenceKey)
      .then((conference) => active && setLookup({ status: 'found', conference }))
      .catch((error: unknown) => {
        if (!active) return;
        if (error instanceof ApiError && error.status === 404) {
          setLookup({ status: 'notFound' });
        } else {
          setLookup({ status: 'unavailable', message: describeError(error) });
        }
      });
    return () => {
      active = false;
    };
  }, [conferenceKey]);

  async function join() {
    setJoining(true);
    setJoinError(null);
    try {
      // The token stays in memory only; it is never stored or put in the URL.
      setJoined(await api.joinConference(conferenceKey));
    } catch (error) {
      if (error instanceof ApiError && error.type === ProblemTypes.conferenceNotFound) {
        setLookup({ status: 'notFound' });
      } else if (error instanceof ApiError && error.type === ProblemTypes.displayNameRequired) {
        setDisplayName(null);
      } else {
        setJoinError(describeError(error));
      }
    } finally {
      setJoining(false);
    }
  }

  if (lookup.status === 'loading' || identity.status === 'loading') {
    return <p aria-busy="true">Checking the meeting…</p>;
  }

  if (lookup.status === 'notFound') {
    return <Unavailable />;
  }

  if (lookup.status === 'unavailable' || identity.status === 'error') {
    return (
      <section className="stack" aria-labelledby="temporary-title">
        <div id="temporary-title">
          <PageHeading>Meeting not reachable right now</PageHeading>
        </div>
        <p role="alert">
          {lookup.status === 'unavailable' ? lookup.message : 'The server cannot be reached.'}
        </p>
        <div className="actions">
          <button type="button" onClick={() => window.location.reload()}>
            Try again
          </button>
          <a href="/">Back to start</a>
        </div>
      </section>
    );
  }

  const { conference } = lookup;

  if (joined) {
    return (
      <section className="stack" aria-labelledby="joined-title">
        <div id="joined-title">
          <PageHeading>Admitted to the meeting</PageHeading>
        </div>
        <p>
          You were admitted as <strong>{joined.displayName}</strong>. Audio and video are not part
          of this version yet; connecting to the meeting comes with the next update.
        </p>
        <div className="actions">
          <button type="button" className="secondary" onClick={() => setJoined(null)}>
            Leave
          </button>
        </div>
      </section>
    );
  }

  if (identity.displayName === null || editingName) {
    return (
      <section className="stack" aria-labelledby="name-title">
        <div id="name-title">
          <PageHeading>
            {identity.displayName === null ? 'What should others call you?' : 'Change your name'}
          </PageHeading>
        </div>
        <NameForm
          initialName={identity.displayName ?? ''}
          submitLabel="Continue"
          onSaved={(name) => {
            setDisplayName(name);
            setEditingName(false);
          }}
          onCancel={identity.displayName === null ? undefined : () => setEditingName(false)}
        />
      </section>
    );
  }

  return (
    <section className="stack" aria-labelledby="prejoin-title">
      <div id="prejoin-title">
        <PageHeading>Ready to join?</PageHeading>
      </div>
      <p className="greeting">
        You will join as <strong>{identity.displayName}</strong>.{' '}
        <button type="button" className="link" onClick={() => setEditingName(true)}>
          Change name
        </button>
      </p>
      <ul className="devices" aria-label="Devices when you join">
        <li>Microphone: off</li>
        <li>Camera: off</li>
      </ul>
      <p className="hint">
        You can listen and watch without sharing. Turn on your microphone or camera after joining;
        your browser asks for permission then.
      </p>
      <div className="actions">
        <button type="button" onClick={() => void join()} disabled={joining}>
          {joining ? 'Joining…' : 'Join meeting'}
        </button>
      </div>
      {joinError && (
        <p className="error" role="alert">
          {joinError}
        </p>
      )}
      <CopyLink url={conference.url} />
    </section>
  );
}

function Unavailable() {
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
