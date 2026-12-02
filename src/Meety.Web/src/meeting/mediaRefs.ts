import type { MediaRef } from './session';

/** The parts of a LiveKit track the UI needs to show it. */
export interface AttachableTrack {
  sid?: string;
  mediaStreamTrack: { id: string };
  attach(element: HTMLMediaElement): HTMLMediaElement;
  detach(element: HTMLMediaElement): HTMLMediaElement;
}

const refs = new WeakMap<AttachableTrack, MediaRef>();

/** One MediaRef per track for the track's whole life. Snapshots are rebuilt on every room event
 * (several times a second while people talk); a stable reference keeps React from detaching and
 * re-attaching the media element, which reloads the video (visible flicker) and the audio. */
export function stableMediaRef(track: AttachableTrack): MediaRef {
  let ref = refs.get(track);
  if (!ref) {
    ref = {
      id: track.sid ?? track.mediaStreamTrack.id,
      attach: (element) => {
        track.attach(element);
        return () => {
          track.detach(element);
        };
      },
    };
    refs.set(track, ref);
  }
  return ref;
}
