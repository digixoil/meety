import { LocalAudioTrack, LocalVideoTrack, type LocalTrack } from 'livekit-client';
import type { CameraChoice, CameraFacing, MicrophoneChoice } from './session';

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

/** Starts one particular microphone for a switch, with the same processing as on joining. */
export async function captureMicrophone(deviceId: string): Promise<MediaStreamTrack> {
  const stream = await navigator.mediaDevices.getUserMedia({
    audio: { ...audioConstraints, deviceId: { exact: deviceId } },
    video: false,
  });
  const [track, ...extra] = stream.getTracks();
  for (const other of extra) other.stop();
  if (!track) throw Object.assign(new Error('no microphone track'), { name: 'NotFoundError' });
  return track;
}

/** Chrome's stand-ins for whatever the system uses: they repeat a real device of the list. */
const standIns = new Set(['default', 'communications']);

/** Lists the microphones and finds the one in use; call only while the microphone is on (as for
 * cameras). Chrome's stand-ins ("Default - …") are left out when the real devices are listed; a
 * microphone captured through one is found by its group. */
export async function listMicrophones(
  inUse: MediaStreamTrack | undefined,
): Promise<{ microphones: MicrophoneChoice[]; activeId: string | null }> {
  const inputs = (await navigator.mediaDevices.enumerateDevices()).filter(
    (device) => device.kind === 'audioinput' && device.deviceId,
  );
  const real = inputs.filter((device) => !standIns.has(device.deviceId));
  const shown = real.length > 0 ? real : inputs;
  const settings = inUse?.getSettings();
  const used = inputs.find((device) => device.deviceId === settings?.deviceId);
  // The device in use, else (Android may report an id that is not listed) one with the name of
  // the track, else for a stand-in the listed device of its group.
  const active =
    (used && shown.includes(used) ? used : undefined) ??
    (inUse?.label ? shown.find((device) => device.label === inUse.label) : undefined) ??
    (used?.groupId ? shown.find((device) => device.groupId === used.groupId) : undefined);
  return {
    microphones: shown.map((device, index) => ({
      id: device.deviceId,
      label: device.label || `Microphone ${index + 1}`,
    })),
    activeId: active?.deviceId ?? null,
  };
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
