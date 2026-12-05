import { participant } from '../fakeSession';
import { tileList } from '../layout';
import type { MediaRef, ParticipantView } from '../session';
import { floatingTiles, floatingVideo } from './primary';

const media = (id: string): MediaRef => ({ id, attach: () => () => {} });
const me = (change: Partial<ParticipantView> = {}) =>
  participant({ id: 'me', name: 'Me', isLocal: true, ...change });
const bob = (change: Partial<ParticipantView> = {}) =>
  participant({ id: 'bob', name: 'Bob', ...change });
const cid = (change: Partial<ParticipantView> = {}) =>
  participant({ id: 'cid', name: 'Cid', ...change });

describe('floatingTiles', () => {
  it('shows the other participants with their screen shares, never the own tiles', () => {
    const tiles = tileList([
      me({ camera: media('m'), screen: media('ms') }),
      bob({ screen: media('bs') }),
      cid({ camera: media('c') }),
    ]);
    expect(floatingTiles(tiles).map((tile) => tile.key)).toEqual([
      'bob:camera',
      'bob:screen',
      'cid:camera',
    ]);
    expect(floatingTiles(tileList([me()]))).toEqual([]);
  });
});

describe('floatingVideo', () => {
  it('offers only the videos of others', () => {
    expect(floatingVideo(tileList([me({ camera: media('m') }), bob()]), null, null, false)).toBe(
      null,
    );
  });

  it('shows the maximized video, else the first one', () => {
    const tiles = tileList([me(), bob({ camera: media('b') }), cid({ camera: media('c') })]);
    expect(floatingVideo(tiles, 'cid:camera', null, false)?.key).toBe('cid:camera');
    expect(floatingVideo(tiles, null, null, false)?.key).toBe('bob:camera');
    // The own tile maximized: the first video of another participant.
    expect(floatingVideo(tiles, 'me:camera', null, false)?.key).toBe('bob:camera');
  });

  it('keeps the video shown while the player is open', () => {
    const tiles = tileList([bob({ camera: media('b') }), cid({ camera: media('c') })]);
    expect(floatingVideo(tiles, 'cid:camera', 'bob:camera', true)?.key).toBe('bob:camera');
    expect(floatingVideo(tiles, 'cid:camera', 'bob:camera', false)?.key).toBe('cid:camera');
  });

  it('moves to another video when the one shown goes away, also while open', () => {
    expect(
      floatingVideo(tileList([bob(), cid({ camera: media('c') })]), null, 'bob:camera', true)?.key,
    ).toBe('cid:camera');
    expect(floatingVideo(tileList([bob()]), null, 'bob:camera', true)).toBeNull();
  });
});
