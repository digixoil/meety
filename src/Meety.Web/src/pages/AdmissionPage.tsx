import { useCallback, useEffect, useRef, useState } from 'react';
import { api, ApiError, describeError, ProblemTypes, type AdmissionJoinInfo } from '../api';
import { NameForm } from '../components/NameForm';
import { PageHeading } from '../components/PageHeading';
import { DeviceSwitch, NotReachable } from './ConferenceParts';
import type { SessionFactory } from './ConferencePage';
import { LiveKitMeetingSession } from '../meeting/livekitSession';
import { MeetingView } from '../meeting/MeetingView';
import { unlockSounds } from '../meeting/sounds';
import { MicrophoneIcon, CameraIcon } from '../meeting/Icons';
import type { DeviceChoice, MeetingSession } from '../meeting/session';

/** Why an admission link cannot be used; each has one brief text. */
type Refusal = 'invalid' | 'expired' | 'ended' | 'full';

const refusals: Record<Refusal, string> = {
  invalid: 'This link is not valid.',
  expired: 'This link has expired.',
  ended: 'This meeting has ended.',
  full: 'The meeting is full.',
};

type State =
  | { status: 'loading' }
  | { status: 'refused'; refusal: Refusal }
  | { status: 'nameRequired' }
  | { status: 'unavailable'; message: string }
  | { status: 'ready'; entry: AdmissionJoinInfo };

function refusalOf(error: unknown): Refusal | null {
  if (!(error instanceof ApiError)) return null;
  switch (error.type) {
    case ProblemTypes.admissionInvalid:
      return 'invalid';
    case ProblemTypes.admissionExpired:
      return 'expired';
    case ProblemTypes.meetingEnded:
      return 'ended';
    case ProblemTypes.conferenceFull:
      return 'full';
    default:
      return null;
  }
}

/** The admission is the address's fragment: browsers never send it to a server, so it reaches
 * Meety only in a request body. It stays in the address (a reload works) and is never stored. */
function readAdmission(): string {
  return window.location.hash.replace(/^#/u, '');
}

const liveKitSessions: SessionFactory = (join, devices) => new LiveKitMeetingSession(join, devices);

/** Entering an integration meeting with a link an application made: the link says which devices
 * start, whether to join at once and what leaving does. Without joining at once, the person sees
 * the pre-join screen with those devices preset. Nothing here touches camera or microphone. */
export function AdmissionPage({ createSession }: { createSession?: SessionFactory }) {
  // Another link in the same tab changes only the fragment: the page starts over with it.
  const [admission, setAdmission] = useState(readAdmission);
  useEffect(() => {
    const changed = () => setAdmission(readAdmission());
    window.addEventListener('hashchange', changed);
    return () => window.removeEventListener('hashchange', changed);
  }, []);
  return <Admission key={admission} admission={admission} createSession={createSession} />;
}

function Admission({
  admission,
  createSession = liveKitSessions,
}: {
  admission: string;
  createSession?: SessionFactory;
}) {
  const [state, setState] = useState<State>({ status: 'loading' });
  const [devices, setDevices] = useState<DeviceChoice>({ camera: false, microphone: false });
  const [joining, setJoining] = useState(false);
  const [joinError, setJoinError] = useState<string | null>(null);
  const [round, setRound] = useState(0);
  const [meeting, setMeeting] = useState<{
    session: MeetingSession;
    devices: DeviceChoice;
    entry: AdmissionJoinInfo;
    direct: boolean;
  } | null>(null);
  // Joining at once happens on the first redemption only, not after leaving and rejoining.
  const directPending = useRef(true);
  const inFlight = useRef(false);

  const enter = useCallback(
    (entry: AdmissionJoinInfo, chosen: DeviceChoice, direct: boolean) =>
      setMeeting({ session: createSession(entry, chosen), devices: chosen, entry, direct }),
    [createSession],
  );

  // Redeems the link to learn how to enter. The token it carries is used only when joining at once.
  useEffect(() => {
    let current = true;
    api
      .joinAdmission(admission)
      .then((entry) => {
        if (!current) return;
        const chosen = { camera: entry.camera, microphone: entry.microphone };
        setDevices(chosen);
        if (entry.joinDirectly && directPending.current) {
          directPending.current = false;
          enter(entry, chosen, true);
        }
        setState({ status: 'ready', entry });
      })
      .catch((error: unknown) => {
        if (!current) return;
        const refusal = refusalOf(error);
        if (refusal) setState({ status: 'refused', refusal });
        else if (error instanceof ApiError && error.type === ProblemTypes.displayNameRequired)
          setState({ status: 'nameRequired' });
        else setState({ status: 'unavailable', message: describeError(error) });
      });
    return () => {
      current = false;
    };
  }, [admission, round, enter]);

  // Asks again (after a failure, a saved name, or leaving): the effect redeems the link anew.
  function redeemAgain() {
    setState({ status: 'loading' });
    setRound((value) => value + 1);
  }

  // Joining from the pre-join screen redeems again: the first token may be old by now.
  async function join() {
    if (inFlight.current) return;
    inFlight.current = true;
    unlockSounds();
    const chosen = devices;
    setJoining(true);
    setJoinError(null);
    try {
      const entry = await api.joinAdmission(admission);
      enter(entry, chosen, false);
    } catch (error) {
      const refusal = refusalOf(error);
      if (refusal) setState({ status: 'refused', refusal });
      else setJoinError(describeError(error));
    } finally {
      inFlight.current = false;
      setJoining(false);
    }
  }

  if (meeting) {
    return (
      <MeetingView
        session={meeting.session}
        inviteUrl={null}
        microphoneOnJoin={meeting.devices.microphone}
        joinedDirectly={meeting.direct}
        soundOnJoin={meeting.entry.sound}
        onLeave={meeting.entry.onLeave}
        returnUrl={meeting.entry.returnUrl ?? null}
        rejoinAfterRemoval={false}
        onRejoin={() => {
          setMeeting(null);
          redeemAgain();
        }}
        onGone={() => {
          setMeeting(null);
          setState({ status: 'refused', refusal: 'ended' });
        }}
      />
    );
  }

  if (state.status === 'loading') return <p aria-busy="true">Checking the link…</p>;

  if (state.status === 'refused') {
    return (
      <section className="stack" aria-labelledby="refused-title">
        <div id="refused-title">
          <PageHeading>{refusals[state.refusal]}</PageHeading>
        </div>
      </section>
    );
  }

  if (state.status === 'unavailable') {
    return <NotReachable message={state.message} onRetry={redeemAgain} />;
  }

  if (state.status === 'nameRequired') {
    return (
      <section className="stack" aria-labelledby="name-title">
        <div id="name-title">
          <PageHeading>What should others call you?</PageHeading>
        </div>
        <NameForm submitLabel="Continue" onSaved={redeemAgain} />
      </section>
    );
  }

  return (
    <section className="stack" aria-labelledby="prejoin-title">
      <div id="prejoin-title">
        <PageHeading>Ready to join?</PageHeading>
      </div>
      <p className="greeting">
        You will join as <strong>{state.entry.displayName}</strong>.
      </p>
      <div className="devices" role="group" aria-label="Devices when you join">
        <DeviceSwitch
          label="Microphone"
          icon={(on) => <MicrophoneIcon off={!on} />}
          on={devices.microphone}
          disabled={joining}
          onChange={(microphone) => setDevices((choice) => ({ ...choice, microphone }))}
        />
        <DeviceSwitch
          label="Camera"
          icon={(on) => <CameraIcon off={!on} />}
          on={devices.camera}
          disabled={joining}
          onChange={(camera) => setDevices((choice) => ({ ...choice, camera }))}
        />
      </div>
      <p className="hint">
        {devices.microphone || devices.camera
          ? 'Your browser asks for permission when you join.'
          : 'You can join with both off and turn them on later.'}
      </p>
      <div className="actions">
        <button type="button" disabled={joining} onClick={() => void join()}>
          {joining ? 'Joining…' : 'Join meeting'}
        </button>
      </div>
      {joinError && (
        <p className="error" role="alert">
          {joinError}
        </p>
      )}
    </section>
  );
}
