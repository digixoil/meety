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
    expect(floatingVideo(tileList([me({ camera: media('m') }), bob()]), null, null)).toBe(null);
  });

  it('shows the maximized video, else the first one', () => {
    const tiles = tileList([me(), bob({ camera: media('b') }), cid({ camera: media('c') })]);
    expect(floatingVideo(tiles, 'cid:camera', null)?.key).toBe('cid:camera');
    expect(floatingVideo(tiles, null, null)?.key).toBe('bob:camera');
    // The own tile maximized: the first video of another participant.
    expect(floatingVideo(tiles, 'me:camera', null)?.key).toBe('bob:camera');
  });

  it('follows a new maximized video, and otherwise stays with the one shown', () => {
    const tiles = tileList([bob({ camera: media('b') }), cid({ camera: media('c') })]);
    expect(floatingVideo(tiles, 'cid:camera', 'bob:camera')?.key).toBe('cid:camera');
    expect(floatingVideo(tiles, null, 'cid:camera')?.key).toBe('cid:camera');
  });

  it('moves to another video when the one shown goes away', () => {
    expect(
      floatingVideo(tileList([bob(), cid({ camera: media('c') })]), null, 'bob:camera')?.key,
    ).toBe('cid:camera');
    expect(floatingVideo(tileList([bob()]), null, 'bob:camera')).toBeNull();
  });
});
