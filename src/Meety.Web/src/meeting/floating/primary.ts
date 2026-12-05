import type { TileView } from '../layout';

/** The tiles of the floating window (computers): the other participants, cameras (or initials)
 * and screen shares, in the meeting's order. The own tiles are not shown: the own screen share
 * would show the screen inside itself, and the own camera is on the page. */
export function floatingTiles(tiles: TileView[]): TileView[] {
  return tiles.filter((tile) => !tile.participant.isLocal);
}
