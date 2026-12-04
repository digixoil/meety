import { participant } from './fakeSession';
import { focusedKey, forgetGone, noFocusChoice, showAll, tileList } from './layout';
import type { MediaRef } from './session';

const media = (id: string): MediaRef => ({ id, attach: () => () => undefined });
const me = participant({ id: 'me', name: 'Me', isLocal: true });
const bob = participant({ id: 'bob', name: 'Bob', camera: media('bob-cam') });
const sharingBob = participant({
  id: 'bob',
  name: 'Bob',
  camera: media('bob-cam'),
  screen: media('bob-screen'),
});
const sharingMe = participant({ id: 'me', name: 'Me', isLocal: true, screen: media('me-screen') });

describe('tileList', () => {
  it('makes one camera tile per participant plus one per screen share', () => {
    expect(tileList([me, sharingBob]).map((tile) => tile.key)).toEqual([
      'me:camera',
      'bob:camera',
      'bob:screen',
    ]);
    expect(tileList([me])[0]?.label).toBe('Me (you)');
  });
});

describe('focusedKey', () => {
  it('shows the grid by default', () => {
    expect(focusedKey(tileList([me, bob]), noFocusChoice)).toBeNull();
  });

  it('focuses the tile the user picked', () => {
    expect(focusedKey(tileList([me, bob]), { manual: 'bob:camera', dismissedScreen: null })).toBe(
      'bob:camera',
    );
  });

  it('returns to the grid when the picked tile disappears', () => {
    expect(focusedKey(tileList([me]), { manual: 'bob:camera', dismissedScreen: null })).toBeNull();
  });

  it('focuses a remote screen share automatically, but not the own one', () => {
    expect(focusedKey(tileList([me, sharingBob]), noFocusChoice)).toBe('bob:screen');
    expect(focusedKey(tileList([sharingMe, bob]), noFocusChoice)).toBeNull();
  });

  it('keeps a manual pick over an automatic screen share', () => {
    expect(
      focusedKey(tileList([me, sharingBob]), { manual: 'me:camera', dismissedScreen: null }),
    ).toBe('me:camera');
  });
});

describe('showAll', () => {
  it('dismisses an automatic screen focus so it does not come back', () => {
    const tiles = tileList([me, sharingBob]);
    const choice = showAll(tiles, noFocusChoice);
    expect(focusedKey(tiles, choice)).toBeNull();
  });

  it('clears a manual pick', () => {
    const tiles = tileList([me, bob]);
    expect(
      focusedKey(tiles, showAll(tiles, { manual: 'bob:camera', dismissedScreen: null })),
    ).toBeNull();
  });

  it('falls back to the screen share when the manual pick is gone, and then dismisses it', () => {
    const tiles = tileList([me, sharingBob]);
    const stale = { manual: 'carol:camera', dismissedScreen: null };
    expect(focusedKey(tiles, stale)).toBe('bob:screen');
    expect(focusedKey(tiles, showAll(tiles, stale))).toBeNull();
  });
});

describe('forgetGone', () => {
  it('forgets a dismissed share once it ends, so a new share by the same person is focused', () => {
    const dismissed = showAll(tileList([me, sharingBob]), noFocusChoice);
    const afterEnd = forgetGone(tileList([me, bob]), dismissed);
    expect(focusedKey(tileList([me, sharingBob]), afterEnd)).toBe('bob:screen');
  });

  it('keeps a dismissal and a manual pick while their tiles exist', () => {
    const tiles = tileList([me, sharingBob]);
    const choice = { manual: 'me:camera', dismissedScreen: 'bob:screen' };
    expect(forgetGone(tiles, choice)).toBe(choice);
  });

  it('forgets a manual pick whose tile is gone', () => {
    expect(forgetGone(tileList([me]), { manual: 'bob:camera', dismissedScreen: null })).toEqual(
      noFocusChoice,
    );
  });
});
