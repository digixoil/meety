import { useEffect, useSyncExternalStore } from 'react';
import type { MeetingSession, MeetingSnapshot } from './session';

const started = new WeakSet<MeetingSession>();
const pendingLeaves = new WeakMap<MeetingSession, number>();

/** Renders session snapshots; connects once on mount and always leaves (stopping every local track)
 * on unmount. A session is single-use: after leaving it never connects again. */
export function useMeeting(session: MeetingSession): MeetingSnapshot {
  const snapshot = useSyncExternalStore(
    (listener) => session.subscribe(listener),
    () => session.snapshot,
  );

  useEffect(() => {
    // React StrictMode (development) runs cleanup and setup again at once: that is not a real
    // unmount, so the leave it scheduled is cancelled and the session connects only once.
    const pending = pendingLeaves.get(session);
    if (pending !== undefined) {
      window.clearTimeout(pending);
      pendingLeaves.delete(session);
    }
    if (!started.has(session)) {
      started.add(session);
      void session.connect();
    }
    return () => {
      // A real unmount leaves on the next task (devices released, connection closed).
      pendingLeaves.set(
        session,
        window.setTimeout(() => {
          pendingLeaves.delete(session);
          void session.leave();
        }, 0),
      );
    };
  }, [session]);

  // Warn before closing or reloading the page while in a meeting (FR-14).
  useEffect(() => {
    if (snapshot.status === 'disconnected') return;
    const warn = (event: BeforeUnloadEvent) => event.preventDefault();
    window.addEventListener('beforeunload', warn);
    return () => window.removeEventListener('beforeunload', warn);
  }, [snapshot.status]);

  return snapshot;
}
