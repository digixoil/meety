import { useEffect, useRef, useState, type CSSProperties } from 'react';
import { createPortal } from 'react-dom';
import { PageHeading } from '../components/PageHeading';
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
import {
  BellIcon,
  CameraIcon,
  CheckIcon,
  CollapseIcon,
  ExpandIcon,
  FloatingIcon,
  LeaveIcon,
  LinkIcon,
  MicrophoneIcon,
  ScreenShareIcon,
  SwitchCameraIcon,
} from './Icons';
import { AudioSink } from './Media';
import { Tile, Toggle } from './MeetingParts';
import { meetingEvents } from './meetingEvents';
import {
  cameraSwitchMode,
  nextCamera,
  type EndReason,
  type MeetingSession,
  type MeetingSnapshot,
} from './session';
import { playCue, setSoundsEnabled, soundsEnabled, unlockSounds } from './sounds';
import { useAutoHide, wakeZoneAttribute } from './useAutoHide';
import { useWindowSize } from './useWindowSize';
import { useMeeting } from './useMeeting';
import { FloatingMeeting, FloatingVideoSource } from './floating/FloatingMeeting';
import { floatingPrimary, floatingVideo } from './floating/primary';
import { useFloatingView } from './floating/useFloatingView';

interface MeetingViewProps {
  session: MeetingSession;
  inviteUrl: string;
  /** Back to the pre-join screen (rejoin gets a new token; devices start off again). */
  onRejoin: () => void;
  /** The microphone was switched on before joining: no "muted" hint when entering. */
  microphoneOnJoin?: boolean;
  /** The meeting no longer exists. */
  onGone: () => void;
}

const endMessages: Record<EndReason, string> = {
  left: 'You left the meeting.',
  ended: 'The meeting has ended.',
  full: 'The meeting is full. Try again later.',
  removed: 'You were removed from the meeting.',
  duplicate: 'You joined this meeting from another tab or device.',
  'connection-lost': 'The connection to the meeting was lost.',
  // LiveKit refuses a participant beyond the limit without telling the browser why; the server's
  // full-room check covers joins more than a few seconds apart.
  failed: 'Joining the meeting failed. The meeting may be full; try again in a moment.',
};

export function MeetingView({
  session,
  inviteUrl,
  onRejoin,
  onGone,
  microphoneOnJoin = false,
}: MeetingViewProps) {
  const meeting = useMeeting(session);
  const announcement = useMeetingEvents(meeting);
  const mutedHint = useMutedHint(meeting, microphoneOnJoin);
  const [sounds, setSounds] = useState(soundsEnabled);
  const [copied, setCopied] = useState(false);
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
  const windowSize = useWindowSize();
  // Starting a device needs a live connection and no other device operation in flight; stopping
  // one is always possible, also while reconnecting, so capture never depends on the network.
  const canStart = !meeting.busy && meeting.status === 'connected';

  // Floating view: the same meeting in a small window on top of other windows. This view stays
  // the meeting's only owner; the floating view gets its snapshot and session.
  const floating = useFloatingView({
    active: inMeeting,
    hasVideo: tiles.some((tile) => !tile.participant.isLocal && tile.media),
  });
  const floatingOpen = floating.phase === 'open';
  // The tile shown there, kept between renders (render-time update of own state).
  const [primaryKey, setPrimaryKey] = useState<string | null>(null);
  const nextPrimary = floatingPrimary(tiles, focused, primaryKey);
  if (nextPrimary !== primaryKey) setPrimaryKey(nextPrimary);
  const [videoKey, setVideoKey] = useState<string | null>(null);
  const videoTile = floatingVideo(tiles, focused, videoKey, floatingOpen);
  if ((videoTile?.key ?? null) !== videoKey) setVideoKey(videoTile?.key ?? null);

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
    const reason = meeting.endReason;
    return (
      <section className="stack" aria-labelledby="ended-title">
        <div id="ended-title">
          <PageHeading>
            {reason === 'left' ? 'You left the meeting' : 'Not in the meeting'}
          </PageHeading>
        </div>
        <p role={reason === 'left' ? undefined : 'alert'}>{endMessages[reason]}</p>
        <div className="actions">
          {reason === 'ended' ? (
            <button type="button" onClick={onGone}>
              OK
            </button>
          ) : (
            <button type="button" onClick={onRejoin}>
              {reason === 'left' ? 'Rejoin' : 'Try again'}
            </button>
          )}
          <a href="/">Back to start</a>
        </div>
      </section>
    );
  }

  const remoteAudio = meeting.participants.flatMap((participant) => participant.audio);
  // The own picture is mirrored like a mirror for the front camera only, never for the back one.
  const mirrorOwnCamera = meeting.cameraFacing !== 'environment';
  const ownCameraOverlay = (tile: TileView) =>
    tile.participant.isLocal && tile.kind === 'camera' && tile.media ? (
      <CameraSwitch meeting={meeting} session={session} canStart={canStart} />
    ) : undefined;

  async function copyLink() {
    try {
      await navigator.clipboard.writeText(inviteUrl);
      setCopied(true);
    } catch {
      setCopied(false);
    }
  }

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
      <div className="banners">
        <div aria-live="polite" className="status-line">
          {meeting.status === 'connecting' && <p>Connecting…</p>}
          {meeting.status === 'reconnecting' && (
            <p className="notice">Connection lost. Reconnecting…</p>
          )}
        </div>
        {!meeting.canPlayAudio && (
          <div className="notice" role="alert">
            <p>Your browser blocked sound from the meeting.</p>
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
          <p>The meeting is shown in the floating window.</p>
          <button type="button" onClick={floating.toggle}>
            Show the meeting here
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
          <button type="button" className="secondary show-all" onClick={backToGrid}>
            Show all
          </button>
        </div>
      )}
      {/* The only audio elements of the meeting, also while the floating view is open. */}
      {remoteAudio.map((media) => (
        <AudioSink key={media.id} media={media} />
      ))}
      {floating.support === 'video' && (
        <FloatingVideoSource media={videoTile?.media ?? null} videoRef={floating.videoRef} />
      )}
      {floating.container &&
        createPortal(
          <FloatingMeeting
            meeting={meeting}
            session={session}
            tile={tiles.find((tile) => tile.key === primaryKey) ?? null}
            canStart={canStart}
            mirrorOwnCamera={mirrorOwnCamera}
            announcement={announcement}
            onReturn={floating.returnToMeeting}
          />,
          floating.container,
        )}
      <div
        ref={controlsRef}
        className={controlsVisible ? 'controls' : 'controls hidden'}
        role="toolbar"
        aria-label="Meeting controls"
      >
        <div className="muted-hint-slot" role="status">
          {mutedHint && (
            <p className="muted-hint">
              <MicrophoneIcon off />
              You are muted. Others cannot hear you.
            </p>
          )}
        </div>
        <Toggle
          label="Microphone"
          icon={(on) => <MicrophoneIcon off={!on} />}
          on={meeting.microphoneOn}
          disabled={!meeting.microphoneOn && !canStart}
          onChange={(on) => void session.setMicrophone(on)}
        />
        <Toggle
          label="Camera"
          icon={(on) => <CameraIcon off={!on} />}
          on={meeting.cameraOn}
          disabled={!meeting.cameraOn && !canStart}
          onChange={(on) => void session.setCamera(on)}
        />
        <Toggle
          label="Share screen"
          icon={(on) => <ScreenShareIcon off={!on} />}
          on={meeting.screenOn}
          disabled={!meeting.screenOn && !canStart}
          onChange={(on) => void session.setScreenShare(on)}
        />
        <Toggle
          label="Sounds"
          icon={(on) => <BellIcon off={!on} />}
          on={sounds}
          disabled={false}
          onChange={(on) => {
            setSoundsEnabled(on);
            setSounds(on);
            if (on) unlockSounds();
          }}
        />
        <button
          type="button"
          className="icon-button"
          aria-label={copied ? 'Link copied' : 'Copy link'}
          title={copied ? 'Link copied' : 'Copy the invitation link'}
          onClick={() => void copyLink()}
        >
          {copied ? <CheckIcon /> : <LinkIcon />}
        </button>
        <button
          type="button"
          className={fullView ? 'icon-button toggle on' : 'icon-button'}
          aria-label="Full view"
          aria-pressed={fullView}
          title={fullView ? 'Exit full view (Esc)' : 'Full view: use the whole window'}
          onClick={() => setFullView((on) => !on)}
        >
          {fullView ? <CollapseIcon /> : <ExpandIcon />}
        </button>
        {floating.support !== 'none' && (
          <button
            type="button"
            className={floatingOpen ? 'icon-button toggle on' : 'icon-button'}
            aria-label="Floating view"
            aria-pressed={floatingOpen}
            aria-disabled={floating.phase === 'opening'}
            title={
              floatingOpen
                ? 'Close the floating view'
                : floating.support === 'document'
                  ? 'Floating view: the meeting in a small window on top of other windows'
                  : "Floating view: another participant's video in a small window on top"
            }
            onClick={floating.toggle}
          >
            <FloatingIcon />
          </button>
        )}
        <button
          type="button"
          className="icon-button danger"
          aria-label="Leave"
          title="Leave the meeting"
          onClick={() => void session.leave()}
        >
          <LeaveIcon />
        </button>
      </div>
    </section>
  );
}

/** Switches the own camera from its picture, without another button in the controls: shown only
 * while the camera is on and another camera exists. One tap flips front/back on phones or moves to
 * the other camera; with three or more cameras it opens a short list. */
function CameraSwitch({
  meeting,
  session,
  canStart,
}: {
  meeting: MeetingSnapshot;
  session: MeetingSession;
  canStart: boolean;
}) {
  const [listOpen, setListOpen] = useState(false);
  // The list is fixed to the window (tiles clip their content), below the button or above it
  // when there is no room below.
  const [place, setPlace] = useState<CSSProperties>({});
  const setOpen = (value: boolean | ((open: boolean) => boolean)) => {
    const next = typeof value === 'function' ? value(listOpen) : value;
    const box = rootRef.current?.getBoundingClientRect();
    if (next && box) {
      const right = Math.max(8, window.innerWidth - box.right);
      setPlace(
        box.bottom + 220 > window.innerHeight && box.top > 220
          ? { right, bottom: window.innerHeight - box.top + 6 }
          : { right, top: box.bottom + 6 },
      );
    }
    setListOpen(next);
  };
  const rootRef = useRef<HTMLDivElement>(null);
  const mode = cameraSwitchMode(meeting);
  // The list shows only while choosing is possible (closed when a camera goes away).
  const open = listOpen && mode === 'choose';

  // The list closes on a click elsewhere, and when switching is no longer possible.
  useEffect(() => {
    if (!open) return;
    const close = (event: PointerEvent) => {
      if (!rootRef.current?.contains(event.target as Node)) setListOpen(false);
    };
    document.addEventListener('pointerdown', close);
    return () => document.removeEventListener('pointerdown', close);
  }, [open]);

  if (mode === 'none') return null;
  const next = nextCamera(meeting);
  const label =
    mode === 'flip'
      ? meeting.cameraFacing === 'user'
        ? 'Switch to the back camera'
        : 'Switch to the front camera'
      : mode === 'next'
        ? `Switch camera to ${next?.label ?? 'the other camera'}`
        : 'Choose a camera';
  return (
    <div
      ref={rootRef}
      className="camera-switch"
      {...{ [wakeZoneAttribute]: '' }}
      onKeyDown={(event) => {
        if (event.key === 'Escape' && open) {
          event.stopPropagation();
          setOpen(false);
        }
      }}
    >
      <button
        type="button"
        className="camera-switch-button"
        aria-label={label}
        title={label}
        aria-disabled={!canStart}
        {...(mode === 'choose' ? { 'aria-expanded': open } : {})}
        onClick={() => {
          if (!canStart) return;
          if (mode === 'choose') setOpen((value) => !value);
          else void session.switchCamera();
        }}
      >
        <SwitchCameraIcon />
      </button>
      {open && (
        <ul
          className="camera-list"
          aria-label="Cameras"
          style={place}
          {...{ [wakeZoneAttribute]: '' }}
        >
          {meeting.cameras.map((camera) => {
            const current = camera.id === meeting.activeCameraId;
            return (
              <li key={camera.id}>
                <button
                  type="button"
                  aria-current={current ? 'true' : undefined}
                  aria-disabled={!canStart}
                  onClick={() => {
                    setOpen(false);
                    if (!current && canStart) void session.switchCamera(camera.id);
                  }}
                >
                  <span className="camera-list-check" aria-hidden="true">
                    {current && <CheckIcon />}
                  </span>
                  {camera.label}
                </button>
              </li>
            );
          })}
        </ul>
      )}
    </div>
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
