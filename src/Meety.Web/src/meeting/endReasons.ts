import { ConnectionError, DisconnectReason } from 'livekit-client';
import type { EndReason } from './session';

// How LiveKit's disconnect reasons and connection errors map to the meeting's end reasons.

/** Why the room disconnected, as the meeting view explains it. */
export function disconnectReason(reason?: DisconnectReason): EndReason {
  switch (reason) {
    case DisconnectReason.CLIENT_INITIATED:
      return 'left';
    case DisconnectReason.ROOM_DELETED:
    case DisconnectReason.ROOM_CLOSED:
      return 'ended';
    case DisconnectReason.PARTICIPANT_REMOVED:
      return 'removed';
    case DisconnectReason.DUPLICATE_IDENTITY:
      return 'duplicate';
    case DisconnectReason.JOIN_FAILURE:
      return 'failed';
    default:
      return 'connection-lost';
  }
}

/** Why connecting failed: full, already ended, or anything else. */
export function connectFailure(error: unknown): EndReason {
  const message = error instanceof Error ? error.message.toLowerCase() : '';
  if (message.includes('full') || message.includes('max participants')) return 'full';
  if (
    message.includes('does not exist') ||
    (error instanceof ConnectionError && error.status === 404)
  )
    return 'ended';
  return 'failed';
}
