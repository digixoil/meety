import { useEffect } from 'react';
import { PageHeading } from '../components/PageHeading';
import type { LeaveAction } from '../api';
import type { EndReason } from './session';

const endMessages: Record<EndReason, string> = {
  left: 'You left the meeting.',
  ended: 'The meeting has ended.',
  full: 'The meeting is full. Try again later.',
  removed: 'You were removed from the meeting.',
  duplicate: 'You joined this meeting from another tab or device.',
  'connection-lost': 'The connection to the meeting was lost.',
  // LiveKit refuses a participant beyond the limit without telling the browser why; the server's
  // full-room check covers joins more than a few seconds apart.
  failed: 'Joining the meeting failed. The meeting may be full; try again in a moment.',
};

/** How long a page that could not close itself waits before it returns instead. */
const closeOrReturnMilliseconds = 300;

/** After the meeting: why it is over, and the way back in (or out). An application may ask that
 * leaving closes the page, returns to it, or tries to close and else returns; the session has
 * already released camera, microphone and connection. Browsers close only pages opened by a script
 * or with one history entry: otherwise this page stays, says it can be closed, and still offers
 * rejoining. */
export function MeetingEnded({
  reason,
  onRejoin,
  onGone,
  onLeave = 'stay',
  returnUrl = null,
  rejoinAfterRemoval = true,
}: {
  reason: EndReason;
  /** Back to the pre-join screen. */
  onRejoin: () => void;
  /** The meeting no longer exists. */
  onGone: () => void;
  /** Opened by an application: what leaving does. */
  onLeave?: LeaveAction;
  returnUrl?: string | null;
  /** False: no way back in after being removed. */
  rejoinAfterRemoval?: boolean;
}) {
  const action = reason === 'left' ? onLeave : 'stay';
  const closing = action === 'close' || (action === 'closeOrReturn' && returnUrl === null);
  const returning = returnUrl !== null && (action === 'return' || action === 'closeOrReturn');
  useEffect(() => {
    if (action === 'close' || action === 'closeOrReturn') window.close();
    if (!returning || returnUrl === null) return;
    if (action === 'return') {
      window.location.assign(returnUrl);
      return;
    }
    // Still here: the browser kept the page open.
    const timer = window.setTimeout(
      () => window.location.assign(returnUrl),
      closeOrReturnMilliseconds,
    );
    return () => window.clearTimeout(timer);
  }, [action, returning, returnUrl]);

  if (returning && returnUrl !== null) {
    return (
      <section className="stack" aria-labelledby="ended-title">
        <div id="ended-title">
          <PageHeading>You left the meeting</PageHeading>
        </div>
        <p>
          <a href={returnUrl}>Back to the application</a>
        </p>
      </section>
    );
  }

  if (closing) {
    return (
      <section className="stack" aria-labelledby="ended-title">
        <div id="ended-title">
          <PageHeading>You left the meeting</PageHeading>
        </div>
        <p>You can close this tab.</p>
        <div className="actions">
          <button type="button" onClick={onRejoin}>
            Rejoin
          </button>
        </div>
      </section>
    );
  }

  const removedForGood = reason === 'removed' && !rejoinAfterRemoval;
  return (
    <section className="stack" aria-labelledby="ended-title">
      <div id="ended-title">
        <PageHeading>
          {reason === 'left' ? 'You left the meeting' : 'Not in the meeting'}
        </PageHeading>
      </div>
      <p role={reason === 'left' ? undefined : 'alert'}>{endMessages[reason]}</p>
      <div className="actions">
        {reason === 'ended' || removedForGood ? (
          <button type="button" onClick={onGone}>
            OK
          </button>
        ) : (
          <button type="button" onClick={onRejoin}>
            {reason === 'left' ? 'Rejoin' : 'Try again'}
          </button>
        )}
        <a href="/">Back to start</a>
      </div>
    </section>
  );
}
