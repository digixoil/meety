import { useEffect, useRef, useState, type CSSProperties } from 'react';
import { createPortal } from 'react-dom';
import { CameraSwitch } from './CameraSwitch';
import { gridShape } from './gridShape';
import {
  focusedKey,
  forgetGone,
  noFocusChoice,
  showAll,
  tileList,
  type FocusChoice,
  type TileView,
} from './layout';
import { FloatingIcon, GridIcon } from './Icons';
import { AudioSink } from './Media';
import { MeetingControls } from './MeetingControls';
import { MeetingEnded } from './MeetingEnded';
import { Tile } from './MeetingParts';
import { meetingEvents } from './meetingEvents';
import type { LeaveAction } from '../api';
import type { MeetingSession, MeetingSnapshot } from './session';
import { playCue } from './sounds';
import { useAutoHide } from './useAutoHide';
import { useWakeLock } from './useWakeLock';
import { useWindowSize } from './useWindowSize';
import { useMeeting } from './useMeeting';
import { FloatingMeeting } from './floating/FloatingMeeting';
import { FloatingStatusSource } from './floating/FloatingStatusSource';
import { floatingTiles } from './floating/primary';
import { meetingStatus } from './floating/statusPresentation';
import { useFloatingView } from './floating/useFloatingView';

interface MeetingViewProps {
  session: MeetingSession;
  /** Null: no link to pass on (a personal admission). */
  inviteUrl: string | null;
  /** The server's test meeting (fixed link): marked in a corner as a reminder. */
  testMeeting?: boolean;
  /** Back to the pre-join screen (rejoin gets a new token; devices start off again). */
  onRejoin: () => void;
  /** The microphone was switched on before joining: no "muted" hint when entering. */
  microphoneOnJoin?: boolean;
  /** Joined without the pre-join screen (an integration's admission link): says which devices are on. */
  joinedDirectly?: boolean;
  /** The meeting no longer exists. */
  onGone: () => void;
  /** Opened by an application: what leaving does (close the page, return to it, or stay). */
  onLeave?: LeaveAction;
  returnUrl?: string | null;
  /** False: the others are not heard until the person turns sound on. */
  soundOnJoin?: boolean;
  /** False: after being removed, no way back in from here (an integration meeting). */
  rejoinAfterRemoval?: boolean;
}

export function MeetingView({
  session,
  inviteUrl,
  testMeeting = false,
  onRejoin,
  onGone,
  microphoneOnJoin = false,
  joinedDirectly = false,
  onLeave = 'stay',
  returnUrl = null,
  soundOnJoin = true,
  rejoinAfterRemoval = true,
}: MeetingViewProps) {
  const [soundOn, setSoundOn] = useState(soundOnJoin);
  const meeting = useMeeting(session);
  const directJoin = useDirectJoinNotice(meeting, joinedDirectly);
  const announcement = useMeetingEvents(meeting);
  const mutedHint = useMutedHint(meeting, microphoneOnJoin);
  const [focusChoice, setFocusChoice] = useState<FocusChoice>(noFocusChoice);
  const tiles = tileList(meeting.participants);
  // A choice about a tile that is gone is forgotten (render-time update of own state).
  const current = forgetGone(tiles, focusChoice);
  if (current !== focusChoice) setFocusChoice(current);
  const focused = focusedKey(tiles, current);
  const backToGrid = () =>
    setFocusChoice((choice) => showAll(tileList(session.snapshot.participants), choice));
  const focus = (key: string) => setFocusChoice((choice) => ({ ...choice, manual: key }));

  // Full view: the meeting fills the window; controls float over it and fade when idle. It is how
  // a meeting opens (most useful on phones); the Full view button or Esc returns to the page.
  const [fullView, setFullView] = useState(true);
  const controlsRef = useRef<HTMLDivElement>(null);
  const inMeeting = !(meeting.status === 'disconnected' && meeting.endReason);
  const controlsVisible = useAutoHide(fullView && inMeeting, controlsRef);
  // The screen stays on only while the meeting runs (also while it reconnects), most of all on
  // phones; not while connecting, and never after it ended.
  useWakeLock(meeting.status === 'connected' || meeting.status === 'reconnecting');
  const windowSize = useWindowSize();
  // Starting a device needs a live connection and no other device operation in flight; stopping
  // one is always possible, also while reconnecting, so capture never depends on the network.
  const canStart = !meeting.busy && meeting.status === 'connected';

  // Floating view: a small window on top of other windows, with the other participants (where
  // the browser offers such windows), else the browser's video player with a meeting indicator.
  // This view stays the meeting's only owner; the floating view gets its snapshot and session.
  const otherTiles = floatingTiles(tiles);
  const floating = useFloatingView({ active: inMeeting, tiles: otherTiles.length });
  const status = meetingStatus(meeting);

  // The page behind must not scroll while the meeting covers it.
  useEffect(() => {
    if (!fullView || !inMeeting) return;
    document.documentElement.classList.add('meety-full-view');
    return () => document.documentElement.classList.remove('meety-full-view');
  }, [fullView, inMeeting]);

  // Esc undoes one layer at a time: first the focused video, then full view.
  useEffect(() => {
    if (focused === null && !fullView) return;
    const onKey = (event: KeyboardEvent) => {
      if (event.key !== 'Escape') return;
      if (focused !== null) {
        setFocusChoice((choice) => showAll(tileList(session.snapshot.participants), choice));
      } else {
        setFullView(false);
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [focused, fullView, session]);

  if (meeting.status === 'disconnected' && meeting.endReason) {
    return (
      <MeetingEnded
        reason={meeting.endReason}
        onRejoin={onRejoin}
        onGone={onGone}
        onLeave={onLeave}
        returnUrl={returnUrl}
        rejoinAfterRemoval={rejoinAfterRemoval}
      />
    );
  }

  const remoteAudio = meeting.participants.flatMap((participant) => participant.audio);
  // The own picture is mirrored like a mirror for the front camera only, never for the back one.
  const mirrorOwnCamera = meeting.cameraFacing !== 'environment';
  const ownCameraOverlay = (tile: TileView) =>
    tile.participant.isLocal && tile.kind === 'camera' && tile.media ? (
      <CameraSwitch meeting={meeting} session={session} canStart={canStart} />
    ) : undefined;

  return (
    <section
      className={[
        'meeting',
        fullView ? 'full-view' : '',
        fullView && !controlsVisible ? 'idle' : '',
      ]
        .filter(Boolean)
        .join(' ')}
      aria-label="Meeting"
    >
      <h1 className="visually-hidden">Meeting</h1>
      {!floating.container && (
        <p className="visually-hidden" aria-live="polite">
          {announcement}
        </p>
      )}
      {testMeeting && (
        <p className="test-meeting-badge" role="note">
          Test meeting
        </p>
      )}
      <div className="banners">
        <div aria-live="polite" className="status-line">
          {meeting.status === 'connecting' && <p>Connecting…</p>}
          {meeting.status === 'reconnecting' && (
            <p className="notice">Connection lost. Reconnecting…</p>
          )}
        </div>
        {!soundOn && (
          <div className="notice" role="status">
            <p>Sound is off.</p>
            <button type="button" onClick={() => setSoundOn(true)}>
              Turn on sound
            </button>
          </div>
        )}
        {soundOn && !meeting.canPlayAudio && (
          <div className="notice" role="alert">
            <p>Sound is blocked.</p>
            <button type="button" onClick={() => void session.startAudio()}>
              Turn on sound
            </button>
          </div>
        )}
        {meeting.deviceError && (
          <div className="notice" role="alert">
            <p>{meeting.deviceError}</p>
            <button type="button" className="secondary" onClick={() => session.clearDeviceError()}>
              Dismiss
            </button>
          </div>
        )}
        {directJoin && (
          <div className="notice" role="status">
            <p>{directJoin.text}</p>
            <button type="button" className="secondary" onClick={directJoin.dismiss}>
              OK
            </button>
          </div>
        )}
        {floating.message && (
          <div className="notice" role="status">
            <p>{floating.message}</p>
            <button type="button" className="secondary" onClick={floating.dismissMessage}>
              Dismiss
            </button>
          </div>
        )}
      </div>
      {floating.container ? (
        // No second set of videos while the meeting shows in the floating window.
        <div className="floating-placeholder" role="group" aria-label="Floating view">
          <FloatingIcon />
          <p>Shown in the floating window</p>
          <button type="button" onClick={floating.toggle}>
            Show here
          </button>
        </div>
      ) : focused === null ? (
        <ul
          className="grid"
          aria-label="Participants"
          style={gridStyle(gridShape(tiles.length, windowSize.width / windowSize.height))}
        >
          {tiles.map((tile) => (
            <Tile
              key={tile.key}
              tile={tile}
              onFocus={() => focus(tile.key)}
              mirrorOwnCamera={mirrorOwnCamera}
              overlay={ownCameraOverlay(tile)}
            />
          ))}
        </ul>
      ) : (
        <div className="stage">
          {tiles
            .filter((tile) => tile.key === focused)
            .map((tile) => (
              <div key={tile.key} className="stage-main" aria-label="Focused video" role="group">
                <Tile
                  tile={tile}
                  as="div"
                  mirrorOwnCamera={mirrorOwnCamera}
                  overlay={ownCameraOverlay(tile)}
                />
              </div>
            ))}
          <ul className="thumbs" aria-label="Other participants">
            {tiles
              .filter((tile) => tile.key !== focused)
              .map((tile) => (
                <Tile
                  key={tile.key}
                  tile={tile}
                  onFocus={() => focus(tile.key)}
                  mirrorOwnCamera={mirrorOwnCamera}
                  overlay={ownCameraOverlay(tile)}
                />
              ))}
          </ul>
          <button
            type="button"
            className="secondary show-all"
            aria-label="Show all"
            title="Show all"
            onClick={backToGrid}
          >
            <GridIcon />
          </button>
        </div>
      )}
      {/* The only audio elements of the meeting, also while the floating view is open. */}
      {remoteAudio.map((media) => (
        <AudioSink key={media.id} media={media} muted={!soundOn} />
      ))}
      {floating.support === 'video' && (
        <FloatingStatusSource status={status} videoRef={floating.videoRef} />
      )}
      {floating.container &&
        createPortal(
          <FloatingMeeting
            meeting={meeting}
            session={session}
            tiles={otherTiles}
            announcement={announcement}
            onReturn={floating.returnToMeeting}
            onClose={floating.close}
          />,
          floating.container,
        )}
      <MeetingControls
        ref={controlsRef}
        visible={controlsVisible}
        meeting={meeting}
        session={session}
        canStart={canStart}
        mutedHint={mutedHint}
        inviteUrl={inviteUrl}
        fullView={fullView}
        onFullViewChange={setFullView}
        floating={floating}
      />
    </section>
  );
}

/** Shows "You are muted" for a few seconds when entering with the microphone off and each time it
 * is turned off (by the visitor or because the device stopped). It does not listen to the
 * microphone: while off, nothing is captured. */
function useMutedHint(meeting: MeetingSnapshot, microphoneOnJoin: boolean): boolean {
  const connected = meeting.status === 'connected';
  const microphoneOn = meeting.microphoneOn;
  const [seen, setSeen] = useState({ connected: false, microphoneOn: false, joined: false });
  // Each reason to show the hint gets a number; the hint is visible until its timer expires it.
  const [shown, setShown] = useState(0);
  const [expired, setExpired] = useState(0);
  if (seen.connected !== connected || seen.microphoneOn !== microphoneOn) {
    // Adjusting state while rendering (React's pattern for reacting to changed values).
    const turnedOff = seen.microphoneOn && !microphoneOn;
    const firstJoin = connected && !seen.joined;
    setSeen({ connected, microphoneOn, joined: seen.joined || connected });
    if (connected && !microphoneOn && (turnedOff || (firstJoin && !microphoneOnJoin))) {
      setShown(shown + 1);
    }
  }
  useEffect(() => {
    if (shown === 0) return;
    const timer = window.setTimeout(() => setExpired(shown), mutedHintMilliseconds);
    return () => window.clearTimeout(timer);
  }, [shown]);
  return shown > expired && connected && !microphoneOn;
}

/** After a join without the pre-join screen: which devices are on, from the connection for
 * {@link directJoinNoticeMilliseconds} or until dismissed. Nothing when no device is on. */
function useDirectJoinNotice(
  meeting: MeetingSnapshot,
  joinedDirectly: boolean,
): { text: string; dismiss: () => void } | null {
  const [phase, setPhase] = useState<'waiting' | 'shown' | 'done'>(
    joinedDirectly ? 'waiting' : 'done',
  );
  if (phase === 'waiting' && meeting.status === 'connected') setPhase('shown');
  useEffect(() => {
    if (phase !== 'shown') return;
    const timer = window.setTimeout(() => setPhase('done'), directJoinNoticeMilliseconds);
    return () => window.clearTimeout(timer);
  }, [phase]);
  if (phase !== 'shown') return null;
  const on = [meeting.cameraOn && 'camera', meeting.microphoneOn && 'microphone'].filter(Boolean);
  if (on.length === 0) return null;
  return { text: `You joined with your ${on.join(' and ')} on.`, dismiss: () => setPhase('done') };
}

const directJoinNoticeMilliseconds = 10_000;
const mutedHintMilliseconds = 6000;

function gridStyle(shape: { columns: number; rows: number }): CSSProperties {
  return { '--columns': shape.columns, '--rows': shape.rows } as CSSProperties;
}

/** Plays a cue for each meeting event (joins, leaves, connection loss, end) and returns the latest
 * announcement for screen readers. Sounds follow the visitor's setting; announcements always. */
function useMeetingEvents(meeting: MeetingSnapshot): string {
  const previous = useRef<MeetingSnapshot | null>(null);
  const [announcement, setAnnouncement] = useState('');
  useEffect(() => {
    const events = meetingEvents(previous.current, meeting);
    previous.current = meeting;
    for (const event of events) playCue(event.cue);
    const text = events
      .map((event) => event.announcement)
      .filter(Boolean)
      .join(' ');
    if (text) setAnnouncement(text);
  }, [meeting]);
  return announcement;
}
