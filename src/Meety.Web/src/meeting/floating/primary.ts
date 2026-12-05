import type { TileView } from '../layout';

/** The tile the floating view shows, by key; null when there is nothing to show.
 *
 * Order: the tile focused in the meeting view while it exists; a remote screen share; the
 * remote participant shown before while they are still there, unless they are quiet and another
 * remote participant speaks (sticky: no jumping between two people talking over each other);
 * a remote participant speaking; a remote camera; any remote participant; the own camera (only
 * when alone). The own screen share is never shown: it would show the screen inside itself. */
export function floatingPrimary(
  tiles: TileView[],
  focused: string | null,
  previous: string | null,
): string | null {
  const usable = tiles.filter((tile) => !(tile.participant.isLocal && tile.kind === 'screen'));
  if (focused && usable.some((tile) => tile.key === focused)) return focused;
  const share = usable.find((tile) => tile.kind === 'screen');
  if (share) return share.key;
  const remote = usable.filter((tile) => !tile.participant.isLocal);
  const kept = remote.find((tile) => tile.key === previous);
  const speaking = remote.find((tile) => tile.participant.isSpeaking);
  if (speaking && !kept?.participant.isSpeaking) return speaking.key;
  if (kept) return kept.key;
  const fallback = remote.find((tile) => tile.media) ?? remote[0] ?? usable[0];
  return fallback?.key ?? null;
}

/** The remote video the browser's video player shows (video Picture-in-Picture): like
 * `floatingPrimary`, but only remote tiles with video. While the player is open (`locked`),
 * the video it shows stays as long as it exists: a change of video can close the player or
 * need another click in some browsers. */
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
  const key = floatingPrimary(videos, focused, previous);
  return videos.find((tile) => tile.key === key) ?? null;
}
