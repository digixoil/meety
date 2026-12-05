import { participant } from '../fakeSession';
import { tileList } from '../layout';
import type { MediaRef, ParticipantView } from '../session';
import { floatingPrimary, floatingVideo } from './primary';

const media = (id: string): MediaRef => ({ id, attach: () => () => {} });
const me = (change: Partial<ParticipantView> = {}) =>
  participant({ id: 'me', name: 'Me', isLocal: true, ...change });
const bob = (change: Partial<ParticipantView> = {}) =>
  participant({ id: 'bob', name: 'Bob', ...change });
const cid = (change: Partial<ParticipantView> = {}) =>
  participant({ id: 'cid', name: 'Cid', ...change });

describe('floatingPrimary', () => {
  it('shows the own camera only when alone, and nothing without participants', () => {
    expect(floatingPrimary([], null, null)).toBeNull();
    expect(floatingPrimary(tileList([me()]), null, null)).toBe('me:camera');
    expect(floatingPrimary(tileList([me({ camera: media('c') }), bob()]), null, null)).toBe(
      'bob:camera',
    );
  });

  it('never shows the own screen share', () => {
    const tiles = tileList([me({ screen: media('s') })]);
    expect(floatingPrimary(tiles, 'me:screen', null)).toBe('me:camera');
  });

  it('follows the focused tile while it exists, then a remote screen share', () => {
    const tiles = tileList([me(), bob({ screen: media('s') }), cid()]);
    expect(floatingPrimary(tiles, 'cid:camera', null)).toBe('cid:camera');
    expect(floatingPrimary(tiles, 'gone:camera', null)).toBe('bob:screen');
    expect(floatingPrimary(tiles, null, 'cid:camera')).toBe('bob:screen');
  });

  it('prefers a remote camera with video over an avatar', () => {
    expect(floatingPrimary(tileList([me(), bob(), cid({ camera: media('c') })]), null, null)).toBe(
      'cid:camera',
    );
  });

  it('moves to the remote participant speaking, and stays with them while the other is quiet', () => {
    const first = floatingPrimary(tileList([me(), bob(), cid({ isSpeaking: true })]), null, null);
    expect(first).toBe('cid:camera');
    // Cid stops: stays on Cid.
    expect(floatingPrimary(tileList([me(), bob(), cid()]), null, first)).toBe('cid:camera');
    // Both speak: stays on Cid (no jumping between two people talking over each other).
    expect(
      floatingPrimary(
        tileList([me(), bob({ isSpeaking: true }), cid({ isSpeaking: true })]),
        null,
        first,
      ),
    ).toBe('cid:camera');
    // Bob speaks while Cid is quiet: moves to Bob.
    expect(floatingPrimary(tileList([me(), bob({ isSpeaking: true }), cid()]), null, first)).toBe(
      'bob:camera',
    );
  });

  it('ignores the own speaking', () => {
    expect(floatingPrimary(tileList([me({ isSpeaking: true }), bob()]), null, null)).toBe(
      'bob:camera',
    );
  });

  it('moves on when the participant shown leaves', () => {
    expect(floatingPrimary(tileList([me(), cid()]), null, 'bob:camera')).toBe('cid:camera');
  });
});

describe('floatingVideo', () => {
  it('offers only remote video', () => {
    expect(floatingVideo(tileList([me({ camera: media('m') }), bob()]), null, null, false)).toBe(
      null,
    );
    expect(
      floatingVideo(tileList([me(), bob({ camera: media('b') })]), null, null, false)?.key,
    ).toBe('bob:camera');
  });

  it('keeps the video shown while the player is open, even when another participant speaks', () => {
    const tiles = tileList([
      bob({ camera: media('b') }),
      cid({ camera: media('c'), isSpeaking: true }),
    ]);
    expect(floatingVideo(tiles, null, 'bob:camera', true)?.key).toBe('bob:camera');
    expect(floatingVideo(tiles, null, 'bob:camera', false)?.key).toBe('cid:camera');
  });

  it('moves to another remote video when the one shown goes away, also while open', () => {
    const tiles = tileList([bob(), cid({ camera: media('c') })]);
    expect(floatingVideo(tiles, null, 'bob:camera', true)?.key).toBe('cid:camera');
    expect(floatingVideo(tileList([bob()]), null, 'bob:camera', true)).toBeNull();
  });
});
