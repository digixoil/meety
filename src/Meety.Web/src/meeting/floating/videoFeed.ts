/** The picture of the browser's floating player (video Picture-in-Picture): remote video drawn
 * into one fixed picture size (16:9), cropped around its middle, like the tiles of the floating
 * window. The player's video never changes size or shape, whichever participant it shows, at
 * whatever quality the video arrives, portrait or landscape, so the browser keeps the floating
 * window's size (Android resizes the window when the video's shape changes) and a portrait
 * picture is not stretched. One generated track for the player's whole life; switching videos
 * changes only what feeds it, so the open player is never disturbed.
 *
 * Drawing (not narrowing the frame's visible area) also covers frames from hardware decoders,
 * whose coded size is larger than the picture, and frames carrying a rotation, which drawing
 * applies. Needs the Chromium frame APIs (MediaStreamTrackProcessor and
 * MediaStreamTrackGenerator, also on Android) and OffscreenCanvas; elsewhere `croppedFeed`
 * returns null and the player shows the video as it is. */

/** The player's picture: 16:9, sharp enough for a floating window on a phone's screen. */
export const floatingPicture = { width: 960, height: 540 } as const;

export interface Rect {
  x: number;
  y: number;
  width: number;
  height: number;
}

/** Where to draw a `width`×`height` picture so it covers the target with its middle, keeping
 * its shape (the parts outside the target are cut off). */
export function coverRect(
  width: number,
  height: number,
  target: { width: number; height: number } = floatingPicture,
): Rect {
  const scale = Math.max(target.width / width, target.height / height);
  const drawnWidth = width * scale;
  const drawnHeight = height * scale;
  return {
    x: (target.width - drawnWidth) / 2,
    y: (target.height - drawnHeight) / 2,
    width: drawnWidth,
    height: drawnHeight,
  };
}

interface FrameReader {
  read(): Promise<{ value?: VideoFrame; done: boolean }>;
  cancel(): Promise<void>;
}

interface FrameApis {
  MediaStreamTrackProcessor: new (init: { track: MediaStreamTrack }) => {
    readable: { getReader(): FrameReader };
  };
  MediaStreamTrackGenerator: new (init: { kind: 'video' }) => MediaStreamTrack & {
    writable: WritableStream<VideoFrame>;
  };
  VideoFrame: typeof VideoFrame;
  OffscreenCanvas: typeof OffscreenCanvas;
}

/** Whether the browser can make the player's picture. */
export function canMakePicture(win: Window = window): boolean {
  const apis = win as unknown as Partial<FrameApis>;
  return !!(
    apis.MediaStreamTrackProcessor &&
    apis.MediaStreamTrackGenerator &&
    apis.VideoFrame &&
    apis.OffscreenCanvas
  );
}

export interface CroppedFeed {
  /** The generated track to show (the player's srcObject). */
  readonly track: MediaStreamTrack;
  /** The video to show; null shows nothing new (the last picture stays). */
  setSource(source: MediaStreamTrack | null): void;
  stop(): void;
}

export function croppedFeed(win: Window = window): CroppedFeed | null {
  if (!canMakePicture(win)) return null;
  const apis = win as unknown as FrameApis;
  const canvas = new apis.OffscreenCanvas(floatingPicture.width, floatingPicture.height);
  const context = canvas.getContext('2d', { alpha: false });
  if (!context) return null;
  const generator = new apis.MediaStreamTrackGenerator({ kind: 'video' });
  const writer = generator.writable.getWriter();
  let feeding = 0;
  let stopped = false;
  let input: { clone: MediaStreamTrack; reader: FrameReader } | null = null;
  let last = 0;

  /** The canvas as the next frame (the generator takes and closes it). Time stamps keep rising
   * across switched videos. */
  const send = async () => {
    last = Math.max(last + 1, Math.round(performance.now() * 1000));
    const output = new apis.VideoFrame(canvas, { timestamp: last });
    try {
      await writer.write(output);
      return true;
    } catch {
      output.close();
      return false;
    }
  };

  const release = () => {
    if (!input) return;
    void input.reader.cancel().catch(() => undefined);
    // A clone of the remote track: stopping it never touches the meeting's own track.
    input.clone.stop();
    input = null;
  };

  async function pump(id: number, reader: FrameReader) {
    while (id === feeding) {
      let result: { value?: VideoFrame; done: boolean };
      try {
        result = await reader.read();
      } catch {
        return;
      }
      const frame = result.value;
      if (result.done || !frame) return;
      let drawn = false;
      if (id === feeding && frame.displayWidth > 0 && frame.displayHeight > 0) {
        try {
          const area = coverRect(frame.displayWidth, frame.displayHeight);
          context?.drawImage(frame, area.x, area.y, area.width, area.height);
          drawn = true;
        } catch {
          // A frame that cannot be drawn is skipped: the last picture stays.
        }
      }
      frame.close();
      if (drawn && !(await send())) return;
    }
  }

  // A dark first picture: the player has its size before the first frame of the video arrives.
  context.fillStyle = '#14161c';
  context.fillRect(0, 0, floatingPicture.width, floatingPicture.height);
  void send();

  return {
    track: generator,
    setSource(source) {
      feeding += 1;
      release();
      if (stopped || !source || source.readyState !== 'live') return;
      const clone = source.clone();
      const reader = new apis.MediaStreamTrackProcessor({ track: clone }).readable.getReader();
      input = { clone, reader };
      void pump(feeding, reader);
    },
    stop() {
      stopped = true;
      feeding += 1;
      release();
      void writer.close().catch(() => undefined);
      generator.stop();
    },
  };
}
