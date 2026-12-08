import type { MeetingSnapshot } from '../session';

/** What the floating meeting indicator says (browsers with only the video player: phones,
 * Safari). It tells that a meeting is open in Meety and how many people are in it, never who: no
 * names, no link. It says only what the page knows; it does not claim that sound or video still
 * flow. */
export interface MeetingStatus {
  kind: 'ongoing' | 'waiting' | 'connecting' | 'reconnecting' | 'open';
  /** Everyone in the meeting, the visitor included; null when not connected (not known). */
  people: number | null;
  /** One or two words for the state. */
  label: string;
}

export function meetingStatus(
  meeting: Pick<MeetingSnapshot, 'status' | 'participants'>,
): MeetingStatus {
  switch (meeting.status) {
    case 'connecting':
      return { kind: 'connecting', people: null, label: 'Connecting…' };
    case 'reconnecting':
      return { kind: 'reconnecting', people: null, label: 'Reconnecting…' };
    case 'connected': {
      const others = meeting.participants.filter((participant) => !participant.isLocal).length;
      return others === 0
        ? { kind: 'waiting', people: 1, label: 'Waiting' }
        : { kind: 'ongoing', people: others + 1, label: 'In meeting' };
    }
    default:
      return { kind: 'open', people: null, label: 'Meeting open' };
  }
}

/** The fixed picture size of the indicator: 16:9, small (the browser scales it to its player). */
export const statusPicture = { width: 480, height: 270 } as const;

/** The parts of a 2D canvas context the drawing uses (a real one, or a test stand-in). */
export type StatusCanvas = Pick<
  CanvasRenderingContext2D,
  | 'fillStyle'
  | 'strokeStyle'
  | 'lineWidth'
  | 'lineCap'
  | 'lineJoin'
  | 'font'
  | 'textBaseline'
  | 'fillRect'
  | 'fillText'
  | 'measureText'
  | 'beginPath'
  | 'arc'
  | 'fill'
  | 'moveTo'
  | 'lineTo'
  | 'bezierCurveTo'
  | 'stroke'
  | 'save'
  | 'restore'
  | 'translate'
  | 'scale'
>;

const colors = {
  background: '#102b3b',
  number: '#ffffff',
  label: '#ccfbf1',
  dot: {
    ongoing: '#2dd4bf',
    waiting: '#99f6e4',
    connecting: '#99f6e4',
    reconnecting: '#fbbf24',
    open: '#99f6e4',
  },
} as const;
const font = 'system-ui, -apple-system, "Segoe UI", Roboto, sans-serif';

/** Draws the indicator, made to be read at a glance in a small player: the brand symbol (two
 * people) with the number of people in large type beside it, and below a coloured dot with the
 * state in one or two words. Without a number the symbol stands alone. One still picture; nothing
 * moves. */
export function drawStatus(context: StatusCanvas, status: MeetingStatus) {
  const { width, height } = statusPicture;
  context.fillStyle = colors.background;
  context.fillRect(0, 0, width, height);

  // The symbol and the number, centred together above the state line.
  const symbol = 140;
  const gap = 20;
  const middle = 106;
  const number = status.people === null ? '' : String(status.people);
  let numberWidth = 0;
  if (number) {
    fitText(context, number, 800, 172, width - 64 - symbol - gap);
    numberWidth = context.measureText(number).width;
  }
  const groupWidth = symbol + (number ? gap + numberWidth : 0);
  const left = (width - groupWidth) / 2;
  context.save();
  context.translate(left, middle - symbol / 2);
  context.scale(symbol / 120, symbol / 120);
  drawSymbol(context);
  context.restore();
  if (number) {
    context.fillStyle = colors.number;
    context.textBaseline = 'middle';
    context.fillText(number, left + symbol + gap, middle + 6);
  }

  // The state: a dot in the state's colour and the words, centred.
  const dot = 12;
  const dotGap = 16;
  fitText(context, status.label, 600, 44, width - 64 - 2 * dot - dotGap);
  const labelWidth = context.measureText(status.label).width;
  const lineLeft = (width - (2 * dot + dotGap + labelWidth)) / 2;
  const line = height - 42;
  context.fillStyle = colors.dot[status.kind];
  context.beginPath();
  context.arc(lineLeft + dot, line, dot, 0, Math.PI * 2);
  context.fill();
  context.fillStyle = colors.label;
  context.textBaseline = 'middle';
  context.fillText(status.label, lineLeft + 2 * dot + dotGap, line);
}

/** Sets the largest font up to `size` with which `text` fits into `room`. */
function fitText(context: StatusCanvas, text: string, weight: number, size: number, room: number) {
  for (let current = size; current >= 14; current -= 2) {
    context.font = `${weight} ${current}px ${font}`;
    if (context.measureText(text).width <= room) return;
  }
}

/** The brand symbol (two people forming an M), as in the logo, in a 120×120 box. */
function drawSymbol(context: StatusCanvas) {
  const person = (headX: number, color: string, side: 1 | -1) => {
    context.fillStyle = color;
    context.beginPath();
    context.arc(headX, 24, 13, 0, Math.PI * 2);
    context.fill();
    const x = (value: number) => 60 + side * (value - 60);
    context.strokeStyle = color;
    context.lineWidth = 18;
    context.lineCap = 'round';
    context.lineJoin = 'round';
    context.beginPath();
    context.moveTo(x(16), 98);
    context.lineTo(x(16), 76);
    context.bezierCurveTo(x(16), 57, x(27), 48, x(40), 48);
    context.bezierCurveTo(x(49), 48, x(55), 54, 60, 61);
    context.stroke();
  };
  person(35, '#2dd4bf', 1);
  person(85, '#99f6e4', -1);
}
