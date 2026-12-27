import type { LocalTrack } from 'livekit-client';

type Device = 'microphone' | 'camera';

/** Tracks the session has captured but not yet published. It holds each one from the moment it
 * arrives, so Leave, a final disconnect or turning that device off stops it at once, also while
 * another device is still waiting for permission. Publishing hands a track over to its
 * publication; stopping is idempotent. */
export class PendingTracks {
  private readonly held = new Map<LocalTrack, Device>();

  /** Holds new captures; returns them for chaining. */
  hold(tracks: LocalTrack[], deviceOf: (track: LocalTrack) => Device): LocalTrack[] {
    for (const track of tracks) this.held.set(track, deviceOf(track));
    return tracks;
  }

  /** The track is published (its publication owns it now) or released elsewhere. */
  handOver(track: LocalTrack) {
    this.held.delete(track);
  }

  /** Stops the held tracks of a device, or every held track, synchronously. */
  stop(device?: Device) {
    for (const [track, of] of this.held) {
      if (device && of !== device) continue;
      track.stop();
      this.held.delete(track);
    }
  }
}
