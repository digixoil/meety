import { useEffect, useRef, useState, type CSSProperties } from 'react';
import { CheckIcon, SwitchCameraIcon } from './Icons';
import { cameraSwitchMode, nextCamera, type MeetingSession, type MeetingSnapshot } from './session';
import { wakeZoneAttribute } from './useAutoHide';

/** Switches the own camera from its picture, without another button in the controls: shown only
 * while the camera is on and another camera exists. One tap flips front/back on phones or moves to
 * the other camera; with three or more cameras it opens a short list. */
export function CameraSwitch({
  meeting,
  session,
  canStart,
}: {
  meeting: MeetingSnapshot;
  session: MeetingSession;
  canStart: boolean;
}) {
  const [listOpen, setListOpen] = useState(false);
  // The list is fixed to the window (tiles clip their content), below the button or above it
  // when there is no room below.
  const [place, setPlace] = useState<CSSProperties>({});
  const setOpen = (value: boolean | ((open: boolean) => boolean)) => {
    const next = typeof value === 'function' ? value(listOpen) : value;
    const box = rootRef.current?.getBoundingClientRect();
    if (next && box) {
      const right = Math.max(8, window.innerWidth - box.right);
      setPlace(
        box.bottom + 220 > window.innerHeight && box.top > 220
          ? { right, bottom: window.innerHeight - box.top + 6 }
          : { right, top: box.bottom + 6 },
      );
    }
    setListOpen(next);
  };
  const rootRef = useRef<HTMLDivElement>(null);
  const mode = cameraSwitchMode(meeting);
  // The list shows only while choosing is possible (closed when a camera goes away).
  const open = listOpen && mode === 'choose';

  // The list closes on a click elsewhere, and when switching is no longer possible.
  useEffect(() => {
    if (!open) return;
    const close = (event: PointerEvent) => {
      if (!rootRef.current?.contains(event.target as Node)) setListOpen(false);
    };
    document.addEventListener('pointerdown', close);
    return () => document.removeEventListener('pointerdown', close);
  }, [open]);

  if (mode === 'none') return null;
  const next = nextCamera(meeting);
  const label =
    mode === 'flip'
      ? meeting.cameraFacing === 'user'
        ? 'Switch to the back camera'
        : 'Switch to the front camera'
      : mode === 'next'
        ? `Switch camera to ${next?.label ?? 'the other camera'}`
        : 'Choose a camera';
  return (
    <div
      ref={rootRef}
      className="camera-switch"
      {...{ [wakeZoneAttribute]: '' }}
      onKeyDown={(event) => {
        if (event.key === 'Escape' && open) {
          event.stopPropagation();
          setOpen(false);
        }
      }}
    >
      <button
        type="button"
        className="camera-switch-button"
        aria-label={label}
        title={label}
        aria-disabled={!canStart}
        {...(mode === 'choose' ? { 'aria-expanded': open } : {})}
        onClick={() => {
          if (!canStart) return;
          if (mode === 'choose') setOpen((value) => !value);
          else void session.switchCamera();
        }}
      >
        <SwitchCameraIcon />
      </button>
      {open && (
        <ul
          className="camera-list"
          aria-label="Cameras"
          style={place}
          {...{ [wakeZoneAttribute]: '' }}
        >
          {meeting.cameras.map((camera) => {
            const current = camera.id === meeting.activeCameraId;
            return (
              <li key={camera.id}>
                <button
                  type="button"
                  aria-current={current ? 'true' : undefined}
                  aria-disabled={!canStart}
                  onClick={() => {
                    setOpen(false);
                    if (!current && canStart) void session.switchCamera(camera.id);
                  }}
                >
                  <span className="camera-list-check" aria-hidden="true">
                    {current && <CheckIcon />}
                  </span>
                  {camera.label}
                </button>
              </li>
            );
          })}
        </ul>
      )}
    </div>
  );
}
