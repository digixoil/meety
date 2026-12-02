import { useEffect, useSyncExternalStore } from 'react';
import type { MeetingSession, MeetingSnapshot } from './session';

/** Renders session snapshots; connects on mount and always leaves (stopping every local track) on unmount. */
export function useMeeting(session: MeetingSession): MeetingSnapshot {
  const snapshot = useSyncExternalStore(
    (listener) => session.subscribe(listener),
    () => session.snapshot,
  );

  useEffect(() => {
    void session.connect();
    return () => {
      void session.leave();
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
