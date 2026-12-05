import { useEffect, type RefObject } from 'react';
import { CameraIcon, LeaveIcon, MicrophoneIcon, ReturnIcon, ScreenShareIcon } from '../Icons';
import type { TileView } from '../layout';
import { Tile, Toggle } from '../MeetingParts';
import type { MediaRef, MeetingSession, MeetingSnapshot } from '../session';

/** The compact meeting in the floating window (Document Picture-in-Picture). It is rendered by
 * the meeting view into the window (a portal), with the same snapshot and the same session: it
 * never connects or leaves on its own, and it plays no audio (the meeting view keeps the one set
 * of audio elements). Controls: microphone, camera, screen share, back to the meeting, leave. */
export function FloatingMeeting({
  meeting,
  session,
  tile,
  canStart,
  mirrorOwnCamera,
  announcement,
  onReturn,
}: {
  meeting: MeetingSnapshot;
  session: MeetingSession;
  tile: TileView | null;
  canStart: boolean;
  mirrorOwnCamera: boolean;
  /** The meeting's screen reader announcements: here, not in the meeting view, while open. */
  announcement: string;
  onReturn: () => void;
}) {
  const count = meeting.participants.length;
  const status =
    meeting.status === 'connecting'
      ? 'Connecting…'
      : meeting.status === 'reconnecting'
        ? 'Connection lost. Reconnecting…'
        : `${count} ${count === 1 ? 'participant' : 'participants'}`;
  return (
    <section className="floating" aria-label="Meeting">
      <h1 className="visually-hidden">Meety: floating view</h1>
      <p className="visually-hidden" aria-live="polite">
        {announcement}
      </p>
      <p
        className={meeting.status === 'reconnecting' ? 'floating-status notice' : 'floating-status'}
        aria-live="polite"
      >
        {status}
      </p>
      {!meeting.canPlayAudio && (
        <div className="floating-notice" role="alert">
          <p>Sound from the meeting is blocked.</p>
          <button type="button" onClick={() => void session.startAudio()}>
            Turn on sound
          </button>
        </div>
      )}
      {meeting.deviceError && (
        <div className="floating-notice" role="alert">
          <p>{meeting.deviceError}</p>
          <button type="button" className="secondary" onClick={() => session.clearDeviceError()}>
            Dismiss
          </button>
        </div>
      )}
      <div className="floating-stage">
        {tile ? (
          <Tile tile={tile} as="div" mirrorOwnCamera={mirrorOwnCamera} />
        ) : (
          <p className="floating-empty">No one else is here yet.</p>
        )}
      </div>
      <div className="controls" role="toolbar" aria-label="Meeting controls">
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
        <button
          type="button"
          className="icon-button"
          aria-label="Back to the meeting window"
          title="Back to the meeting window"
          onClick={onReturn}
        >
          <ReturnIcon />
        </button>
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

/** The element the browser's video player shows (video Picture-in-Picture): kept out of sight
 * in the meeting page and attached to one remote video. It stays 1×1 pixel while the player is
 * closed, so it does not raise the video quality the meeting receives; while open it takes the
 * player's size, from which the media server chooses the quality. Muted: sound plays from the
 * meeting's own audio elements. */
export function FloatingVideoSource({
  media,
  videoRef,
}: {
  media: MediaRef | null;
  videoRef: RefObject<HTMLVideoElement | null>;
}) {
  useEffect(() => {
    const element = videoRef.current;
    return element && media ? media.attach(element) : undefined;
  }, [media, videoRef]);

  useEffect(() => {
    const element = videoRef.current;
    if (!element) return;
    let player: (EventTarget & { width: number; height: number }) | null = null;
    const fit = () => {
      if (!player) return;
      element.style.width = `${player.width}px`;
      element.style.height = `${player.height}px`;
    };
    const onEnter = (event: Event) => {
      player =
        (event as Event & { pictureInPictureWindow?: typeof player }).pictureInPictureWindow ??
        null;
      player?.addEventListener('resize', fit);
      fit();
    };
    const onLeave = () => {
      player?.removeEventListener('resize', fit);
      player = null;
      element.style.width = '';
      element.style.height = '';
    };
    element.addEventListener('enterpictureinpicture', onEnter);
    element.addEventListener('leavepictureinpicture', onLeave);
    return () => {
      element.removeEventListener('enterpictureinpicture', onEnter);
      element.removeEventListener('leavepictureinpicture', onLeave);
      onLeave();
    };
  }, [videoRef]);

  return (
    <video
      ref={videoRef}
      className="floating-source"
      autoPlay
      playsInline
      muted
      aria-hidden="true"
      tabIndex={-1}
    />
  );
}
