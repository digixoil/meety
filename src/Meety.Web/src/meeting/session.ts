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
 * a full disconnect the user rejoins with everything off.
 *
 * Devices chosen on the pre-join page are only an intent: nothing is captured before the meeting
 * connects, then the chosen devices start with one permission request. Cameras and microphones
 * are listed only while they are on (device names need the permission), and listed again when
 * devices change (a headset connected). Switching a camera or microphone stops the current one
 * before the next starts. A device that stops by itself (unplugged, access withdrawn) is turned
 * off with a message; capture never moves to another device the user did not choose. */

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

export interface CameraChoice {
  id: string;
  /** Device name from the browser (known once camera access is granted). */
  label: string;
}

export type CameraFacing = 'user' | 'environment';

export interface MicrophoneChoice {
  id: string;
  /** Device name from the browser (known once microphone access is granted). */
  label: string;
}

/** Devices to start once the meeting is connected (the pre-join switches). */
export interface DeviceChoice {
  microphone: boolean;
  camera: boolean;
}

export const noDevices: DeviceChoice = { microphone: false, camera: false };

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
  /** Connected cameras, listed only while the camera is on; empty otherwise. */
  cameras: CameraChoice[];
  /** The camera in use, while it is on. */
  activeCameraId: string | null;
  /** Front or back camera, when the device says so (phones, tablets); null on most computers. */
  cameraFacing: CameraFacing | null;
  /** Connected microphones, listed only while the microphone is on; empty otherwise. */
  microphones: MicrophoneChoice[];
  /** The microphone in use, while it is on. */
  activeMicrophoneId: string | null;
}

export interface MeetingSession {
  readonly snapshot: MeetingSnapshot;
  /** The browser can share a screen (phones mostly cannot: no screen share is offered there). */
  readonly canShareScreen: boolean;
  subscribe(listener: () => void): () => void;
  connect(): Promise<void>;
  leave(): Promise<void>;
  setMicrophone(on: boolean): Promise<void>;
  setCamera(on: boolean): Promise<void>;
  setScreenShare(on: boolean): Promise<void>;
  /** Switches the camera while it is on: to the given camera, or else to the other side (phones)
   * or the next camera. The current camera stops first. */
  switchCamera(cameraId?: string): Promise<void>;
  /** Switches the microphone while it is on, to the given one. The current microphone stops
   * first; if the new one cannot start, the previous one comes back, or else the microphone goes
   * off. */
  switchMicrophone(microphoneId: string): Promise<void>;
  startAudio(): Promise<void>;
  clearDeviceError(): void;
}

export interface JoinParameters {
  serverUrl: string;
  accessToken: string;
  participantId: string;
  displayName: string;
  /** The server asks for this meeting's diagnostics (its Diagnostic observability profile): the
   * capability its reports carry. */
  diagnostics?: string | null;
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
  cameras: [],
  activeCameraId: null,
  cameraFacing: null,
  microphones: [],
  activeMicrophoneId: null,
};

/** How the camera can be switched right now: not at all, front/back in one tap (phones), to the
 * other camera in one tap (two cameras), or by choosing from a list (three or more). */
export type CameraSwitchMode = 'none' | 'flip' | 'next' | 'choose';

export function cameraSwitchMode(snapshot: MeetingSnapshot): CameraSwitchMode {
  if (!snapshot.cameraOn || snapshot.cameras.length < 2) return 'none';
  // Front/back only when the camera in use reports its side and another camera is named for the
  // other side (phones: "Back Camera", "camera2 0, facing back"). Computers often report a
  // built-in camera as front-facing with no back camera at all: there the switch moves between
  // the devices instead.
  const facing = snapshot.cameraFacing;
  if (facing) {
    const other = facing === 'user' ? 'environment' : 'user';
    if (snapshot.cameras.some((camera) => cameraSide(camera.label) === other)) return 'flip';
  }
  return snapshot.cameras.length === 2 ? 'next' : 'choose';
}

/** The side a camera is on, from its name (labels are English in the browsers checked). */
export function cameraSide(label: string): CameraFacing | null {
  if (/\b(back|rear|environment|world)\b/iu.test(label)) return 'environment';
  if (/\b(front|user|selfie)\b/iu.test(label)) return 'user';
  return null;
}

/** The camera a one-tap switch moves to when there is no front/back: the next one in the list. */
export function nextCamera(snapshot: MeetingSnapshot): CameraChoice | null {
  const { cameras, activeCameraId } = snapshot;
  if (cameras.length < 2) return null;
  const index = cameras.findIndex((camera) => camera.id === activeCameraId);
  return cameras[(index + 1) % cameras.length] ?? null;
}

/** Message for a microphone or camera that stopped by itself during the meeting. */
export function deviceStoppedMessage(device: 'microphone' | 'camera'): string {
  return (
    `Your ${device} stopped: it was disconnected, or access to it was withdrawn. ` +
    `It is off now; turn it on again when it is available.`
  );
}

/** The camera, paused in the background, could not be resumed on return: it is off now. */
export const cameraNotResumedMessage =
  'Your camera could not resume. It is off now; turn it on again.';

/** Whether this browser offers screen sharing at all (Android's and iOS's browsers do not). */
export function browserSharesScreens(): boolean {
  return typeof navigator.mediaDevices?.getDisplayMedia === 'function';
}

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
