import { useEffect, useRef, useState, type RefObject } from 'react';
import { CloseIcon, ReturnIcon } from '../Icons';
import type { TileView } from '../layout';
import { Tile } from '../MeetingParts';
import type { MediaRef, MeetingSession, MeetingSnapshot, VideoPresentation } from '../session';
import { croppedFeed, type CroppedFeed } from './videoFeed';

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

/** The element the browser's video player shows (video Picture-in-Picture), kept out of sight
 * in the meeting page and fed with one remote video. Where the browser can (Chromium, also on
 * Android) the video is cropped to 16:9 (`croppedFeed`): the player keeps one shape when it moves
 * to another video and a portrait picture is not stretched; the media server is told the player's
 * size and that it is visible, also while the page is hidden. Elsewhere the track is attached as
 * it is; the element then stays 1×1 pixel while the player is closed (so it does not raise the
 * video quality) and takes the player's size while open. Muted: sound plays from the meeting's
 * own audio elements. */
export function FloatingVideoSource({
  media,
  name,
  videoRef,
}: {
  media: MediaRef | null;
  /** Whose video it is (a data attribute: the element itself is hidden from assistive technology). */
  name: string | null;
  videoRef: RefObject<HTMLVideoElement | null>;
}) {
  const [cropping] = useState(canCrop);
  const feed = useRef<CroppedFeed | null>(null);

  // The cropped feed lives as long as the element.
  useEffect(() => {
    const element = videoRef.current;
    const created = cropping ? croppedFeed() : null;
    if (!element || !created) return;
    feed.current = created;
    element.srcObject = new MediaStream([created.track]);
    return () => {
      feed.current = null;
      created.stop();
      element.srcObject = null;
    };
  }, [cropping, videoRef]);

  useEffect(() => {
    const element = videoRef.current;
    if (!element || !media) return;
    const current = feed.current;
    if (current && media.source) {
      const source = media.source;
      current.setSource(source.track());
      const view = playerView(element);
      const stopReporting = source.observe(view);
      return () => {
        stopReporting();
        current.setSource(null);
      };
    }
    return media.attach(element);
  }, [media, videoRef]);

  // Without the cropped feed: the element takes the player's size while open.
  useEffect(() => {
    const element = videoRef.current;
    if (!element || cropping) return;
    let player: PlayerWindow | null = null;
    const fit = () => {
      if (!player) return;
      element.style.width = `${player.width}px`;
      element.style.height = `${player.height}px`;
    };
    const onEnter = (event: Event) => {
      player = playerWindowOf(event);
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
  }, [cropping, videoRef]);

  return (
    <video
      ref={videoRef}
      className="floating-source"
      data-shows={name ?? undefined}
      autoPlay
      playsInline
      muted
      aria-hidden="true"
      tabIndex={-1}
    />
  );
}

type PlayerWindow = EventTarget & { width: number; height: number };

function playerWindowOf(event: Event): PlayerWindow | null {
  return (
    (event as Event & { pictureInPictureWindow?: PlayerWindow }).pictureInPictureWindow ?? null
  );
}

function canCrop(): boolean {
  const apis = window as unknown as Record<string, unknown>;
  return !!apis.MediaStreamTrackProcessor && !!apis.MediaStreamTrackGenerator && !!apis.VideoFrame;
}

/** The player as a view of the remote video for the media server's quality selection: visible
 * while it is the browser's floating player (also while the page is hidden), at the player's
 * size; invisible and 0×0 while closed. */
function playerView(element: HTMLVideoElement): VideoPresentation {
  let player: PlayerWindow | null = null;
  const shown = () => element.ownerDocument.pictureInPictureElement === element;
  const view: VideoPresentation = {
    element,
    visibilityChangedAt: 0,
    width: () => player?.width ?? 0,
    height: () => player?.height ?? 0,
    get visible() {
      return shown();
    },
    get pictureInPicture() {
      return shown();
    },
    observe() {
      element.addEventListener('enterpictureinpicture', onEnter);
      element.addEventListener('leavepictureinpicture', onLeave);
    },
    stopObserving() {
      element.removeEventListener('enterpictureinpicture', onEnter);
      element.removeEventListener('leavepictureinpicture', onLeave);
      player?.removeEventListener('resize', onResize);
      player = null;
    },
  };
  function onResize() {
    view.handleResize?.();
  }
  function changed() {
    view.visibilityChangedAt = Date.now();
    view.handleVisibilityChanged?.();
    view.handleResize?.();
  }
  function onEnter(event: Event) {
    player = playerWindowOf(event);
    player?.addEventListener('resize', onResize);
    changed();
  }
  function onLeave() {
    player?.removeEventListener('resize', onResize);
    player = null;
    changed();
  }
  return view;
}
