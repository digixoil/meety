import { CloseIcon, MeetySymbol, ReturnIcon } from '../Icons';
import type { TileView } from '../layout';
import { Tile } from '../MeetingParts';
import type { MeetingSession, MeetingSnapshot } from '../session';

/** The meeting in the floating window (Document Picture-in-Picture, computers): the other
 * participants' tiles one below the other, all as wide as the window, and two small buttons that
 * show on pointer or keyboard focus: back to the meeting window, and close the floating view.
 * The meeting's controls stay in the meeting window. It is rendered by the meeting view into the
 * window (a portal), with the same snapshot and session: it never connects or leaves, and it
 * plays no audio (the meeting view keeps the one set of audio elements). */
export function FloatingMeeting({
  meeting,
  session,
  tiles,
  announcement,
  onReturn,
  onClose,
}: {
  meeting: MeetingSnapshot;
  session: MeetingSession;
  tiles: TileView[];
  /** The meeting's screen reader announcements: here, not in the meeting view, while open. */
  announcement: string;
  onReturn: () => void;
  onClose: () => void;
}) {
  const status =
    meeting.status === 'connecting'
      ? 'Connecting…'
      : meeting.status === 'reconnecting'
        ? 'Connection lost. Reconnecting…'
        : null;
  return (
    <section className="floating" aria-label="Meeting">
      <h1 className="visually-hidden">Meety: floating view</h1>
      <p className="visually-hidden" aria-live="polite">
        {announcement}
      </p>
      <div className="floating-banners">
        <p className="floating-status" aria-live="polite">
          {status}
        </p>
        {!meeting.canPlayAudio && (
          <div className="floating-notice" role="alert">
            <p>Sound is blocked.</p>
            <button type="button" onClick={() => void session.startAudio()}>
              Turn on sound
            </button>
          </div>
        )}
      </div>
      {tiles.length > 0 ? (
        <ul className="floating-tiles" aria-label="Participants">
          {tiles.map((tile) => (
            <Tile key={tile.key} tile={tile} />
          ))}
        </ul>
      ) : (
        <div className="floating-empty">
          <MeetySymbol />
          <p>Waiting for others</p>
        </div>
      )}
      <div className="floating-actions" role="toolbar" aria-label="Floating view">
        <button
          type="button"
          className="icon-button"
          aria-label="Back to the meeting"
          title="Back to the meeting"
          onClick={onReturn}
        >
          <ReturnIcon />
        </button>
        <button
          type="button"
          className="icon-button"
          aria-label="Close floating view"
          title="Close floating view"
          onClick={onClose}
        >
          <CloseIcon />
        </button>
      </div>
    </section>
  );
}
