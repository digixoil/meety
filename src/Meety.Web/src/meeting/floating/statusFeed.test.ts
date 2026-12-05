import { participant } from '../fakeSession';
import { canShowStatus, createStatusFeed } from './statusFeed';
import { drawStatus, meetingStatus, statusPicture, type StatusCanvas } from './statusPresentation';

const me = participant({ id: 'me', name: 'Alice Private', isLocal: true });
const bob = participant({ id: 'bob', name: 'Bob Secret' });
const cid = participant({ id: 'cid', name: 'Cid Hidden' });

/** A 2D context that records the text it draws; every character is 10 px wide. */
function recordingContext() {
  const texts: { text: string; font: string }[] = [];
  const context = {
    fillStyle: '',
    strokeStyle: '',
    lineWidth: 1,
    lineCap: 'butt',
    lineJoin: 'miter',
    font: '',
    textBaseline: 'alphabetic',
    fillRect: vi.fn(),
    fillText: vi.fn((text: string) => texts.push({ text, font: context.font })),
    measureText: (text: string) => ({
      width: text.length * (parseInt(/(\d+)px/u.exec(context.font)?.[1] ?? '10', 10) / 2),
    }),
    beginPath: vi.fn(),
    arc: vi.fn(),
    fill: vi.fn(),
    moveTo: vi.fn(),
    lineTo: vi.fn(),
    bezierCurveTo: vi.fn(),
    stroke: vi.fn(),
    save: vi.fn(),
    restore: vi.fn(),
    translate: vi.fn(),
    scale: vi.fn(),
  };
  return { context: context as unknown as StatusCanvas & typeof context, texts };
}

describe('meetingStatus', () => {
  it('says waiting while alone, in progress with others, and never names anyone', () => {
    expect(meetingStatus({ status: 'connected', participants: [me] })).toEqual({
      kind: 'waiting',
      title: 'Waiting for others',
      detail: 'Meeting open in Meety',
    });
    expect(meetingStatus({ status: 'connected', participants: [me, bob] })).toMatchObject({
      kind: 'ongoing',
      detail: 'With 1 other person',
    });
    const two = meetingStatus({ status: 'connected', participants: [me, bob, cid] });
    expect(two).toMatchObject({ kind: 'ongoing', detail: 'With 2 other people' });
    expect(JSON.stringify(two)).not.toMatch(/Alice|Bob|Cid/u);
  });

  it('says connecting and reconnecting, and only "open" when the state is not known', () => {
    expect(meetingStatus({ status: 'connecting', participants: [] }).kind).toBe('connecting');
    expect(meetingStatus({ status: 'reconnecting', participants: [me, bob] })).toMatchObject({
      kind: 'reconnecting',
      title: 'Reconnecting…',
    });
    expect(meetingStatus({ status: 'disconnected', participants: [] })).toMatchObject({
      kind: 'open',
      title: 'Meeting open',
      detail: 'Return to Meety',
    });
  });
});

describe('drawStatus', () => {
  it('draws the brand, the status and its detail on the whole picture', () => {
    const { context, texts } = recordingContext();
    drawStatus(context, meetingStatus({ status: 'connected', participants: [me] }));
    expect(texts.map((each) => each.text)).toEqual([
      'Meety',
      'Waiting for others',
      'Meeting open in Meety',
    ]);
    expect(context.fillRect).toHaveBeenCalledWith(0, 0, statusPicture.width, statusPicture.height);
  });

  it('makes long text smaller so it fits the picture', () => {
    const { context, texts } = recordingContext();
    drawStatus(context, {
      kind: 'open',
      title: 'A very long status line that would not fit',
      detail: 'x',
    });
    const title = texts[1];
    expect(title?.font).not.toMatch(/ 40px /u);
    context.font = title?.font ?? '';
    expect(context.measureText(title?.text ?? '').width).toBeLessThanOrEqual(
      statusPicture.width - 64,
    );
  });
});

describe('createStatusFeed', () => {
  function fakeCanvasDocument({ requestFrame = true, capture = true, context = true } = {}) {
    const recording = recordingContext();
    const track = {
      kind: 'video',
      stop: vi.fn(),
      ...(requestFrame ? { requestFrame: vi.fn() } : {}),
    };
    const stream = { getVideoTracks: () => [track], getTracks: () => [track] };
    const canvas = {
      width: 0,
      height: 0,
      getContext: vi.fn(() => (context ? recording.context : null)),
      ...(capture ? { captureStream: vi.fn(() => stream) } : {}),
    };
    const doc = { createElement: vi.fn(() => canvas) } as unknown as Document;
    return { doc, canvas, track, recording };
  }
  const waiting = meetingStatus({ status: 'connected', participants: [me] });
  const ongoing = meetingStatus({ status: 'connected', participants: [me, bob] });

  it('makes a small 16:9 picture at zero frames per second and sends a frame only for a change', () => {
    const { doc, canvas, track, recording } = fakeCanvasDocument();
    const feed = createStatusFeed(doc);

    expect(canvas).toMatchObject({ width: 480, height: 270 });
    expect(canvas.captureStream).toHaveBeenCalledWith(0);
    feed?.show(waiting);
    feed?.show(waiting);
    feed?.show({ ...waiting });
    expect(track.requestFrame).toHaveBeenCalledTimes(1);
    expect(recording.context.fillText).toHaveBeenCalledTimes(3);

    feed?.show(ongoing);
    expect(track.requestFrame).toHaveBeenCalledTimes(2);
  });

  it('sends the shown picture again on refresh, and nothing before a first status or after stopping', () => {
    const { doc, track, recording } = fakeCanvasDocument();
    const feed = createStatusFeed(doc);
    feed?.refresh();
    expect(track.requestFrame).not.toHaveBeenCalled();

    feed?.show(waiting);
    feed?.refresh();
    feed?.refresh();
    expect(track.requestFrame).toHaveBeenCalledTimes(3);
    expect(recording.texts.filter((each) => each.text === 'Waiting for others')).toHaveLength(3);

    feed?.stop();
    feed?.refresh();
    expect(track.requestFrame).toHaveBeenCalledTimes(3);
  });

  it('lets the browser send frames on change where it cannot be asked for one', () => {
    const { doc, canvas, track } = fakeCanvasDocument({ requestFrame: false });
    const feed = createStatusFeed(doc);
    expect(feed).not.toBeNull();
    // The zero-rate stream is stopped and replaced by one that follows the canvas.
    expect(track.stop).toHaveBeenCalledTimes(1);
    expect(canvas.captureStream).toHaveBeenLastCalledWith();
  });

  it('stops its stream, and draws nothing afterwards', () => {
    const { doc, track, recording } = fakeCanvasDocument();
    const feed = createStatusFeed(doc);
    feed?.stop();
    expect(track.stop).toHaveBeenCalledTimes(1);
    feed?.show(waiting);
    expect(recording.context.fillText).not.toHaveBeenCalled();
    expect(track.requestFrame).not.toHaveBeenCalled();
  });

  it('is not made without canvas capture or a 2D context, or when capture fails', () => {
    expect(createStatusFeed(fakeCanvasDocument({ capture: false }).doc)).toBeNull();
    expect(createStatusFeed(fakeCanvasDocument({ context: false }).doc)).toBeNull();
    const failing = fakeCanvasDocument();
    failing.canvas.captureStream = vi.fn(() => {
      throw new Error('not allowed');
    });
    expect(createStatusFeed(failing.doc)).toBeNull();
  });

  it('is offered only where canvas capture exists', () => {
    class Canvas {
      captureStream() {}
    }
    expect(canShowStatus({ HTMLCanvasElement: Canvas } as unknown as Window)).toBe(true);
    expect(canShowStatus({ HTMLCanvasElement: { prototype: {} } } as unknown as Window)).toBe(
      false,
    );
    expect(canShowStatus({} as Window)).toBe(false);
  });
});
