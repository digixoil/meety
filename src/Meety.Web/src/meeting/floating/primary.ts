import type { TileView } from '../layout';

/** The tiles of the floating window (computers): the other participants, cameras (or initials)
 * and screen shares, in the meeting's order. The own tiles are not shown: the own screen share
 * would show the screen inside itself, and the own camera is on the page. */
export function floatingTiles(tiles: TileView[]): TileView[] {
  return tiles.filter((tile) => !tile.participant.isLocal);
}

/** The video the browser's video player shows (phones, Safari): the tile maximized in the
 * meeting view when it is another participant's video, also while the player is open (it
 * follows the choice); else the video shown before while it still exists (no jumping); else the
 * first video of another participant. */
export function floatingVideo(
  tiles: TileView[],
  focused: string | null,
  previous: string | null,
): TileView | null {
  const videos = tiles.filter((tile) => !tile.participant.isLocal && tile.media);
  return (
    videos.find((tile) => tile.key === focused) ??
    videos.find((tile) => tile.key === previous) ??
    videos[0] ??
    null
  );
}
