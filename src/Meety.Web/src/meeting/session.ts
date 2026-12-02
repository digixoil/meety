/** Meeting session: the only module that talks to LiveKit. The UI renders snapshots and calls
 * explicit actions; nothing here captures media unless an action asks for it.
 *
 * Consent rules (plan §5): microphone and camera start off; turning a device on creates and
 * publishes a new track; turning it off unpublishes and stops the track so the hardware is released,
 * at once and also while reconnecting or while another device starts; screen share needs a click
 * per share, and its video and audio start and stop together (also when the browser's own control
 * ends it); leaving or unmounting disconnects and stops every local track, and a device that
 * finishes starting after that is released, never published. Every acquired track is owned by a
 * publication or stopped. LiveKit's automatic reconnect republishes only tracks that are on; after
 * a full disconnect the user rejoins with everything off. */

export type ConnectionStatus = 'connecting' | 'connected' | 'reconnecting' | 'disconnected';

export type EndReason =
  'left' | 'ended' | 'full' | 'removed' | 'duplicate' | 'connection-lost' | 'failed';

export interface MediaRef {
  /** Attaches the track to a media element; returns the detach function. */
  attach(element: HTMLMediaElement): () => void;
  /** Stable id for React keys and change detection. */
  id: string;
}

export interface ParticipantView {
  id: string;
  name: string;
  isLocal: boolean;
  isSpeaking: boolean;
  microphoneOn: boolean;
  camera: MediaRef | null;
  screen: MediaRef | null;
  /** Remote audio only (local audio is never played back). */
  audio: MediaRef[];
}

export interface MeetingSnapshot {
  status: ConnectionStatus;
  endReason: EndReason | null;
  participants: ParticipantView[];
  microphoneOn: boolean;
  cameraOn: boolean;
  screenOn: boolean;
  /** False when the browser blocked autoplay; call startAudio from a click. */
  canPlayAudio: boolean;
  /** Last device problem, in user words (denied, no device, in use). */
  deviceError: string | null;
  busy: boolean;
}

export interface MeetingSession {
  readonly snapshot: MeetingSnapshot;
  subscribe(listener: () => void): () => void;
  connect(): Promise<void>;
  leave(): Promise<void>;
  setMicrophone(on: boolean): Promise<void>;
  setCamera(on: boolean): Promise<void>;
  setScreenShare(on: boolean): Promise<void>;
  startAudio(): Promise<void>;
  clearDeviceError(): void;
}

export interface JoinParameters {
  serverUrl: string;
  accessToken: string;
  participantId: string;
  displayName: string;
}

export const initialSnapshot: MeetingSnapshot = {
  status: 'connecting',
  endReason: null,
  participants: [],
  microphoneOn: false,
  cameraOn: false,
  screenOn: false,
  canPlayAudio: true,
  deviceError: null,
  busy: false,
};

/** Maps a getUserMedia/getDisplayMedia failure to a sentence for the user. */
export function describeDeviceError(
  error: unknown,
  device: 'microphone' | 'camera' | 'screen',
): string | null {
  const name = error instanceof Error ? error.name : '';
  if (device === 'screen' && name === 'NotAllowedError') {
    return null; // The user closed the browser's share picker: not an error.
  }
  switch (name) {
    case 'NotAllowedError':
    case 'SecurityError':
      return (
        `Access to your ${device} was blocked. Check: the site permissions (the icon next to the address), ` +
        `the ${device} permission of your browser app in the device settings, the device's privacy switch for the ${device}, ` +
        `and that the link is open in the browser itself, not inside another app. You can stay in the meeting without it.`
      );
    case 'NotFoundError':
    case 'OverconstrainedError':
      return `No ${device} was found.`;
    case 'NotReadableError':
    case 'AbortError':
      return `Your ${device} is in use by another application or could not be started.`;
    default:
      return `Your ${device} could not be started.`;
  }
}
