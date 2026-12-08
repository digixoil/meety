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
  it('counts everyone in the meeting, says waiting while alone, and never names anyone', () => {
    expect(meetingStatus({ status: 'connected', participants: [me] })).toEqual({
      kind: 'waiting',
      people: 1,
      label: 'Waiting',
    });
    expect(meetingStatus({ status: 'connected', participants: [me, bob] })).toEqual({
      kind: 'ongoing',
      people: 2,
      label: 'In meeting',
    });
    const three = meetingStatus({ status: 'connected', participants: [me, bob, cid] });
    expect(three).toMatchObject({ kind: 'ongoing', people: 3 });
    expect(JSON.stringify(three)).not.toMatch(/Alice|Bob|Cid/u);
  });

  it('shows no number while connecting or reconnecting, and only "open" when the state is not known', () => {
    expect(meetingStatus({ status: 'connecting', participants: [] })).toEqual({
      kind: 'connecting',
      people: null,
      label: 'Connecting…',
    });
    expect(meetingStatus({ status: 'reconnecting', participants: [me, bob] })).toEqual({
      kind: 'reconnecting',
      people: null,
      label: 'Reconnecting…',
    });
    expect(meetingStatus({ status: 'disconnected', participants: [] })).toEqual({
      kind: 'open',
      people: null,
      label: 'Meeting open',
    });
  });
});

describe('drawStatus', () => {
  it('draws the number of people and the state on the whole picture, nothing else', () => {
    const { context, texts } = recordingContext();
    drawStatus(context, meetingStatus({ status: 'connected', participants: [me, bob, cid] }));
    expect(texts.map((each) => each.text)).toEqual(['3', 'In meeting']);
    expect(texts[0]?.font).toMatch(/ 172px /u);
    expect(context.fillRect).toHaveBeenCalledWith(0, 0, statusPicture.width, statusPicture.height);
  });

  it('draws only the state when the number is not known', () => {
    const { context, texts } = recordingContext();
    drawStatus(context, meetingStatus({ status: 'reconnecting', participants: [me, bob] }));
    expect(texts.map((each) => each.text)).toEqual(['Reconnecting…']);
  });

  it('makes long text smaller so it fits the picture', () => {
    const { context, texts } = recordingContext();
    drawStatus(context, {
      kind: 'open',
      people: null,
      label: 'A very long status line that would not fit',
    });
    const label = texts[0];
    expect(label?.font).not.toMatch(/ 44px /u);
    context.font = label?.font ?? '';
    expect(context.measureText(label?.text ?? '').width).toBeLessThanOrEqual(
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
    expect(recording.context.fillText).toHaveBeenCalledTimes(2);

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
    expect(recording.texts.filter((each) => each.text === 'Waiting')).toHaveLength(3);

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
