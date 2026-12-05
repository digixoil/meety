import type { MeetingSnapshot } from '../session';

/** What the floating meeting indicator says (browsers with only the video player: phones,
 * Safari). It tells that a meeting is open in Meety, never who is in it: no names, no link. It
 * says only what the page knows; it does not claim that sound or video still flow. */
export interface MeetingStatus {
  kind: 'ongoing' | 'waiting' | 'connecting' | 'reconnecting' | 'open';
  title: string;
  detail: string;
}

export function meetingStatus(
  meeting: Pick<MeetingSnapshot, 'status' | 'participants'>,
): MeetingStatus {
  switch (meeting.status) {
    case 'connecting':
      return { kind: 'connecting', title: 'Connecting…', detail: 'Return to Meety' };
    case 'reconnecting':
      return { kind: 'reconnecting', title: 'Reconnecting…', detail: 'Return to Meety' };
    case 'connected': {
      const others = meeting.participants.filter((participant) => !participant.isLocal).length;
      if (others === 0) {
        return { kind: 'waiting', title: 'Waiting for others', detail: 'Meeting open in Meety' };
      }
      return {
        kind: 'ongoing',
        title: 'Meeting in progress',
        detail: others === 1 ? 'With 1 other person' : `With ${others} other people`,
      };
    }
    default:
      return { kind: 'open', title: 'Meeting open', detail: 'Return to Meety' };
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
  title: '#ffffff',
  detail: '#99f6e4',
  brand: '#f0fdfa',
  stripe: {
    ongoing: '#2dd4bf',
    waiting: '#99f6e4',
    connecting: '#99f6e4',
    reconnecting: '#fbbf24',
    open: '#99f6e4',
  },
} as const;
const font = 'system-ui, -apple-system, "Segoe UI", Roboto, sans-serif';

/** Draws the indicator: the Meety symbol and name, the status in large type, a detail line and a
 * coloured stripe for the state. One still picture; nothing moves. */
export function drawStatus(context: StatusCanvas, status: MeetingStatus) {
  const { width, height } = statusPicture;
  const left = 32;
  context.fillStyle = colors.background;
  context.fillRect(0, 0, width, height);

  context.save();
  context.translate(left, 28);
  context.scale(0.5, 0.5);
  drawSymbol(context);
  context.restore();
  context.fillStyle = colors.brand;
  context.textBaseline = 'middle';
  context.font = `600 30px ${font}`;
  context.fillText('Meety', left + 72, 58);

  context.textBaseline = 'alphabetic';
  fitText(context, status.title, 700, 40, width - 2 * left);
  context.fillStyle = colors.title;
  context.fillText(status.title, left, 168);
  fitText(context, status.detail, 400, 26, width - 2 * left);
  context.fillStyle = colors.detail;
  context.fillText(status.detail, left, 214);

  context.fillStyle = colors.stripe[status.kind];
  context.fillRect(0, height - 10, width, 10);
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
