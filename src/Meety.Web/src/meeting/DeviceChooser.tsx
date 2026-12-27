import {
  useEffect,
  useRef,
  useState,
  type CSSProperties,
  type PointerEvent as ReactPointerEvent,
  type ReactNode,
} from 'react';
import { CheckIcon, ChevronUpIcon } from './Icons';

/** How long a press on a device button lasts before it opens the list instead of toggling. */
export const LONG_PRESS_MS = 500;
// A finger that moves further than this scrolls or slides; it is no press.
const PRESS_SLOP_PX = 10;

export interface DeviceOption {
  id: string;
  label: string;
}

/** A device button of the controls (`children`, a toggle) with the choice of device: a long press
 * or a right click on it, and optionally a small button on its corner. Offered only while
 * `offered` (the device is on and another one exists). The list opens above the button (the
 * controls are at the bottom); choosing leaves the device on. */
export function DeviceChooser({
  name,
  devices,
  activeId,
  offered,
  canStart,
  cornerButton = false,
  icon,
  onChoose,
  children,
}: {
  /** The list's name and the corner button's ("Microphones", "Choose a microphone"). */
  name: { list: string; choose: string };
  devices: DeviceOption[];
  activeId: string | null;
  offered: boolean;
  canStart: boolean;
  cornerButton?: boolean;
  icon?: (device: DeviceOption) => ReactNode;
  onChoose: (id: string) => void;
  children: ReactNode;
}) {
  const [listOpen, setListOpen] = useState(false);
  // Fixed to the window, so that the bar does not clip it.
  const [place, setPlace] = useState<CSSProperties>({});
  const rootRef = useRef<HTMLDivElement>(null);
  const press = useRef<{ timer: number; x: number; y: number } | null>(null);
  // A press that opened the list must not also toggle the device when it ends.
  const swallowClick = useRef(false);
  const open = listOpen && offered;
  const choosable = offered && canStart;

  useEffect(() => {
    if (!open) return;
    // Anything but the list and its corner button closes the list, the device button too.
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
      {cornerButton && offered && (
        <div className="device-choose">
          <button
            type="button"
            className="device-choose-button"
            aria-label={name.choose}
            title={name.choose}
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
        <ul className="camera-list device-list" aria-label={name.list} style={place}>
          {devices.map((device) => {
            const current = device.id === activeId;
            return (
              <li key={device.id}>
                <button
                  type="button"
                  aria-current={current ? 'true' : undefined}
                  aria-disabled={!canStart}
                  onClick={() => {
                    setListOpen(false);
                    if (!current && canStart) onChoose(device.id);
                  }}
                >
                  <span className="camera-list-check" aria-hidden="true">
                    {current && <CheckIcon />}
                  </span>
                  {icon && (
                    <span className="device-list-kind" aria-hidden="true">
                      {icon(device)}
                    </span>
                  )}
                  {device.label}
                </button>
              </li>
            );
          })}
        </ul>
      )}
    </div>
  );
}
