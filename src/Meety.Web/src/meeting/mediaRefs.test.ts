import { stableMediaRef, type AttachableTrack } from './mediaRefs';

function fakeTrack(id: string): AttachableTrack & { attached: HTMLMediaElement[] } {
  const attached: HTMLMediaElement[] = [];
  return {
    sid: id,
    mediaStreamTrack: { id: `${id}-media` },
    attached,
    attach: (element) => {
      attached.push(element);
      return element;
    },
    detach: (element) => {
      attached.splice(attached.indexOf(element), 1);
      return element;
    },
  };
}

describe('stableMediaRef', () => {
  it('returns the same reference for the same track, so elements are not re-attached', () => {
    const track = fakeTrack('TR_1');
    expect(stableMediaRef(track)).toBe(stableMediaRef(track));
  });

  it('returns a new reference for a new track', () => {
    expect(stableMediaRef(fakeTrack('TR_1'))).not.toBe(stableMediaRef(fakeTrack('TR_1')));
  });

  it('attaches and detaches the element through the track', () => {
    const track = fakeTrack('TR_2');
    const element = document.createElement('video');

    const detach = stableMediaRef(track).attach(element);
    expect(track.attached).toEqual([element]);
    detach();
    expect(track.attached).toEqual([]);
  });

  it('falls back to the media track id before the track has a server id', () => {
    const track = { ...fakeTrack('x'), sid: undefined };
    expect(stableMediaRef(track).id).toBe('x-media');
  });
});

describe('stableMediaRef video source', () => {
  it('offers the raw track and view reporting only for tracks with adaptive stream views', () => {
    expect(stableMediaRef(fakeTrack('TR_2')).source).toBeUndefined();

    const observeElementInfo = vi.fn();
    const stopObservingElementInfo = vi.fn();
    const track = { ...fakeTrack('TR_3'), observeElementInfo, stopObservingElementInfo };
    const source = stableMediaRef(track).source;
    expect(source?.track()).toBe(track.mediaStreamTrack);

    const view = {} as Parameters<NonNullable<typeof source>['observe']>[0];
    const stop = source?.observe(view);
    expect(observeElementInfo).toHaveBeenCalledWith(view);
    stop?.();
    expect(stopObservingElementInfo).toHaveBeenCalledWith(view);
  });
});
