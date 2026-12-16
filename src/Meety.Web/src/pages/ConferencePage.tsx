import { useCallback, useEffect, useRef, useState } from 'react';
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
import { TimeZoneLine } from '../components/TimeZoneLine';
import {
  DeviceSwitch,
  NotReachable,
  ScheduledEnded,
  ScheduleNote,
  TestMeetingNote,
  Unavailable,
} from './ConferenceParts';
import { useScheduleRecheck } from './useScheduleRecheck';
import { useIdentity } from '../identity';
import { LiveKitMeetingSession } from '../meeting/livekitSession';
import { MeetingView } from '../meeting/MeetingView';
import { unlockSounds } from '../meeting/sounds';
import { MicrophoneIcon, CameraIcon } from '../meeting/Icons';
import { noDevices, type DeviceChoice, type MeetingSession } from '../meeting/session';

type Lookup =
  | { status: 'loading' }
  | { status: 'found'; conference: ConferenceInfo }
  | { status: 'notFound' }
  | { status: 'unavailable'; message: string };

/** Conference page: checks the meeting, asks for a missing name, then shows the pre-join screen.
 * Nothing here touches camera or microphone. The pre-join switches only record which devices to
 * start once the meeting is connected; they are off whenever the screen opens, except on the first
 * opening of a link whose launch options the server confirmed (made by the integration API). */
export type SessionFactory = (join: JoinInfo, devices: DeviceChoice) => MeetingSession;

const liveKitSessions: SessionFactory = (join, devices) => new LiveKitMeetingSession(join, devices);

export function ConferencePage({
  conferenceKey,
  createSession = liveKitSessions,
}: {
  conferenceKey: string;
  createSession?: SessionFactory;
}) {
  const { state: identity, setDisplayName, reload: reloadIdentity } = useIdentity();
  const [lookup, setLookup] = useState<Lookup>({ status: 'loading' });
  const [editingName, setEditingName] = useState(false);
  const [joining, setJoining] = useState(false);
  const [joinError, setJoinError] = useState<string | null>(null);
  // The session and the device choice it was created with (read once, at the Join click).
  const [meeting, setMeeting] = useState<{
    session: MeetingSession;
    devices: DeviceChoice;
    conference: ConferenceInfo;
    direct: boolean;
  } | null>(null);
  // Set synchronously, so a second click before the next render cannot join twice.
  const joinInFlight = useRef(false);
  // False once the page is gone (left, or another meeting opened): a late join answer is dropped.
  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);
  // In memory only, never stored: off on every visit, reload and return from a meeting.
  const [devices, setDevices] = useState<DeviceChoice>(noDevices);
  // A link's launch value, read once and removed from the address bar: a reload, the copied link and
  // the return from the meeting open the plain page. It is applied only if the server confirms it.
  const [launchToken] = useState(readLaunchToken);
  const launchHandled = useRef(launchToken === null);
  const directJoinPending = useRef(false);
  // For the whole visit, also after a rejoin: the page was opened by an application for this meeting.
  const [closeOnLeave, setCloseOnLeave] = useState(false);
  useEffect(() => {
    if (launchToken !== null) removeLaunchToken();
  }, [launchToken]);
  // Asking the server again (a scheduled meeting's boundary passed, or its room closed).
  const [lookupRound, setLookupRound] = useState(0);
  const recheck = useCallback(() => setLookupRound((round) => round + 1), []);
  // Asks again for what failed, within the page: a reload would lose the link's launch options.
  const retry = () => {
    if (identity.status === 'error') reloadIdentity();
    if (lookup.status === 'unavailable') {
      setLookup({ status: 'loading' });
      recheck();
    }
  };
  // When the shown schedule arrived, to tell after a suspension whether a check fell due.
  const receivedAt = useRef(0);

  useEffect(() => {
    // A newer lookup (or leaving the page) cancels this one; the aborted signal also drops an
    // answer that raced the cancel.
    const lookup = new AbortController();
    api
      .getConference(conferenceKey, launchHandled.current ? null : launchToken, lookup.signal)
      .then((conference) => {
        if (lookup.signal.aborted) return;
        receivedAt.current = performance.now();
        if (!launchHandled.current) {
          launchHandled.current = true;
          if (conference.launch) {
            setDevices({
              camera: conference.launch.camera,
              microphone: conference.launch.microphone,
            });
            directJoinPending.current = conference.launch.joinDirectly;
            setCloseOnLeave(conference.launch.closeOnLeave === true);
          }
        }
        setLookup({ status: 'found', conference });
      })
      .catch((error: unknown) => {
        if (lookup.signal.aborted) return;
        if (error instanceof ApiError && error.status === 404) {
          setLookup({ status: 'notFound' });
        } else {
          setLookup({ status: 'unavailable', message: describeError(error) });
        }
      });
    return () => lookup.abort();
  }, [conferenceKey, lookupRound, launchToken]);

  // A scheduled meeting changes state at its opening, start and end, and a meeting in overtime ends
  // when its room closes: the hook asks again at those moments, not in between.
  useScheduleRecheck(
    lookup.status === 'found' ? lookup.conference.schedule : null,
    receivedAt,
    recheck,
    meeting !== null,
  );

  // Joining without the pre-join screen, once, as soon as the visitor has a name and the meeting can
  // be joined. A failure shows the pre-join screen with its message; nothing is retried.
  useEffect(() => {
    if (!directJoinPending.current || meeting || editingName) return;
    if (lookup.status !== 'found' || identity.status !== 'ready' || identity.displayName === null)
      return;
    directJoinPending.current = false;
    const state = lookup.conference.schedule?.state;
    if (state !== 'notYetOpen' && state !== 'ended') void join(true);
  });

  async function join(direct = false) {
    if (joinInFlight.current || lookup.status !== 'found') return;
    // The meeting keeps the conference it was joined with: later lookups cannot replace it.
    const { conference } = lookup;
    joinInFlight.current = true;
    // The click allows the meeting's notification sounds later (iOS Safari needs a gesture).
    unlockSounds();
    // The switches are locked while joining, so this is what the visitor sees until the end.
    const chosen = devices;
    setJoining(true);
    setJoinError(null);
    try {
      // The token stays in memory only; it is never stored or put in the URL.
      const join = await api.joinConference(conferenceKey);
      if (!mounted.current) return;
      setMeeting({ session: createSession(join, chosen), devices: chosen, conference, direct });
    } catch (error) {
      if (error instanceof ApiError && error.type === ProblemTypes.conferenceNotFound) {
        setLookup({ status: 'notFound' });
      } else if (error instanceof ApiError && error.schedule) {
        // Not open yet, or ended meanwhile: the answer carries the current state.
        const schedule = error.schedule;
        receivedAt.current = performance.now();
        setLookup((current) =>
          current.status === 'found'
            ? { status: 'found', conference: { ...current.conference, schedule } }
            : current,
        );
      } else if (error instanceof ApiError && error.type === ProblemTypes.displayNameRequired) {
        setDisplayName(null);
      } else {
        setJoinError(describeError(error));
      }
    } finally {
      joinInFlight.current = false;
      setJoining(false);
    }
  }

  // An established meeting comes first: a lookup answering late (a schedule check started before
  // joining, a server that briefly failed) must never replace it and end its media session.
  if (meeting) {
    const joined = meeting.conference;
    return (
      <MeetingView
        session={meeting.session}
        inviteUrl={joined.url}
        testMeeting={joined.testMeeting === true}
        microphoneOnJoin={meeting.devices.microphone}
        joinedDirectly={meeting.direct}
        closeOnLeave={closeOnLeave}
        onRejoin={() => {
          setDevices(noDevices);
          setMeeting(null);
          // The schedule shown before joining is stale by now (its server time and state).
          if (joined.schedule) recheck();
        }}
        onGone={() => {
          setDevices(noDevices);
          setMeeting(null);
          // A scheduled meeting may start again within its period: ask instead of assuming the end.
          if (joined.schedule) recheck();
          else setLookup({ status: 'notFound' });
        }}
      />
    );
  }

  if (lookup.status === 'loading' || identity.status === 'loading') {
    return <p aria-busy="true">Checking the meeting…</p>;
  }

  if (lookup.status === 'notFound') {
    return <Unavailable />;
  }

  if (lookup.status === 'unavailable' || identity.status === 'error') {
    return (
      <NotReachable
        message={lookup.status === 'unavailable' ? lookup.message : 'The server cannot be reached.'}
        onRetry={retry}
      />
    );
  }

  const { conference } = lookup;

  if (conference.schedule?.state === 'ended') {
    return <ScheduledEnded schedule={conference.schedule} />;
  }

  const notYetOpen = conference.schedule?.state === 'notYetOpen';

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
        <PageHeading>{notYetOpen ? 'Not open yet' : 'Ready to join?'}</PageHeading>
      </div>
      {conference.testMeeting === true && <TestMeetingNote />}
      {conference.schedule && (
        <>
          <ScheduleNote schedule={conference.schedule} />
          <TimeZoneLine />
        </>
      )}
      <p className="greeting">
        You will join as <strong>{identity.displayName}</strong>.{' '}
        <button
          type="button"
          className="link"
          disabled={joining}
          onClick={() => setEditingName(true)}
        >
          Change name
        </button>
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
        <button type="button" onClick={() => void join()} disabled={joining || notYetOpen}>
          {joining ? 'Joining…' : 'Join meeting'}
        </button>
      </div>
      {joinError && (
        <p className="error" role="alert">
          {joinError}
        </p>
      )}
      <CopyLink
        url={conference.url}
        note={conference.schedule ? 'Anyone with this link can join.' : undefined}
      />
    </section>
  );
}

/** The launch value of the address, if any (one parameter; anything else is left alone). */
function readLaunchToken(): string | null {
  return new URLSearchParams(window.location.search).get('launch');
}

function removeLaunchToken() {
  const url = new URL(window.location.href);
  url.searchParams.delete('launch');
  window.history.replaceState(window.history.state, '', url);
}
