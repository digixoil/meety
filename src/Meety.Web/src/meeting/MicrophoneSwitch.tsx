import {
  useEffect,
  useRef,
  useState,
  type CSSProperties,
  type PointerEvent as ReactPointerEvent,
  type ReactNode,
} from 'react';
import {
  BluetoothIcon,
  CheckIcon,
  ChevronUpIcon,
  HeadsetIcon,
  MicrophoneIcon,
  PhoneIcon,
  SpeakerIcon,
} from './Icons';
import { microphoneKind, type MicrophoneKind } from './microphoneKind';
import type { MeetingSession, MeetingSnapshot } from './session';

const kindIcons: Record<MicrophoneKind, () => ReactNode> = {
  bluetooth: () => <BluetoothIcon />,
  phone: () => <PhoneIcon />,
  speaker: () => <SpeakerIcon />,
  headset: () => <HeadsetIcon />,
  microphone: () => <MicrophoneIcon />,
};

/** How long a press on the microphone button lasts before it opens the list instead of toggling. */
export const LONG_PRESS_MS = 500;
// A finger that moves further than this scrolls or slides; it is no press.
const PRESS_SLOP_PX = 10;

/** The microphone button (`children`) with the choice of microphone: a small button on its
 * corner, a long press or a right click on it. Offered only while the microphone is on and
 * another microphone exists, such as a headset connected during the meeting. The list opens
 * above the button (the controls are at the bottom). */
export function MicrophoneSwitch({
  meeting,
  session,
  canStart,
  children,
}: {
  meeting: MeetingSnapshot;
  session: MeetingSession;
  canStart: boolean;
  children: ReactNode;
}) {
  const [listOpen, setListOpen] = useState(false);
  // Fixed to the window, so that the bar does not clip it.
  const [place, setPlace] = useState<CSSProperties>({});
  const rootRef = useRef<HTMLDivElement>(null);
  const press = useRef<{ timer: number; x: number; y: number } | null>(null);
  // A press that opened the list must not also toggle the microphone when it ends.
  const swallowClick = useRef(false);
  const shown = meeting.microphoneOn && meeting.microphones.length > 1;
  const open = listOpen && shown;
  const choosable = shown && canStart;

  useEffect(() => {
    if (!open) return;
    // Anything but the list and its button closes the list, the microphone button too.
    const close = (event: PointerEvent) => {
      const target = event.target as Element;
      const inside = rootRef.current?.contains(target) && target.closest('.toggle') === null;
      if (!inside) setListOpen(false);
    };
    document.addEventListener('pointerdown', close);
    return () => document.removeEventListener('pointerdown', close);
  }, [open]);

  useEffect(() => () => cancelPress(), []);

  function cancelPress() {
    if (press.current) window.clearTimeout(press.current.timer);
    press.current = null;
  }

  function openList() {
    const box = rootRef.current?.getBoundingClientRect();
    if (box) {
      setPlace({
        left: Math.max(8, Math.min(box.left, window.innerWidth - 8 - 288)),
        bottom: window.innerHeight - box.top + 6,
      });
    }
    setListOpen(true);
  }

  const onToggle = (event: { target: EventTarget }) =>
    event.target instanceof Element && event.target.closest('.toggle') !== null;

  function startPress(event: ReactPointerEvent) {
    swallowClick.current = false;
    cancelPress();
    if (!choosable || !onToggle(event) || event.button > 0) return;
    press.current = {
      x: event.clientX,
      y: event.clientY,
      timer: window.setTimeout(() => {
        press.current = null;
        swallowClick.current = true;
        // A short buzz tells a finger that the press was long enough (where the device can).
        navigator.vibrate?.(15);
        openList();
      }, LONG_PRESS_MS),
    };
  }

  function movePress(event: ReactPointerEvent) {
    const start = press.current;
    if (start && Math.hypot(event.clientX - start.x, event.clientY - start.y) > PRESS_SLOP_PX)
      cancelPress();
  }

  return (
    <div
      ref={rootRef}
      className="device-group"
      onPointerDownCapture={startPress}
      onPointerMoveCapture={movePress}
      onPointerUpCapture={cancelPress}
      onPointerCancelCapture={cancelPress}
      onPointerLeave={cancelPress}
      onClickCapture={(event) => {
        if (!swallowClick.current) return;
        swallowClick.current = false;
        event.preventDefault();
        event.stopPropagation();
      }}
      onContextMenu={(event) => {
        // A right click, and on touch screens the long press itself, opens the list instead of
        // the browser's menu.
        if (!choosable || !onToggle(event)) return;
        event.preventDefault();
        cancelPress();
        if (!open) openList();
      }}
      onKeyDown={(event) => {
        if (event.key === 'Escape' && open) {
          event.stopPropagation();
          setListOpen(false);
        }
      }}
    >
      {children}
      {shown && (
        <div className="microphone-switch">
          <button
            type="button"
            className="microphone-switch-button"
            aria-label="Choose a microphone"
            title="Choose a microphone"
            aria-expanded={open}
            aria-disabled={!canStart}
            onClick={() => {
              if (!canStart) return;
              if (listOpen) setListOpen(false);
              else openList();
            }}
          >
            <ChevronUpIcon />
          </button>
        </div>
      )}
      {open && (
        <ul className="camera-list microphone-list" aria-label="Microphones" style={place}>
          {meeting.microphones.map((microphone) => {
            const current = microphone.id === meeting.activeMicrophoneId;
            return (
              <li key={microphone.id}>
                <button
                  type="button"
                  aria-current={current ? 'true' : undefined}
                  aria-disabled={!canStart}
                  onClick={() => {
                    setListOpen(false);
                    if (!current && canStart) void session.switchMicrophone(microphone.id);
                  }}
                >
                  <span className="camera-list-check" aria-hidden="true">
                    {current && <CheckIcon />}
                  </span>
                  <span className="microphone-list-kind" aria-hidden="true">
                    {kindIcons[microphoneKind(microphone.label)]()}
                  </span>
                  {microphone.label}
                </button>
              </li>
            );
          })}
        </ul>
      )}
    </div>
  );
}
