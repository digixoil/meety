import { type Participant, Track, type TrackPublication } from 'livekit-client';
import { stableMediaRef } from './mediaRefs';
import type { MediaRef, ParticipantView } from './session';

// The session's projection of LiveKit participants into what the meeting view shows: pure
// functions of the SDK objects, with no state of their own.

/** Whether the publications include a live track from the source. */
export function hasLiveTrack(
  publications: Iterable<TrackPublication>,
  source: Track.Source,
  switching = false,
): boolean {
  for (const publication of publications) {
    if (publication.source === source && isLive(publication, switching)) return true;
  }
  return false;
}

/** A track counts as on only while it captures: a stopped or ended track is off even while its
 * publication still exists (for example during a reconnect). The exception is the own camera or
 * microphone during a switch: the old device is stopped on purpose until the next one runs. */
function isLive(publication: TrackPublication, switching = false): boolean {
  const track = publication.track;
  if (!track) return false;
  if (
    switching &&
    (publication.source === Track.Source.Camera || publication.source === Track.Source.Microphone)
  ) {
    return true;
  }
  if (publication.isMuted) return false;
  return track.mediaStreamTrack?.readyState !== 'ended';
}

/** A participant as the meeting view shows it: only live tracks count; the own audio is never
 * played back. `switching`: the own camera or microphone is between two devices (counts as on). */
export function toParticipantView(
  participant: Participant,
  isLocal: boolean,
  switching: boolean,
): ParticipantView {
  let camera: MediaRef | null = null;
  let screen: MediaRef | null = null;
  const audio: MediaRef[] = [];
  let microphoneOn = false;
  for (const publication of participant.trackPublications.values()) {
    const track = publication.track;
    if (!track || !isLive(publication, isLocal && switching)) continue;
    switch (publication.source) {
      case Track.Source.Camera:
        camera = stableMediaRef(track);
        break;
      case Track.Source.ScreenShare:
        screen = stableMediaRef(track);
        break;
      case Track.Source.Microphone:
        microphoneOn = true;
        if (!isLocal) audio.push(stableMediaRef(track));
        break;
      case Track.Source.ScreenShareAudio:
        if (!isLocal) audio.push(stableMediaRef(track));
        break;
      default:
        break;
    }
  }
  return {
    id: participant.identity,
    name: participant.name || 'Guest',
    isLocal,
    isSpeaking: participant.isSpeaking,
    microphoneOn,
    camera,
    screen,
    audio,
  };
}

/** The new views, reusing each previous view that shows the same (and the previous list when
 * nothing changed): room events arrive several times a second while people talk, and unchanged
 * references let React and the snapshot's subscribers skip work. */
export function keepUnchanged(
  previous: ParticipantView[],
  next: ParticipantView[],
): ParticipantView[] {
  const byId = new Map(previous.map((view) => [view.id, view]));
  const merged = next.map((view) => {
    const old = byId.get(view.id);
    return old && sameView(old, view) ? old : view;
  });
  return merged.length === previous.length && merged.every((view, i) => view === previous[i])
    ? previous
    : merged;
}

function sameView(a: ParticipantView, b: ParticipantView): boolean {
  return (
    a.name === b.name &&
    a.isLocal === b.isLocal &&
    a.isSpeaking === b.isSpeaking &&
    a.microphoneOn === b.microphoneOn &&
    a.camera === b.camera &&
    a.screen === b.screen &&
    a.audio.length === b.audio.length &&
    a.audio.every((media, i) => media === b.audio[i])
  );
}
