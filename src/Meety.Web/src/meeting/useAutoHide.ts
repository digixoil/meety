import { useEffect, useState, type RefObject } from 'react';

/** Controls fade out after this much inactivity in full view. */
export const hideDelayMs = 3000;
/** Pointer movement this close to the bottom edge brings the controls back. */
export const wakeZonePx = 160;
/** Pointer movement this close to a floating control elsewhere (the camera switch) brings the
 * controls back too. */
export const nearControlPx = 96;
/** Marks a floating control outside the toolbar that hides with it: being near it wakes the
 * controls, being over it or focused inside it keeps them. */
export const wakeZoneAttribute = 'data-wake-zone';

const wakeZones = `[${wakeZoneAttribute}]`;

/** Distance from a point to a rectangle; 0 inside it. */
function distanceTo(rect: DOMRect, x: number, y: number): number {
  const dx = Math.max(rect.left - x, 0, x - rect.right);
  const dy = Math.max(rect.top - y, 0, y - rect.bottom);
  return Math.hypot(dx, dy);
}

/** Visibility of floating controls: always visible when inactive; when active, visible after
 * activity near them (pointer close to the bottom edge or to a wake zone, a touch anywhere,
 * pointer over or keyboard focus inside the controls or a wake zone) and hidden after
 * `hideDelayMs` without it. A hidden wake zone keeps its place, so it is found by position. */
export function useAutoHide(active: boolean, controls: RefObject<HTMLElement | null>): boolean {
  const [visible, setVisible] = useState(true);

  useEffect(() => {
    if (!active) return;
    const element = controls.current;
    let timer: number | undefined;
    let overControls = false;
    let overZone = false;
    let focused = false; // keyboard focus inside the controls or a wake zone
    const pinned = () => overControls || overZone || focused;

    const schedule = () => {
      window.clearTimeout(timer);
      timer = window.setTimeout(() => {
        if (!pinned()) setVisible(false);
      }, hideDelayMs);
    };
    const wake = () => {
      setVisible(true);
      if (pinned()) window.clearTimeout(timer);
      else schedule();
    };
    const holds = (node: EventTarget | null) =>
      node instanceof Element && (!!element?.contains(node) || !!node.closest(wakeZones));

    const onMove = (event: MouseEvent) => {
      let nearest = Infinity;
      for (const zone of document.querySelectorAll(wakeZones)) {
        const rect = zone.getBoundingClientRect();
        if (rect.width === 0 && rect.height === 0) continue; // not laid out
        nearest = Math.min(nearest, distanceTo(rect, event.clientX, event.clientY));
      }
      const wasOver = overZone;
      overZone = nearest === 0;
      if (
        overZone ||
        nearest <= nearControlPx ||
        event.clientY >= window.innerHeight - wakeZonePx
      ) {
        wake();
      } else if (wasOver) {
        schedule();
      }
    };
    const onEnter = () => {
      overControls = true;
      wake();
    };
    const onLeave = () => {
      overControls = false;
      schedule();
    };
    const onFocusIn = (event: FocusEvent) => {
      if (!holds(event.target)) return;
      focused = true;
      wake();
    };
    const onFocusOut = (event: FocusEvent) => {
      if (!holds(event.target) || holds(event.relatedTarget)) return;
      focused = false;
      schedule();
    };

    window.addEventListener('mousemove', onMove);
    window.addEventListener('touchstart', wake, { passive: true });
    element?.addEventListener('mouseenter', onEnter);
    element?.addEventListener('mouseleave', onLeave);
    document.addEventListener('focusin', onFocusIn);
    document.addEventListener('focusout', onFocusOut);
    schedule();

    return () => {
      window.clearTimeout(timer);
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('touchstart', wake);
      element?.removeEventListener('mouseenter', onEnter);
      element?.removeEventListener('mouseleave', onLeave);
      document.removeEventListener('focusin', onFocusIn);
      document.removeEventListener('focusout', onFocusOut);
      setVisible(true); // leaving full view: controls are plain and visible again
    };
  }, [active, controls]);

  return !active || visible;
}
