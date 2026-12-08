import { useCallback, useEffect, useState } from 'react';
import { api } from './api';

export type IdentityState =
  { status: 'loading' } | { status: 'ready'; displayName: string | null } | { status: 'error' };

/** Loads the saved display name; exposes a setter for after saving or forgetting, and a reload. */
export function useIdentity() {
  const [state, setState] = useState<IdentityState>({ status: 'loading' });
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    // Cancelled when obsolete; the aborted signal also drops an answer that raced the cancel.
    const lookup = new AbortController();
    api
      .getIdentity(lookup.signal)
      .then(
        (identity) =>
          !lookup.signal.aborted &&
          setState({ status: 'ready', displayName: identity.displayName }),
      )
      .catch(() => !lookup.signal.aborted && setState({ status: 'error' }));
    return () => lookup.abort();
  }, [attempt]);

  const setDisplayName = useCallback(
    (displayName: string | null) => setState({ status: 'ready', displayName }),
    [],
  );
  const reload = useCallback(() => {
    setState({ status: 'loading' });
    setAttempt((value) => value + 1);
  }, []);

  return { state, setDisplayName, reload };
}
