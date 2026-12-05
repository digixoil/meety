/** The picture of the browser's floating player (video Picture-in-Picture): remote video cropped
 * around its middle to one shape (16:9), like the tiles of the floating window, so the player
 * keeps its shape when it moves to another participant's video or a phone turns, and a portrait
 * picture is not shown stretched. Cropping a frame only narrows its visible area (no drawing, no
 * re-encoding). One generated track for the player's whole life; switching videos changes only
 * what feeds it, so the open player is never disturbed.
 *
 * Needs the Chromium frame APIs (MediaStreamTrackProcessor and MediaStreamTrackGenerator, also on
 * Android); elsewhere `croppedFeed` returns null and the player shows the video as it is. */

export const floatingAspect = 16 / 9;

export interface Rect {
  x: number;
  y: number;
  width: number;
  height: number;
}

/** The middle part of a `width`×`height` picture with the given aspect, on even pixel
 * positions and sizes (required for the usual 4:2:0 frames). */
export function cropRect(width: number, height: number, aspect = floatingAspect): Rect {
  const even = (value: number) => Math.floor(value / 2) * 2;
  if (width / height > aspect) {
    const cropWidth = Math.max(2, even(height * aspect));
    return { x: even((width - cropWidth) / 2), y: 0, width: cropWidth, height: even(height) };
  }
  const cropHeight = Math.max(2, even(width / aspect));
  return { x: 0, y: even((height - cropHeight) / 2), width: even(width), height: cropHeight };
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
}

export interface CroppedFeed {
  /** The generated track to show (the player's srcObject). */
  readonly track: MediaStreamTrack;
  /** The video to show; null shows nothing new (the last picture stays). */
  setSource(source: MediaStreamTrack | null): void;
  stop(): void;
}

export function croppedFeed(win: Window = window): CroppedFeed | null {
  const apis = win as unknown as Partial<FrameApis>;
  if (!apis.MediaStreamTrackProcessor || !apis.MediaStreamTrackGenerator || !apis.VideoFrame) {
    return null;
  }
  const { MediaStreamTrackProcessor, VideoFrame: Frame } = apis as FrameApis;
  const generator = new apis.MediaStreamTrackGenerator({ kind: 'video' });
  const writer = generator.writable.getWriter();
  let feeding = 0;
  let stopped = false;
  let input: { clone: MediaStreamTrack; reader: FrameReader } | null = null;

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
      if (id !== feeding) {
        frame.close();
        return;
      }
      let output: VideoFrame;
      try {
        const area = cropRect(frame.displayWidth, frame.displayHeight);
        output = new Frame(frame, {
          visibleRect: area,
          displayWidth: area.width,
          displayHeight: area.height,
        });
        frame.close();
      } catch {
        output = frame; // A frame that cannot be cropped is shown whole.
      }
      try {
        await writer.write(output); // The generator takes and closes the frame.
      } catch {
        output.close();
        return;
      }
    }
  }

  return {
    track: generator,
    setSource(source) {
      feeding += 1;
      release();
      if (stopped || !source || source.readyState !== 'live') return;
      const clone = source.clone();
      const reader = new MediaStreamTrackProcessor({ track: clone }).readable.getReader();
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
