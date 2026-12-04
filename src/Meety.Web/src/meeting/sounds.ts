import type { Cue } from './meetingEvents';

/** Short notification tones, synthesized with the Web Audio API (no sound files, nothing fetched).
 * Rising notes mean someone arrived, falling notes someone left; the visitor's own join and leave
 * use three notes, others two; a lost connection is a low pair. Quiet by design. */

const C5 = 523.25;
const E5 = 659.25;
const G5 = 783.99;
const A5 = 880;
const E4 = 329.63;
const C4 = 261.63;

export const cueNotes: Record<Cue, number[]> = {
  'self-joined': [C5, E5, G5],
  'self-left': [G5, E5, C5],
  joined: [E5, A5],
  left: [A5, E5],
  'connection-lost': [E4, C4],
};

const storageKey = 'meety.sounds';
const noteSpacing = 0.11;
const noteLength = 0.32;
const peak = 0.12;
const minimumGapMs = 400;

let context: AudioContext | null = null;
const lastPlayed = new Map<Cue, number>();

/** Whether the visitor wants sounds (default on); kept in this browser only. */
export function soundsEnabled(): boolean {
  try {
    return localStorage.getItem(storageKey) !== 'off';
  } catch {
    return true;
  }
}

export function setSoundsEnabled(on: boolean): void {
  try {
    if (on) localStorage.removeItem(storageKey);
    else localStorage.setItem(storageKey, 'off');
  } catch {
    // Storage blocked: the choice lasts until the page is closed.
  }
}

/** Creates or resumes the audio context. Call it from a click (Join, a control): browsers, iOS
 * Safari in particular, allow sound only after a user gesture. */
export function unlockSounds(): void {
  if (typeof AudioContext === 'undefined') return;
  try {
    context ??= new AudioContext();
    // Refused without a gesture: stays suspended, and the next click tries again.
    if (context.state === 'suspended') context.resume().catch(() => undefined);
  } catch {
    context = null;
  }
}

/** Plays a cue when sounds are on and audio is available; repeats of the same cue within 400 ms
 * are dropped (several people joining at once). Never throws. */
export function playCue(cue: Cue, now = Date.now()): void {
  if (!soundsEnabled()) return;
  const last = lastPlayed.get(cue);
  if (last !== undefined && now - last < minimumGapMs) return;
  unlockSounds();
  const audio = context;
  if (!audio || audio.state === 'closed') return;
  lastPlayed.set(cue, now);
  try {
    const start = audio.currentTime + 0.02;
    cueNotes[cue].forEach((frequency, index) => {
      const at = start + index * noteSpacing;
      const oscillator = audio.createOscillator();
      const gain = audio.createGain();
      oscillator.type = 'sine';
      oscillator.frequency.setValueAtTime(frequency, at);
      gain.gain.setValueAtTime(0.0001, at);
      gain.gain.exponentialRampToValueAtTime(peak, at + 0.015);
      gain.gain.exponentialRampToValueAtTime(0.0001, at + noteLength);
      oscillator.connect(gain).connect(audio.destination);
      oscillator.start(at);
      oscillator.stop(at + noteLength + 0.02);
    });
  } catch {
    // Audio is a nicety: never break the meeting over it.
  }
}

/** For tests: forget the context and the throttle. */
export function resetSoundsForTests(): void {
  context = null;
  lastPlayed.clear();
}
