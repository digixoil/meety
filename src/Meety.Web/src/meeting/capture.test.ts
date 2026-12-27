import { describe, expect, it, vi } from 'vitest';

// The SDK's track wrapper fails for the video track (no known real trigger; the raw tracks must
// still be stopped, since nothing else holds them).
vi.mock('livekit-client', async (importOriginal) => {
  const actual = await importOriginal<typeof import('livekit-client')>();
  const FailingVideoTrack = vi.fn(function () {
    throw new Error('cannot wrap');
  });
  class AudioTrack {
    stop = vi.fn();
    constructor(readonly mediaStreamTrack: MediaStreamTrack) {}
  }
  return { ...actual, LocalVideoTrack: FailingVideoTrack, LocalAudioTrack: AudioTrack };
});

const { captureTracks, listMicrophones } = await import('./capture');

describe('captureTracks', () => {
  it('stops every captured device when wrapping a track fails', async () => {
    const audio = { kind: 'audio', stop: vi.fn() };
    const video = { kind: 'video', stop: vi.fn() };
    Object.defineProperty(navigator, 'mediaDevices', {
      configurable: true,
      value: {
        getUserMedia: vi.fn(() => Promise.resolve({ getTracks: () => [audio, video] })),
      },
    });

    await expect(captureTracks({ microphone: true, camera: true })).rejects.toThrow('cannot wrap');

    expect(audio.stop).toHaveBeenCalled();
    expect(video.stop).toHaveBeenCalled();
  });
});

describe('listMicrophones', () => {
  const devices = (list: object[]) =>
    Object.defineProperty(navigator, 'mediaDevices', {
      configurable: true,
      value: { enumerateDevices: vi.fn(() => Promise.resolve(list)) },
    });
  const input = (deviceId: string, label: string, groupId: string) => ({
    kind: 'audioinput',
    deviceId,
    label,
    groupId,
  });
  const inUse = (deviceId: string) => ({ getSettings: () => ({ deviceId }) }) as MediaStreamTrack;

  it('leaves out Chrome\'s stand-ins and finds the microphone behind "Default"', async () => {
    devices([
      input('default', 'Default - Headset', 'g2'),
      input('communications', 'Communications - Headset', 'g2'),
      input('built-in', 'Built-in microphone', 'g1'),
      input('headset', 'Headset', 'g2'),
      { kind: 'videoinput', deviceId: 'cam', label: 'Camera', groupId: 'g3' },
    ]);

    expect(await listMicrophones(inUse('default'))).toEqual({
      microphones: [
        { id: 'built-in', label: 'Built-in microphone' },
        { id: 'headset', label: 'Headset' },
      ],
      activeId: 'headset',
    });
  });

  it('finds the microphone in use by its name where the id is not listed (Android)', async () => {
    // Android lists its microphones in one group, and the track may report an id of its own.
    devices([
      input('speaker', 'Speakerphone', 'g1'),
      input('earpiece', 'Headset earpiece', 'g1'),
      input('bt', 'Bluetooth headset', 'g1'),
    ]);
    const track = {
      label: 'Bluetooth headset',
      getSettings: () => ({ deviceId: 'unlisted' }),
    } as MediaStreamTrack;

    expect((await listMicrophones(track)).activeId).toBe('bt');
  });

  it('keeps a lone stand-in and names unnamed microphones', async () => {
    devices([input('default', '', 'g1')]);

    expect(await listMicrophones(inUse('default'))).toEqual({
      microphones: [{ id: 'default', label: 'Microphone 1' }],
      activeId: 'default',
    });
  });
});
