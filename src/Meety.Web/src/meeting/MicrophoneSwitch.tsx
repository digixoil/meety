import { useEffect, useRef, useState, type CSSProperties } from 'react';
import { CheckIcon, ChevronUpIcon } from './Icons';
import type { MeetingSession, MeetingSnapshot } from './session';

/** Chooses the microphone from a small button on the microphone toggle: shown only while the
 * microphone is on and another microphone exists, such as a headset connected during the
 * meeting. The list opens above the button (the controls are at the bottom). */
export function MicrophoneSwitch({
  meeting,
  session,
  canStart,
}: {
  meeting: MeetingSnapshot;
  session: MeetingSession;
  canStart: boolean;
}) {
  const [listOpen, setListOpen] = useState(false);
  // Fixed to the window, so that the bar does not clip it.
  const [place, setPlace] = useState<CSSProperties>({});
  const rootRef = useRef<HTMLDivElement>(null);
  const shown = meeting.microphoneOn && meeting.microphones.length > 1;
  const open = listOpen && shown;

  useEffect(() => {
    if (!open) return;
    const close = (event: PointerEvent) => {
      if (!rootRef.current?.contains(event.target as Node)) setListOpen(false);
    };
    document.addEventListener('pointerdown', close);
    return () => document.removeEventListener('pointerdown', close);
  }, [open]);

  if (!shown) return null;
  const toggle = () => {
    const box = rootRef.current?.getBoundingClientRect();
    if (!listOpen && box) {
      setPlace({
        left: Math.max(8, Math.min(box.left, window.innerWidth - 8 - 288)),
        bottom: window.innerHeight - box.top + 6,
      });
    }
    setListOpen(!listOpen);
  };
  return (
    <div
      ref={rootRef}
      className="microphone-switch"
      onKeyDown={(event) => {
        if (event.key === 'Escape' && open) {
          event.stopPropagation();
          setListOpen(false);
        }
      }}
    >
      <button
        type="button"
        className="microphone-switch-button"
        aria-label="Choose a microphone"
        title="Choose a microphone"
        aria-expanded={open}
        aria-disabled={!canStart}
        onClick={() => {
          if (canStart) toggle();
        }}
      >
        <ChevronUpIcon />
      </button>
      {open && (
        <ul className="camera-list" aria-label="Microphones" style={place}>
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
