import {
  initialSnapshot,
  type MeetingSession,
  type MeetingSnapshot,
  type ParticipantView,
} from './session';

/** Test double: records calls; tests push snapshots with emit(). */
export class FakeSession implements MeetingSession {
  snapshot: MeetingSnapshot = initialSnapshot;
  readonly calls: string[] = [];
  canShareScreen = true;
  private readonly listeners = new Set<() => void>();

  subscribe(listener: () => void) {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  }

  emit(change: Partial<MeetingSnapshot>) {
    this.snapshot = { ...this.snapshot, ...change };
    for (const listener of this.listeners) listener();
  }

  connect() {
    this.calls.push('connect');
    return Promise.resolve();
  }

  leave() {
    this.calls.push('leave');
    this.emit({ status: 'disconnected', endReason: 'left' });
    return Promise.resolve();
  }

  setMicrophone(on: boolean) {
    this.calls.push(`microphone:${on}`);
    return Promise.resolve();
  }

  setCamera(on: boolean) {
    this.calls.push(`camera:${on}`);
    return Promise.resolve();
  }

  setScreenShare(on: boolean) {
    this.calls.push(`screen:${on}`);
    return Promise.resolve();
  }

  switchCamera(cameraId?: string) {
    this.calls.push(cameraId ? `switchCamera:${cameraId}` : 'switchCamera');
    return Promise.resolve();
  }

  switchMicrophone(microphoneId: string) {
    this.calls.push(`switchMicrophone:${microphoneId}`);
    return Promise.resolve();
  }

  startAudio() {
    this.calls.push('startAudio');
    return Promise.resolve();
  }

  clearDeviceError() {
    this.calls.push('clearDeviceError');
  }
}

export function participant(
  change: Partial<ParticipantView> & { id: string; name: string },
): ParticipantView {
  return {
    isLocal: false,
    isSpeaking: false,
    microphoneOn: false,
    camera: null,
    screen: null,
    audio: [],
    ...change,
  };
}
