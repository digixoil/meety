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

const { captureTracks } = await import('./capture');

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
