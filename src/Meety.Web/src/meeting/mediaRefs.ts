import type { MediaRef, VideoPresentation } from './session';

/** The parts of a LiveKit track the UI needs to show it. */
export interface AttachableTrack {
  sid?: string;
  mediaStreamTrack: { id: string };
  attach(element: HTMLMediaElement): HTMLMediaElement;
  detach(element: HTMLMediaElement): HTMLMediaElement;
  /** Remote video with adaptive stream (RemoteVideoTrack). */
  observeElementInfo?(view: VideoPresentation): void;
  stopObservingElementInfo?(view: VideoPresentation): void;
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
    const observe = track.observeElementInfo?.bind(track);
    const stop = track.stopObservingElementInfo?.bind(track);
    if (observe && stop) {
      ref.source = {
        track: () => track.mediaStreamTrack as MediaStreamTrack,
        observe: (view) => {
          observe(view);
          return () => stop(view);
        },
      };
    }
    refs.set(track, ref);
  }
  return ref;
}
