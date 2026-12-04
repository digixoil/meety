import { LocalAudioTrack, LocalVideoTrack, type LocalTrack } from 'livekit-client';
import type { CameraChoice, CameraFacing } from './session';

/** Browser capture for the meeting session: the only module that calls getUserMedia and
 * enumerateDevices for microphone and camera. The session calls it only after an explicit action.
 *
 * Tracks are handed to LiveKit as provided by the application: when such a track ends (device
 * unplugged, access withdrawn), the SDK does not restart capture on another device by itself, and
 * a device change does not move it to another camera or microphone. The session decides instead. */

export type CameraTarget = { deviceId: string } | { facingMode: CameraFacing };

const audioConstraints: MediaTrackConstraints = {
  echoCancellation: true,
  noiseSuppression: true,
  autoGainControl: true,
};

const videoConstraints: MediaTrackConstraints = {
  width: { ideal: 1280 },
  height: { ideal: 720 },
  frameRate: { ideal: 30 },
};

/** Starts the requested devices with one getUserMedia call, so the browser asks once. */
export async function captureTracks(request: {
  microphone: boolean;
  camera: boolean;
}): Promise<LocalTrack[]> {
  const stream = await navigator.mediaDevices.getUserMedia({
    audio: request.microphone ? audioConstraints : false,
    video: request.camera ? videoConstraints : false,
  });
  const raw = stream.getTracks();
  try {
    return raw.map((track) =>
      track.kind === 'audio'
        ? new LocalAudioTrack(track, audioConstraints, true)
        : new LocalVideoTrack(track, videoConstraints, true),
    );
  } catch (error) {
    // Nothing else holds these devices yet: release them all.
    for (const track of raw) track.stop();
    throw error;
  }
}

/** Starts one particular camera (by device, or by side on phones) for a switch. */
export async function captureCamera(target: CameraTarget): Promise<MediaStreamTrack> {
  const video: MediaTrackConstraints =
    'deviceId' in target
      ? { ...videoConstraints, deviceId: { exact: target.deviceId } }
      : { ...videoConstraints, facingMode: { exact: target.facingMode } };
  const stream = await navigator.mediaDevices.getUserMedia({ audio: false, video });
  const [track, ...extra] = stream.getTracks();
  for (const other of extra) other.stop();
  if (!track) throw Object.assign(new Error('no camera track'), { name: 'NotFoundError' });
  return track;
}

/** Lists the cameras; call only while a camera is on (names need the permission, and the consent
 * rules forbid enumeration before an explicit action). */
export async function listCameras(): Promise<CameraChoice[]> {
  const devices = await navigator.mediaDevices.enumerateDevices();
  return devices
    .filter((device) => device.kind === 'videoinput' && device.deviceId)
    .map((device, index) => ({
      id: device.deviceId,
      label: device.label || `Camera ${index + 1}`,
    }));
}

/** Front or back, when the browser reports it (phones and tablets); null otherwise. */
export function facingOf(track: MediaStreamTrack | undefined): CameraFacing | null {
  const facing = track?.getSettings().facingMode;
  return facing === 'user' || facing === 'environment' ? facing : null;
}
