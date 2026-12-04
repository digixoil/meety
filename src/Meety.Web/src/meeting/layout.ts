import type { MediaRef, ParticipantView } from './session';

/** One video tile: a participant's camera (or avatar) or a participant's screen share. */
export interface TileView {
  key: string;
  kind: 'camera' | 'screen';
  participant: ParticipantView;
  media: MediaRef | null;
  label: string;
}

export function tileList(participants: ParticipantView[]): TileView[] {
  return participants.flatMap((participant) => {
    const name = participant.isLocal ? `${participant.name} (you)` : participant.name;
    const tiles: TileView[] = [
      {
        key: `${participant.id}:camera`,
        kind: 'camera',
        participant,
        media: participant.camera,
        label: name,
      },
    ];
    if (participant.screen) {
      tiles.push({
        key: `${participant.id}:screen`,
        kind: 'screen',
        participant,
        media: participant.screen,
        label: `${name}: screen`,
      });
    }
    return tiles;
  });
}

/** What the user chose: a tile they focused, or a screen share they sent back to the grid. */
export interface FocusChoice {
  manual: string | null;
  dismissedScreen: string | null;
}

export const noFocusChoice: FocusChoice = { manual: null, dismissedScreen: null };

/** The focused tile key, or null for the grid.
 * A manual choice wins while its tile exists; otherwise a screen share is focused automatically
 * (remote shares before the own one) unless the user sent that share back to the grid. A tile that
 * disappears (participant left, share stopped) never stays focused. */
export function focusedKey(tiles: TileView[], choice: FocusChoice): string | null {
  if (choice.manual && tiles.some((tile) => tile.key === choice.manual)) {
    return choice.manual;
  }
  const screens = tiles.filter(
    (tile) => tile.kind === 'screen' && tile.key !== choice.dismissedScreen,
  );
  const share = screens.find((tile) => !tile.participant.isLocal) ?? null;
  return share?.key ?? null;
}

/** Forgets choices whose tile is gone, so a share that ends and starts again counts as new (it is
 * focused automatically again). Returns the same object when nothing changes. */
export function forgetGone(tiles: TileView[], choice: FocusChoice): FocusChoice {
  const exists = (key: string | null) => key !== null && tiles.some((tile) => tile.key === key);
  const manual = exists(choice.manual) ? choice.manual : null;
  const dismissedScreen = exists(choice.dismissedScreen) ? choice.dismissedScreen : null;
  return manual === choice.manual && dismissedScreen === choice.dismissedScreen
    ? choice
    : { manual, dismissedScreen };
}

/** Choice after "Show all": clears the manual focus and dismisses an automatic screen focus. */
export function showAll(tiles: TileView[], choice: FocusChoice): FocusChoice {
  const current = focusedKey(tiles, choice);
  const isAutomatic = current !== null && current !== choice.manual;
  return { manual: null, dismissedScreen: isAutomatic ? current : choice.dismissedScreen };
}
