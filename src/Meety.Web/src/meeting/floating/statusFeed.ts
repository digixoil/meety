import { drawStatus, statusPicture, type MeetingStatus } from './statusPresentation';

/** The video the browser's player shows in place of the meeting (video Picture-in-Picture):
 * a small canvas with the meeting indicator, as a local video stream. It is drawn only when the
 * status changes, and a frame is sent only then (no loop, no timer). The stream never leaves the
 * page: it is not published, has no sound, and needs no camera, microphone or screen. */
export interface StatusFeed {
  readonly stream: MediaStream;
  /** Draws the status, and sends it as the next frame when it differs from the one shown. */
  show(status: MeetingStatus): void;
  /** Stops the stream; the feed is unusable afterwards. */
  stop(): void;
}

type CaptureTrack = MediaStreamTrack & { requestFrame?: () => void };

/** Whether this browser can make the indicator (canvas capture). */
export function canShowStatus(win: Window = window): boolean {
  const canvas = (win as Window & { HTMLCanvasElement?: typeof HTMLCanvasElement })
    .HTMLCanvasElement;
  return typeof canvas?.prototype.captureStream === 'function';
}

/** A new feed, or null when the browser cannot draw or capture the canvas. Where the browser
 * supports it, the stream runs at zero frames per second and each change asks for one frame;
 * elsewhere the browser sends a frame when the canvas changes. */
export function createStatusFeed(doc: Document = document): StatusFeed | null {
  const canvas = doc.createElement('canvas');
  canvas.width = statusPicture.width;
  canvas.height = statusPicture.height;
  let context: CanvasRenderingContext2D | null;
  let stream: MediaStream;
  try {
    context = canvas.getContext('2d', { alpha: false });
    if (!context || typeof canvas.captureStream !== 'function') return null;
    stream = canvas.captureStream(0);
    const track = stream.getVideoTracks()[0] as CaptureTrack | undefined;
    if (typeof track?.requestFrame !== 'function') {
      // Without explicit frames a zero-rate stream would never send one.
      for (const each of stream.getTracks()) each.stop();
      stream = canvas.captureStream();
    }
  } catch {
    return null;
  }
  const track = stream.getVideoTracks()[0] as CaptureTrack | undefined;
  if (!track) return null;
  const draw = context;
  let shown = '';
  let stopped = false;
  return {
    stream,
    show(status) {
      const key = `${status.kind}|${status.title}|${status.detail}`;
      if (stopped || key === shown) return;
      shown = key;
      drawStatus(draw, status);
      track.requestFrame?.();
    },
    stop() {
      stopped = true;
      for (const each of stream.getTracks()) each.stop();
    },
  };
}
