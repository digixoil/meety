import {
  cueNotes,
  playCue,
  resetSoundsForTests,
  setSoundsEnabled,
  soundsEnabled,
  unlockSounds,
} from './sounds';

/** Minimal Web Audio stand-in: records the frequency of every oscillator started. */
class FakeAudioContext {
  static started: number[] = [];
  static created = 0;
  state: AudioContextState = 'suspended';
  currentTime = 0;
  destination = {};
  constructor() {
    FakeAudioContext.created++;
  }
  resume() {
    this.state = 'running';
    return Promise.resolve();
  }
  createGain() {
    const param = { setValueAtTime: vi.fn(), exponentialRampToValueAtTime: vi.fn() };
    return { gain: param, connect: (next: unknown) => next };
  }
  createOscillator() {
    let frequency = 0;
    return {
      type: 'sine',
      frequency: { setValueAtTime: (value: number) => (frequency = value) },
      connect: (next: unknown) => next,
      start: () => FakeAudioContext.started.push(frequency),
      stop: vi.fn(),
    };
  }
}

describe('sounds', () => {
  beforeEach(() => {
    localStorage.clear();
    resetSoundsForTests();
    FakeAudioContext.started = [];
    FakeAudioContext.created = 0;
    vi.stubGlobal('AudioContext', FakeAudioContext);
  });
  afterEach(() => vi.unstubAllGlobals());

  it('is on by default; turning it off is remembered in this browser only', () => {
    expect(soundsEnabled()).toBe(true);
    setSoundsEnabled(false);
    expect(localStorage.getItem('meety.sounds')).toBe('off');
    expect(soundsEnabled()).toBe(false);
    setSoundsEnabled(true);
    expect(localStorage.getItem('meety.sounds')).toBeNull();
  });

  it('plays the notes of a cue: rising for arrivals, falling for departures', () => {
    playCue('joined', 1000);
    playCue('left', 1000);
    expect(FakeAudioContext.started).toEqual([...cueNotes.joined, ...cueNotes.left]);
    const [a = 0, b = 0] = cueNotes.joined;
    expect(b).toBeGreaterThan(a);
    const [c = 0, d = 0, e = 0] = cueNotes['self-left'];
    expect(c).toBeGreaterThan(d);
    expect(d).toBeGreaterThan(e);
  });

  it('contains a refused resume of the audio context', async () => {
    class RefusingContext extends FakeAudioContext {
      override resume() {
        return Promise.reject(new DOMException('not allowed', 'NotAllowedError'));
      }
    }
    vi.stubGlobal('AudioContext', RefusingContext);
    const unhandled = vi.fn();
    // Node's process (tests run in Node; the app's types are for browsers only).
    const { process } = globalThis as unknown as {
      process: { on(event: string, f: () => void): void; off(event: string, f: () => void): void };
    };
    process.on('unhandledRejection', unhandled);
    try {
      expect(() => unlockSounds()).not.toThrow();
      await new Promise((resolve) => setTimeout(resolve, 0));
      expect(unhandled).not.toHaveBeenCalled();
    } finally {
      process.off('unhandledRejection', unhandled);
    }
  });

  it('plays nothing when turned off', () => {
    setSoundsEnabled(false);
    playCue('joined');
    expect(FakeAudioContext.started).toEqual([]);
    expect(FakeAudioContext.created).toBe(0);
  });

  it('drops repeats of the same cue within 400 ms', () => {
    playCue('joined', 1000);
    playCue('joined', 1300);
    playCue('joined', 1500);
    expect(FakeAudioContext.started).toEqual([...cueNotes.joined, ...cueNotes.joined]);
  });

  it('creates one audio context, resumed from a click', () => {
    unlockSounds();
    unlockSounds();
    playCue('self-joined');
    expect(FakeAudioContext.created).toBe(1);
  });

  it('does nothing without Web Audio', () => {
    vi.stubGlobal('AudioContext', undefined);
    expect(() => {
      unlockSounds();
      playCue('joined');
    }).not.toThrow();
  });
});
