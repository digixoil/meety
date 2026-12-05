import { useEffect, useEffectEvent, useRef, type RefObject } from 'react';
import { createStatusFeed, type StatusFeed } from './statusFeed';
import type { MeetingStatus } from './statusPresentation';

/** The element the browser's video player shows (video Picture-in-Picture: phones, Safari): the
 * meeting indicator, kept out of sight in the meeting page. It exists while the meeting view
 * shows a running meeting, so the player can open at once from a click (browsers require the
 * click, and a video with a first picture). Its stream is made here and stopped when the element
 * goes; it shows no participant's video and plays no sound. */
/** How often the open player gets the picture again. */
const refreshWhileOpenMs = 1000;

export function FloatingStatusSource({
  status,
  videoRef,
}: {
  status: MeetingStatus;
  videoRef: RefObject<HTMLVideoElement | null>;
}) {
  const feed = useRef<StatusFeed | null>(null);
  const showCurrent = useEffectEvent((target: StatusFeed) => target.show(status));

  useEffect(() => {
    const element = videoRef.current;
    const created = element ? createStatusFeed(element.ownerDocument) : null;
    if (!element || !created) return;
    feed.current = created;
    showCurrent(created); // the first picture, before anyone opens the player
    element.srcObject = created.stream; // autoplay: muted video needs no click
    return () => {
      feed.current = null;
      created.stop();
      element.srcObject = null;
    };
  }, [videoRef]);

  useEffect(() => {
    feed.current?.show(status);
  }, [status]);

  // While the browser's player shows it: the picture again at once and every second (some
  // players show black after opening when no new frame arrives), and when the player resizes.
  // Nothing runs while the player is closed.
  useEffect(() => {
    const element = videoRef.current;
    if (!element) return;
    let timer: ReturnType<typeof setInterval> | undefined;
    let player: EventTarget | null = null;
    const refresh = () => feed.current?.refresh();
    const onLeave = () => {
      clearInterval(timer);
      timer = undefined;
      player?.removeEventListener('resize', refresh);
      player = null;
    };
    const onEnter = (event: Event) => {
      onLeave();
      refresh();
      timer = setInterval(refresh, refreshWhileOpenMs);
      player =
        (event as Event & { pictureInPictureWindow?: EventTarget }).pictureInPictureWindow ?? null;
      player?.addEventListener('resize', refresh);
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
      data-status={status.kind}
      autoPlay
      playsInline
      muted
      aria-hidden="true"
      tabIndex={-1}
    />
  );
}
