import { useEffect, useState, type RefObject } from 'react';

/** Controls fade out after this much inactivity in full view. */
export const hideDelayMs = 3000;
/** Pointer movement this close to the bottom edge brings the controls back. */
export const wakeZonePx = 160;

/** Visibility of floating controls: always visible when inactive; when active, visible after
 * activity near them (pointer close to the bottom edge, a touch anywhere, pointer over or keyboard
 * focus inside the controls) and hidden after `hideDelayMs` without it. */
export function useAutoHide(active: boolean, controls: RefObject<HTMLElement | null>): boolean {
  const [visible, setVisible] = useState(true);

  useEffect(() => {
    if (!active) return;
    const element = controls.current;
    let timer: number | undefined;
    let pinned = false; // pointer over the controls, or keyboard focus inside them

    const schedule = () => {
      window.clearTimeout(timer);
      timer = window.setTimeout(() => {
        if (!pinned) setVisible(false);
      }, hideDelayMs);
    };
    const wake = () => {
      setVisible(true);
      schedule();
    };
    const pin = () => {
      pinned = true;
      window.clearTimeout(timer);
      setVisible(true);
    };
    const unpin = () => {
      pinned = false;
      schedule();
    };
    const onMove = (event: MouseEvent) => {
      if (event.clientY >= window.innerHeight - wakeZonePx) wake();
    };
    const onFocusOut = (event: FocusEvent) => {
      if (!(event.relatedTarget instanceof Node && element?.contains(event.relatedTarget))) unpin();
    };

    window.addEventListener('mousemove', onMove);
    window.addEventListener('touchstart', wake, { passive: true });
    element?.addEventListener('mouseenter', pin);
    element?.addEventListener('mouseleave', unpin);
    element?.addEventListener('focusin', pin);
    element?.addEventListener('focusout', onFocusOut);
    schedule();

    return () => {
      window.clearTimeout(timer);
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('touchstart', wake);
      element?.removeEventListener('mouseenter', pin);
      element?.removeEventListener('mouseleave', unpin);
      element?.removeEventListener('focusin', pin);
      element?.removeEventListener('focusout', onFocusOut);
      setVisible(true); // leaving full view: controls are plain and visible again
    };
  }, [active, controls]);

  return !active || visible;
}
