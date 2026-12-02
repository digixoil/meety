import { useCallback, useEffect, useState } from 'react';
import { api } from './api';

export type IdentityState =
  { status: 'loading' } | { status: 'ready'; displayName: string | null } | { status: 'error' };

/** Loads the saved display name; exposes a setter for after saving or forgetting, and a reload. */
export function useIdentity() {
  const [state, setState] = useState<IdentityState>({ status: 'loading' });
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    let active = true;
    api
      .getIdentity()
      .then(
        (identity) => active && setState({ status: 'ready', displayName: identity.displayName }),
      )
      .catch(() => active && setState({ status: 'error' }));
    return () => {
      active = false;
    };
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
