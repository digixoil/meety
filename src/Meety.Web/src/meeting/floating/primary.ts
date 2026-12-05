import type { TileView } from '../layout';

/** The tiles of the floating window (computers): the other participants, cameras (or initials)
 * and screen shares, in the meeting's order. The own tiles are not shown: the own screen share
 * would show the screen inside itself, and the own camera is on the page. */
export function floatingTiles(tiles: TileView[]): TileView[] {
  return tiles.filter((tile) => !tile.participant.isLocal);
}

/** The video the browser's video player shows (phones, Safari): the tile maximized in the
 * meeting view when it is another participant's video, else the first video of another
 * participant. While the player is open (`locked`) the video it shows stays as long as it
 * exists: a change of video can close the player or need another tap in some browsers. */
export function floatingVideo(
  tiles: TileView[],
  focused: string | null,
  previous: string | null,
  locked: boolean,
): TileView | null {
  const videos = tiles.filter((tile) => !tile.participant.isLocal && tile.media);
  if (locked) {
    const kept = videos.find((tile) => tile.key === previous);
    if (kept) return kept;
  }
  return videos.find((tile) => tile.key === focused) ?? videos[0] ?? null;
}
