import { PageHeading } from '../components/PageHeading';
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

/** After the meeting: why it is over, and the way back in (or out). */
export function MeetingEnded({
  reason,
  onRejoin,
  onGone,
}: {
  reason: EndReason;
  /** Back to the pre-join screen. */
  onRejoin: () => void;
  /** The meeting no longer exists. */
  onGone: () => void;
}) {
  return (
    <section className="stack" aria-labelledby="ended-title">
      <div id="ended-title">
        <PageHeading>
          {reason === 'left' ? 'You left the meeting' : 'Not in the meeting'}
        </PageHeading>
      </div>
      <p role={reason === 'left' ? undefined : 'alert'}>{endMessages[reason]}</p>
      <div className="actions">
        {reason === 'ended' ? (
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
