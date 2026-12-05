import { useEffect, useEffectEvent, useRef, type RefObject } from 'react';
import { createStatusFeed, type StatusFeed } from './statusFeed';
import type { MeetingStatus } from './statusPresentation';

/** The element the browser's video player shows (video Picture-in-Picture: phones, Safari): the
 * meeting indicator, kept out of sight in the meeting page. It exists while the meeting view
 * shows a running meeting, so the player can open at once from a click (browsers require the
 * click, and a video with a first picture). Its stream is made here and stopped when the element
 * goes; it shows no participant's video and plays no sound. */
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
