import { type Participant, Track, type TrackPublication } from 'livekit-client';
import { hasLiveTrack, toParticipantView } from './participantProjection';

let next = 0;
function publication(
  source: Track.Source,
  { muted = false, ended = false } = {},
): TrackPublication {
  next += 1;
  const track = {
    sid: `T${next}`,
    mediaStreamTrack: { id: `m${next}`, readyState: ended ? 'ended' : 'live' },
    attach: (element: HTMLMediaElement) => element,
    detach: (element: HTMLMediaElement) => element,
  };
  return { source, isMuted: muted, track } as unknown as TrackPublication;
}

function person(name: string, ...publications: TrackPublication[]): Participant {
  return {
    identity: `id-${name}`,
    name,
    isSpeaking: false,
    trackPublications: new Map(publications.map((item, index) => [`P${index}`, item])),
  } as unknown as Participant;
}

describe('participant projection', () => {
  it('shows only live tracks, and plays no own audio', () => {
    const remote = person(
      'Bob',
      publication(Track.Source.Microphone),
      publication(Track.Source.Camera, { muted: true }),
      publication(Track.Source.ScreenShare),
      publication(Track.Source.ScreenShareAudio),
    );
    const local = person('', publication(Track.Source.Microphone));

    const bob = toParticipantView(remote, false, false);
    const me = toParticipantView(local, true, false);

    expect(bob).toMatchObject({ name: 'Bob', isLocal: false, microphoneOn: true, camera: null });
    expect(bob.screen).not.toBeNull();
    expect(bob.audio).toHaveLength(2);
    expect(me).toMatchObject({ name: 'Guest', isLocal: true, microphoneOn: true, audio: [] });
  });

  it('keeps the same media reference for the same track', () => {
    const camera = publication(Track.Source.Camera);
    const first = toParticipantView(person('A', camera), false, false);
    const second = toParticipantView(person('A', camera), false, false);
    expect(second.camera).toBe(first.camera);
  });

  it('counts an ended track as off, except the own camera during a switch', () => {
    const camera = publication(Track.Source.Camera, { ended: true });
    expect(hasLiveTrack([camera], Track.Source.Camera)).toBe(false);
    expect(hasLiveTrack([camera], Track.Source.Camera, true)).toBe(true);
    expect(toParticipantView(person('A', camera), false, true).camera).toBeNull();
    expect(toParticipantView(person('A', camera), true, true).camera).not.toBeNull();
  });
});
