import { participant } from '../fakeSession';
import { tileList } from '../layout';
import type { MediaRef, ParticipantView } from '../session';
import { floatingTiles } from './primary';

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
