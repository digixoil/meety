import { useEffect, type RefObject } from 'react';
import { CloseIcon, ReturnIcon } from '../Icons';
import type { TileView } from '../layout';
import { Tile } from '../MeetingParts';
import type { MediaRef, MeetingSession, MeetingSnapshot } from '../session';

/** The meeting in the floating window (Document Picture-in-Picture, computers): the other
 * participants' tiles one below the other, all as wide as the window, and two small buttons that
 * show on pointer or keyboard focus: back to the meeting window, and close the floating view.
 * The meeting's controls stay in the meeting window. It is rendered by the meeting view into the
 * window (a portal), with the same snapshot and session: it never connects or leaves, and it
 * plays no audio (the meeting view keeps the one set of audio elements). */
export function FloatingMeeting({
  meeting,
  session,
  tiles,
  announcement,
  onReturn,
  onClose,
}: {
  meeting: MeetingSnapshot;
  session: MeetingSession;
  tiles: TileView[];
  /** The meeting's screen reader announcements: here, not in the meeting view, while open. */
  announcement: string;
  onReturn: () => void;
  onClose: () => void;
}) {
  const status =
    meeting.status === 'connecting'
      ? 'Connecting…'
      : meeting.status === 'reconnecting'
        ? 'Connection lost. Reconnecting…'
        : null;
  return (
    <section className="floating" aria-label="Meeting">
      <h1 className="visually-hidden">Meety: floating view</h1>
      <p className="visually-hidden" aria-live="polite">
        {announcement}
      </p>
      <div className="floating-banners">
        <p className="floating-status" aria-live="polite">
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
      </div>
      {tiles.length > 0 ? (
        <ul className="floating-tiles" aria-label="Participants">
          {tiles.map((tile) => (
            <Tile key={tile.key} tile={tile} />
          ))}
        </ul>
      ) : (
        <p className="floating-empty">No one else is here yet.</p>
      )}
      <div className="floating-actions" role="toolbar" aria-label="Floating view">
        <button
          type="button"
          className="icon-button"
          aria-label="Back to the meeting"
          title="Back to the meeting"
          onClick={onReturn}
        >
          <ReturnIcon />
        </button>
        <button
          type="button"
          className="icon-button"
          aria-label="Close floating view"
          title="Close floating view"
          onClick={onClose}
        >
          <CloseIcon />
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
