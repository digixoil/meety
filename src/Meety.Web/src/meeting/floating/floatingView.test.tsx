import { act, fireEvent, render, renderHook, screen, within } from '@testing-library/react';
import { StrictMode } from 'react';
import { FakeSession, participant } from '../fakeSession';
import { MeetingView } from '../MeetingView';
import type { MediaRef, MeetingSnapshot, ParticipantView } from '../session';
import { floatingWindowSize } from './platform';
import { floatingMessages, useFloatingView } from './useFloatingView';

vi.mock('../sounds', () => ({
  playCue: vi.fn(),
  unlockSounds: vi.fn(),
  setSoundsEnabled: vi.fn(),
  soundsEnabled: vi.fn(() => true),
}));

const media = (id: string): MediaRef & { attach: ReturnType<typeof vi.fn> } => ({
  id,
  attach: vi.fn(() => () => {}),
});

const me = (change: Partial<ParticipantView> = {}) =>
  participant({ id: 'me', name: 'Alice', isLocal: true, ...change });
const bob = (change: Partial<ParticipantView> = {}) =>
  participant({ id: 'bob', name: 'Bob Stone', microphoneOn: true, ...change });

const connected = (participants = [me(), bob()]): Partial<MeetingSnapshot> => ({
  status: 'connected',
  participants,
});

/** A floating window: a real document of its own window (an iframe's), like the browser's. */
class FakeFloatingWindow extends EventTarget {
  private readonly frame = document.createElement('iframe');
  closed = false;
  constructor() {
    super();
    document.body.append(this.frame);
  }
  get document(): Document {
    return must(this.frame.contentDocument);
  }
  close = vi.fn(() => {
    if (this.closed) return;
    this.closed = true;
    this.dispatchEvent(new Event('pagehide'));
    this.frame.remove();
  });
  /** Closed by the browser without "pagehide" (replaced by another floating window). */
  closeSilently() {
    this.closed = true;
    this.frame.remove();
  }
}

function installDocumentPictureInPicture() {
  const windows: FakeFloatingWindow[] = [];
  const pending: { resolve: () => void; reject: (error: unknown) => void }[] = [];
  let mode: 'open' | 'hold' | 'reject' = 'open';
  const api = {
    window: null,
    requestWindow: vi.fn(() => {
      if (mode === 'reject') {
        return Promise.reject(Object.assign(new Error('no'), { name: 'NotAllowedError' }));
      }
      return new Promise<Window>((resolve, reject) => {
        const open = () => {
          const win = new FakeFloatingWindow();
          windows.push(win);
          resolve(win as unknown as Window);
        };
        if (mode === 'hold') pending.push({ resolve: open, reject });
        else open();
      });
    }),
  };
  Object.defineProperty(window, 'documentPictureInPicture', { configurable: true, value: api });
  return {
    api,
    windows,
    pending,
    set mode(value: typeof mode) {
      mode = value;
    },
  };
}

function renderMeeting(session = new FakeSession(), strict = false) {
  const view = (
    <MeetingView
      session={session}
      inviteUrl="https://meet.example.test/conference/x"
      onRejoin={vi.fn()}
      onGone={vi.fn()}
    />
  );
  const result = render(strict ? <StrictMode>{view}</StrictMode> : view);
  return { session, ...result };
}

function must<T>(value: T | null | undefined): T {
  if (value === null || value === undefined) throw new Error('missing');
  return value;
}

const floatingButton = () => screen.getByRole('button', { name: 'Floating view' });

async function openFloating(pip: ReturnType<typeof installDocumentPictureInPicture>) {
  fireEvent.click(floatingButton());
  await screen.findByText('Shown in the floating window');
  const win = must(pip.windows.at(-1));
  return { win, view: within(win.document.body) };
}

afterEach(() => {
  Reflect.deleteProperty(window, 'documentPictureInPicture');
  document.body.querySelectorAll('iframe').forEach((frame) => frame.remove());
});

describe('Floating view (interactive window)', () => {
  it('is not offered when the browser has no floating view', () => {
    const { session } = renderMeeting();
    act(() => session.emit(connected()));
    expect(screen.queryByRole('button', { name: 'Floating view' })).not.toBeInTheDocument();
  });

  it('opens one window with the same meeting, without connecting, leaving or capturing', async () => {
    const pip = installDocumentPictureInPicture();
    const { session } = renderMeeting();
    act(() => session.emit(connected()));

    const { win, view } = await openFloating(pip);

    expect(pip.api.requestWindow).toHaveBeenCalledTimes(1);
    // Sized for the one other participant (16:9 at 320 px wide).
    expect(pip.api.requestWindow).toHaveBeenCalledWith({ width: 320, height: 184 });
    expect(win.document.title).toBe('Meety');
    // The other participants only, no meeting controls.
    const list = view.getByRole('list', { name: 'Participants' });
    expect(within(list).getAllByRole('listitem')).toHaveLength(1);
    expect(within(list).getByText('Bob Stone')).toBeInTheDocument();
    expect(view.queryByText('Alice (you)')).not.toBeInTheDocument();
    expect(view.queryByRole('toolbar', { name: 'Meeting controls' })).not.toBeInTheDocument();
    expect(view.getByRole('button', { name: 'Back to the meeting' })).toBeInTheDocument();
    expect(view.getByRole('button', { name: 'Close floating view' })).toBeInTheDocument();
    expect(floatingButton()).toHaveAttribute('aria-pressed', 'true');
    // No second set of tiles in the meeting page.
    expect(screen.queryByRole('list', { name: 'Participants' })).not.toBeInTheDocument();
    expect(session.calls).toEqual(['connect']);
  });

  it('stacks every other participant with their screen shares, sized for up to three', async () => {
    const pip = installDocumentPictureInPicture();
    const { session } = renderMeeting();
    const cid = participant({ id: 'cid', name: 'Cid', camera: media('cid') });
    const dee = participant({ id: 'dee', name: 'Dee' });
    act(() =>
      session.emit(
        connected([me({ screen: media('mine') }), bob({ screen: media('bob-s') }), cid, dee]),
      ),
    );
    const { view } = await openFloating(pip);

    expect(pip.api.requestWindow).toHaveBeenCalledWith({ width: 320, height: 543 });
    const items = within(view.getByRole('list', { name: 'Participants' })).getAllByRole('listitem');
    expect(items.map((item) => item.querySelector('.tile-label')?.textContent)).toEqual([
      'Bob Stone',
      'Bob Stone: screen',
      'Cid',
      'Dee',
    ]);
    expect(view.queryByLabelText(/^Screen of Alice/u)).not.toBeInTheDocument();
  });

  it('fits its height to a joining or leaving participant where the browser allows it', async () => {
    const pip = installDocumentPictureInPicture();
    const { session } = renderMeeting();
    act(() => session.emit(connected()));
    const { win } = await openFloating(pip);
    const view = must(win.document.defaultView);
    const resizeBy = vi.spyOn(view, 'resizeBy').mockImplementation(() => {});
    const cid = participant({ id: 'cid', name: 'Cid' });

    act(() => session.emit(connected([me(), bob(), cid])));
    expect(resizeBy).toHaveBeenCalledWith(
      0,
      floatingWindowSize(2, view.innerWidth).height - view.innerHeight,
    );
    // Same participants again: no resize.
    act(() => session.emit(connected([me(), bob(), cid])));
    expect(resizeBy).toHaveBeenCalledTimes(1);

    // Without a recent click the browser refuses: the window keeps its size, nothing breaks.
    resizeBy.mockImplementation(() => {
      throw Object.assign(new Error('no gesture'), { name: 'NotAllowedError' });
    });
    act(() => session.emit(connected([me(), bob()])));
    expect(resizeBy).toHaveBeenCalledTimes(2);
    expect(within(win.document.body).getAllByRole('listitem')).toHaveLength(1);
    expect(session.calls).toEqual(['connect']);
  });

  it('says when nobody else is there, shows the reconnecting state and offers to turn on sound', async () => {
    const pip = installDocumentPictureInPicture();
    const { session } = renderMeeting();
    act(() => session.emit(connected([me()])));
    const { win, view } = await openFloating(pip);
    expect(view.getByText('Waiting for others')).toBeInTheDocument();
    expect(win.document.querySelector('.floating-empty svg.meety-symbol')).not.toBeNull();

    act(() => session.emit({ status: 'reconnecting', canPlayAudio: false }));
    expect(view.getByText('Connection lost. Reconnecting…')).toBeInTheDocument();
    fireEvent.click(view.getByRole('button', { name: 'Turn on sound' }));
    expect(session.calls).toEqual(['connect', 'startAudio']);
  });

  it('returns to the meeting page when the window is closed, still in the meeting', async () => {
    const pip = installDocumentPictureInPicture();
    const { session } = renderMeeting();
    act(() => session.emit(connected()));
    const { win } = await openFloating(pip);

    act(() => win.close());

    expect(await screen.findByRole('list', { name: 'Participants' })).toBeInTheDocument();
    expect(floatingButton()).toHaveAttribute('aria-pressed', 'false');
    expect(session.calls).toEqual(['connect']);
  });

  it('notices a window the browser closed without telling (replaced by another one)', async () => {
    const pip = installDocumentPictureInPicture();
    const { session } = renderMeeting();
    act(() => session.emit(connected()));
    const { win } = await openFloating(pip);

    win.closeSilently();

    expect(
      await screen.findByRole('list', { name: 'Participants' }, { timeout: 2000 }),
    ).toBeInTheDocument();
    expect(session.calls).toEqual(['connect']);
  });

  it('closes from the button, from the page and from the window, and can open again', async () => {
    const pip = installDocumentPictureInPicture();
    const { session } = renderMeeting();
    act(() => session.emit(connected()));

    const first = await openFloating(pip);
    fireEvent.click(floatingButton());
    expect(first.win.close).toHaveBeenCalled();

    const second = await openFloating(pip);
    fireEvent.click(screen.getByRole('button', { name: 'Show here' }));
    expect(second.win.close).toHaveBeenCalled();

    const focus = vi.spyOn(window, 'focus').mockImplementation(() => undefined);
    const third = await openFloating(pip);
    fireEvent.click(third.view.getByRole('button', { name: 'Close floating view' }));
    expect(third.win.close).toHaveBeenCalled();
    expect(focus).not.toHaveBeenCalled();

    const fourth = await openFloating(pip);
    fireEvent.click(fourth.view.getByRole('button', { name: 'Back to the meeting' }));
    expect(fourth.win.close).toHaveBeenCalled();
    expect(focus).toHaveBeenCalled();
    expect(await screen.findByRole('list', { name: 'Participants' })).toBeInTheDocument();
    expect(session.calls).toEqual(['connect']);
  });

  it('asks the browser once while a request is pending', () => {
    const pip = installDocumentPictureInPicture();
    pip.mode = 'hold';
    const { session } = renderMeeting();
    act(() => session.emit(connected()));

    fireEvent.click(floatingButton());
    fireEvent.click(floatingButton());

    expect(pip.api.requestWindow).toHaveBeenCalledTimes(1);
    expect(floatingButton()).toHaveAttribute('aria-disabled', 'true');
  });

  it('closes a window that arrives after leaving, and shows nothing in it', async () => {
    const pip = installDocumentPictureInPicture();
    pip.mode = 'hold';
    const { session } = renderMeeting();
    act(() => session.emit(connected()));
    fireEvent.click(floatingButton());

    act(() => void session.leave());
    await act(async () => must(pip.pending[0]).resolve());

    const win = must(pip.windows[0]);
    expect(win.close).toHaveBeenCalled();
    expect(screen.getByText('You left the meeting.')).toBeInTheDocument();
    expect(session.calls).toEqual(['connect', 'leave']);
  });

  it('closes a window that arrives after the view is gone', async () => {
    const pip = installDocumentPictureInPicture();
    pip.mode = 'hold';
    const { session, unmount } = renderMeeting();
    act(() => session.emit(connected()));
    fireEvent.click(floatingButton());

    unmount();
    await act(async () => must(pip.pending[0]).resolve());

    expect(must(pip.windows[0]).close).toHaveBeenCalled();
  });

  it('explains a refused request and keeps the meeting; a new click tries again', async () => {
    const pip = installDocumentPictureInPicture();
    pip.mode = 'reject';
    const { session } = renderMeeting();
    act(() => session.emit(connected()));

    fireEvent.click(floatingButton());

    expect(await screen.findByText(floatingMessages.openFailed)).toBeInTheDocument();
    expect(screen.getByRole('list', { name: 'Participants' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Dismiss' }));
    expect(screen.queryByText(floatingMessages.openFailed)).not.toBeInTheDocument();

    pip.mode = 'open';
    await openFloating(pip);
    expect(pip.api.requestWindow).toHaveBeenCalledTimes(2);
    expect(session.calls).toEqual(['connect']);
  });

  it('closes the window when the meeting ends, and the page explains', async () => {
    const pip = installDocumentPictureInPicture();
    const { session } = renderMeeting();
    act(() => session.emit(connected()));
    const { win } = await openFloating(pip);

    act(() => session.emit({ status: 'disconnected', endReason: 'connection-lost' }));

    expect(win.close).toHaveBeenCalled();
    expect(screen.getByText('The connection to the meeting was lost.')).toBeInTheDocument();
  });

  it('closes the window when the meeting view goes away', async () => {
    const pip = installDocumentPictureInPicture();
    const { session, unmount } = renderMeeting();
    act(() => session.emit(connected()));
    const { win } = await openFloating(pip);

    unmount();

    expect(win.close).toHaveBeenCalled();
  });

  it('keeps the one set of audio elements in the meeting page and announces in one place', async () => {
    const pip = installDocumentPictureInPicture();
    const { session } = renderMeeting();
    act(() => session.emit(connected([me(), bob({ audio: [media('bob-audio')] })])));
    const { win } = await openFloating(pip);

    expect(document.querySelectorAll('audio')).toHaveLength(1);
    expect(win.document.querySelectorAll('audio')).toHaveLength(0);
    const live = (root: ParentNode) => root.querySelectorAll('.visually-hidden[aria-live]');
    expect(live(win.document)).toHaveLength(1);
    expect(live(document)).toHaveLength(0);

    act(() => win.close());
    await screen.findByRole('list', { name: 'Participants' });
    expect(live(document)).toHaveLength(1);
  });

  it('opens and closes under StrictMode with one connection and no leave', async () => {
    const pip = installDocumentPictureInPicture();
    const { session } = renderMeeting(new FakeSession(), true);
    act(() => session.emit(connected()));
    const { win } = await openFloating(pip);
    act(() => win.close());
    await screen.findByRole('list', { name: 'Participants' });
    expect(session.calls).toEqual(['connect']);
  });
});

/** The browser's video player (phones, Safari) and canvas capture for the meeting indicator. */
function installVideoPlayer() {
  let shown: HTMLVideoElement | null = null;
  const player = {
    get shown() {
      return shown;
    },
    exit: vi.fn(async () => player.leave()),
    /** The browser's player closes. */
    leave() {
      const element = shown;
      shown = null;
      element?.dispatchEvent(new Event('leavepictureinpicture'));
    },
    /** The browser shows `element` in its player. */
    enter(element: HTMLVideoElement) {
      shown = element;
      element.dispatchEvent(new Event('enterpictureinpicture'));
      return {} as PictureInPictureWindow;
    },
    request: vi.fn(async function (this: HTMLVideoElement) {
      return player.enter(this);
    }),
    /** Every canvas stream made, with its track. */
    streams: [] as {
      track: { stop: ReturnType<typeof vi.fn>; requestFrame: ReturnType<typeof vi.fn> };
    }[],
    drawn: [] as string[],
  };
  Object.defineProperty(document, 'pictureInPictureEnabled', { configurable: true, value: true });
  Object.defineProperty(document, 'pictureInPictureElement', {
    configurable: true,
    get: () => shown,
  });
  Object.defineProperty(document, 'exitPictureInPicture', {
    configurable: true,
    value: player.exit,
  });
  Object.defineProperty(HTMLVideoElement.prototype, 'requestPictureInPicture', {
    configurable: true,
    value: player.request,
  });
  const context = new Proxy(
    {},
    {
      get: (_target, name) =>
        name === 'measureText'
          ? () => ({ width: 10 })
          : name === 'fillText'
            ? (text: string) => player.drawn.push(text)
            : () => undefined,
      set: () => true,
    },
  );
  Object.defineProperty(HTMLCanvasElement.prototype, 'getContext', {
    configurable: true,
    value: () => context,
  });
  Object.defineProperty(HTMLCanvasElement.prototype, 'captureStream', {
    configurable: true,
    value: () => {
      const track = { kind: 'video', stop: vi.fn(), requestFrame: vi.fn() };
      player.streams.push({ track });
      return { getVideoTracks: () => [track], getTracks: () => [track] };
    },
  });
  return player;
}

function removeVideoPlayer() {
  for (const name of [
    'pictureInPictureEnabled',
    'pictureInPictureElement',
    'exitPictureInPicture',
  ]) {
    Reflect.deleteProperty(document, name);
  }
  Reflect.deleteProperty(HTMLVideoElement.prototype, 'requestPictureInPicture');
  Reflect.deleteProperty(HTMLCanvasElement.prototype, 'getContext');
  Reflect.deleteProperty(HTMLCanvasElement.prototype, 'captureStream');
}

const indicator = () => must(document.querySelector<HTMLVideoElement>('video.floating-source'));
/** The indicator's video has its first picture (the browser's player needs one). */
const indicatorReady = () =>
  Object.defineProperty(indicator(), 'readyState', { configurable: true, value: 1 });

describe('Floating view (video player with the meeting indicator)', () => {
  let player: ReturnType<typeof installVideoPlayer>;
  beforeEach(() => {
    player = installVideoPlayer();
  });
  afterEach(removeVideoPlayer);

  async function openPlayer() {
    indicatorReady();
    fireEvent.click(floatingButton());
    await vi.waitFor(() => expect(floatingButton()).toHaveAttribute('aria-pressed', 'true'));
  }

  it('opens while alone: the indicator, not a video of anyone; no capture, no publishing', async () => {
    const { session } = renderMeeting();
    act(() => session.emit(connected([me()])));

    await openPlayer();

    expect(player.request).toHaveBeenCalledTimes(1);
    expect(player.shown).toBe(indicator());
    expect(indicator().dataset.status).toBe('waiting');
    expect(player.drawn).toContain('Waiting');
    expect(player.streams).toHaveLength(1);
    // The meeting page keeps its tiles; the session was only connected.
    expect(screen.getByRole('list', { name: 'Participants' })).toBeInTheDocument();
    expect(session.calls).toEqual(['connect']);
  });

  it('opens in a meeting with sound only, and never names anyone in the picture', async () => {
    const { session } = renderMeeting();
    act(() => session.emit(connected([me(), bob({ audio: [media('bob-audio')] })])));

    await openPlayer();

    expect(indicator().dataset.status).toBe('ongoing');
    expect(player.drawn).toContain('2');
    expect(player.drawn).toContain('In meeting');
    expect(player.drawn.join(' ')).not.toMatch(/Alice|Bob/u);
    // The meeting's own audio elements only.
    expect(document.querySelectorAll('audio')).toHaveLength(1);
  });

  it('stays the same while cameras, screen shares and the focused tile change; never attaches a video to it', async () => {
    const bobCamera = media('bob-camera');
    const bobScreen = media('bob-screen');
    const { session } = renderMeeting();
    act(() => session.emit(connected([me(), bob({ camera: bobCamera })])));
    const source = indicator().srcObject;
    await openPlayer();
    const frames = must(player.streams[0]).track.requestFrame.mock.calls.length;

    act(() => session.emit(connected([me(), bob()])));
    act(() => session.emit(connected([me(), bob({ camera: bobCamera, screen: bobScreen })])));
    fireEvent.click(screen.getByRole('button', { name: 'Focus Bob Stone' }));
    act(() => session.emit(connected([me(), bob({ camera: bobCamera })])));

    expect(player.shown).toBe(indicator());
    expect(indicator().srcObject).toBe(source);
    expect(player.streams).toHaveLength(1);
    expect(must(player.streams[0]).track.requestFrame.mock.calls.length).toBe(frames);
    expect(bobCamera.attach).not.toHaveBeenCalledWith(indicator());
    expect(bobScreen.attach).not.toHaveBeenCalledWith(indicator());
    expect(floatingButton()).toHaveAttribute('aria-pressed', 'true');
  });

  it('shows meaningful changes: someone joins or leaves, the connection is lost and back', async () => {
    const { session } = renderMeeting();
    act(() => session.emit(connected([me()])));
    await openPlayer();
    const track = must(player.streams[0]).track;
    const before = track.requestFrame.mock.calls.length;

    act(() => session.emit(connected([me(), bob()])));
    expect(indicator().dataset.status).toBe('ongoing');
    act(() => session.emit({ status: 'reconnecting' }));
    expect(indicator().dataset.status).toBe('reconnecting');
    expect(player.drawn).toContain('Reconnecting…');
    act(() => session.emit(connected([me()])));
    expect(indicator().dataset.status).toBe('waiting');

    expect(track.requestFrame.mock.calls.length - before).toBe(3);
    expect(player.shown).toBe(indicator());
  });

  it('closing the player keeps the meeting; it can open again', async () => {
    const { session } = renderMeeting();
    act(() => session.emit(connected()));
    await openPlayer();

    act(() => player.shown?.dispatchEvent(new Event('leavepictureinpicture')));
    expect(floatingButton()).toHaveAttribute('aria-pressed', 'false');

    await openPlayer();
    fireEvent.click(floatingButton()); // the page's button closes it
    expect(player.exit).toHaveBeenCalledTimes(1);
    expect(floatingButton()).toHaveAttribute('aria-pressed', 'false');
    expect(player.streams).toHaveLength(1);
    expect(session.calls).toEqual(['connect']);
  });

  it('sends its picture again while the player is open (at once and every second), never while closed', async () => {
    const { session } = renderMeeting();
    act(() => session.emit(connected()));
    const frames = () => must(player.streams[0]).track.requestFrame.mock.calls.length;
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] });
    try {
      const closed = frames();
      vi.advanceTimersByTime(5000);
      expect(frames()).toBe(closed);

      await openPlayer();
      expect(frames()).toBe(closed + 1);
      vi.advanceTimersByTime(3000);
      expect(frames()).toBe(closed + 4);

      act(() => player.shown?.dispatchEvent(new Event('leavepictureinpicture')));
      vi.advanceTimersByTime(5000);
      expect(frames()).toBe(closed + 4);
    } finally {
      vi.useRealTimers();
    }
  });

  it('leaving closes the player and stops the indicator stream', async () => {
    const { session } = renderMeeting();
    act(() => session.emit(connected()));
    await openPlayer();

    fireEvent.click(screen.getByRole('button', { name: 'Leave' }));

    expect(player.exit).toHaveBeenCalled();
    expect(player.shown).toBeNull();
    expect(must(player.streams[0]).track.stop).toHaveBeenCalledTimes(1);
    expect(document.querySelector('video.floating-source')).toBeNull();
  });

  it('asks the browser once while a request is pending, and closes a player that opens after leaving', async () => {
    const { session } = renderMeeting();
    act(() => session.emit(connected()));
    const element = indicator();
    let resolve = () => {};
    player.request.mockImplementationOnce(
      () =>
        new Promise<PictureInPictureWindow>((done) => {
          resolve = () => done(player.enter(element));
        }),
    );
    indicatorReady();
    fireEvent.click(floatingButton());
    fireEvent.click(floatingButton());
    expect(player.request).toHaveBeenCalledTimes(1);

    fireEvent.click(screen.getByRole('button', { name: 'Leave' }));
    await act(async () => resolve());

    // The late player is closed again at once.
    expect(player.exit).toHaveBeenCalledTimes(1);
    expect(player.shown).toBeNull();
  });

  it('explains a refused request and a player that is not ready; asks nothing then', async () => {
    const { session } = renderMeeting();
    act(() => session.emit(connected()));

    fireEvent.click(floatingButton());
    expect(screen.getByText(floatingMessages.notReady)).toBeInTheDocument();
    expect(player.request).not.toHaveBeenCalled();

    player.request.mockRejectedValueOnce(
      Object.assign(new Error('no'), { name: 'NotAllowedError' }),
    );
    indicatorReady();
    fireEvent.click(floatingButton());
    expect(await screen.findByText(floatingMessages.openFailed)).toBeInTheDocument();
    expect(floatingButton()).toHaveAttribute('aria-pressed', 'false');
    expect(session.calls).toEqual(['connect']);
  });

  it('stays open, and says so, when the browser refuses to close the player', async () => {
    const { session } = renderMeeting();
    act(() => session.emit(connected()));
    await openPlayer();
    player.exit.mockRejectedValueOnce(new Error('busy'));

    fireEvent.click(floatingButton());

    await vi.waitFor(() => expect(floatingButton()).toHaveAttribute('aria-pressed', 'true'));
    expect(player.shown).toBe(indicator());
    // Closing again works, and the browser's own close is followed as before.
    fireEvent.click(floatingButton());
    expect(floatingButton()).toHaveAttribute('aria-pressed', 'false');
    expect(player.shown).toBeNull();
  });

  it('is not offered without canvas capture (no indicator possible)', () => {
    Reflect.deleteProperty(HTMLCanvasElement.prototype, 'captureStream');
    const { session } = renderMeeting();
    act(() => session.emit(connected()));
    expect(screen.queryByRole('button', { name: 'Floating view' })).not.toBeInTheDocument();
    expect(document.querySelector('video.floating-source')).toBeNull();
  });

  it('explains when the indicator could not be made (no 2D drawing), and asks nothing', () => {
    Object.defineProperty(HTMLCanvasElement.prototype, 'getContext', {
      configurable: true,
      value: () => null,
    });
    const { session } = renderMeeting();
    act(() => session.emit(connected()));
    indicatorReady();
    fireEvent.click(floatingButton());
    expect(screen.getByText(floatingMessages.setupFailed)).toBeInTheDocument();
    expect(player.request).not.toHaveBeenCalled();
  });

  it('makes one live indicator under StrictMode, with one connection and no leave', async () => {
    const { session } = renderMeeting(new FakeSession(), true);
    act(() => session.emit(connected()));
    await openPlayer();
    const live = player.streams.filter((each) => each.track.stop.mock.calls.length === 0);
    expect(live).toHaveLength(1);
    expect(session.calls).toEqual(['connect']);
  });
});

/** The browser's player calls (opening and closing) answered when, and how, a test says: any
 * order of answers can be played through. These are simulated answers; real browsers decide the
 * order themselves. */
describe('Floating view, video player answers in any order', () => {
  let player: ReturnType<typeof installVideoPlayer>;
  beforeEach(() => {
    player = installVideoPlayer();
  });
  afterEach(removeVideoPlayer);

  interface Answer {
    succeed(): Promise<void>;
    fail(): Promise<void>;
  }

  function renderControlled() {
    const element = document.createElement('video');
    Object.defineProperty(element, 'srcObject', { configurable: true, value: {} });
    Object.defineProperty(element, 'readyState', { configurable: true, value: 1 });
    const opens: Answer[] = [];
    const closes: Answer[] = [];
    player.request.mockImplementation(
      () =>
        new Promise<PictureInPictureWindow>((resolve, reject) => {
          opens.push({
            succeed: () => act(async () => resolve(player.enter(element))),
            fail: () => act(async () => reject(new Error('refused'))),
          });
        }),
    );
    player.exit.mockImplementation(
      () =>
        new Promise<void>((resolve, reject) => {
          closes.push({
            succeed: () =>
              act(async () => {
                player.leave();
                resolve();
              }),
            fail: () => act(async () => reject(new Error('busy'))),
          });
        }),
    );
    const view = renderHook(() => useFloatingView({ active: true, tiles: 1 }));
    view.result.current.videoRef.current = element;
    const hook = () => view.result.current;
    return {
      element,
      hook,
      unmount: view.unmount,
      open: (index: number) => must(opens[index]),
      close: (index: number) => must(closes[index]),
      /** The view says "open" exactly when the browser's player shows the element. */
      expectInStep() {
        expect(hook().phase === 'open').toBe(player.shown === element);
      },
    };
  }

  it('a late answer to an older request leaves the newer request its player', async () => {
    const view = renderControlled();
    act(() => view.hook().toggle()); // first request
    act(() => view.hook().close()); // closed while it is still opening
    act(() => view.hook().toggle()); // second request
    expect(player.request).toHaveBeenCalledTimes(2);

    await view.open(0).succeed(); // the first answer arrives late
    expect(player.exit).not.toHaveBeenCalled();
    await view.open(1).succeed();

    expect(view.hook().phase).toBe('open');
    view.expectInStep();
    act(() => view.hook().close());
    await view.close(0).succeed();
    expect(view.hook().phase).toBe('idle');
    view.expectInStep();
  });

  it('closes a late player when the newer request failed first', async () => {
    const view = renderControlled();
    act(() => view.hook().toggle());
    act(() => view.hook().close());
    act(() => view.hook().toggle());

    await view.open(1).fail();
    expect(view.hook().message).toBe(floatingMessages.openFailed);
    await view.open(0).succeed(); // nobody wants this player any more

    expect(player.exit).toHaveBeenCalledTimes(1);
    await view.close(0).succeed();
    expect(view.hook().phase).toBe('idle');
    view.expectInStep();
  });

  it('shows a player an older request opened when the newer request then fails', async () => {
    const view = renderControlled();
    act(() => view.hook().toggle());
    act(() => view.hook().close());
    act(() => view.hook().toggle());

    await view.open(0).succeed(); // kept: the newer request still waits
    await view.open(1).fail();

    // The visitor asked for the player and it is there: shown as open, closed by the next click.
    expect(view.hook().phase).toBe('open');
    expect(view.hook().message).toBeNull();
    view.expectInStep();
    act(() => view.hook().toggle());
    await view.close(0).succeed();
    expect(view.hook().phase).toBe('idle');
    view.expectInStep();
  });

  it('shows a late player again when the browser refuses to close it', async () => {
    const view = renderControlled();
    act(() => view.hook().toggle());
    act(() => view.hook().close());

    await view.open(0).succeed();
    await view.close(0).fail();

    expect(view.hook().phase).toBe('open');
    view.expectInStep();
  });

  it('a refused close, answered after the next request, leaves that request its player', async () => {
    const view = renderControlled();
    act(() => view.hook().toggle());
    await view.open(0).succeed();
    act(() => view.hook().toggle()); // close
    act(() => view.hook().toggle()); // open again, before the browser answered the close

    await view.close(0).fail();
    await view.open(1).succeed();

    expect(view.hook().phase).toBe('open');
    view.expectInStep();
    act(() => view.hook().toggle());
    await view.close(1).succeed();
    expect(view.hook().phase).toBe('idle');
    view.expectInStep();
  });

  it('a refused close, then a failed request: the player that stayed is shown as open', async () => {
    const view = renderControlled();
    act(() => view.hook().toggle());
    await view.open(0).succeed();
    act(() => view.hook().toggle());
    act(() => view.hook().toggle());

    await view.close(0).fail();
    await view.open(1).fail();

    expect(view.hook().phase).toBe('open');
    view.expectInStep();
  });

  it('a close that completes after the next request opened: the view follows the browser', async () => {
    const view = renderControlled();
    act(() => view.hook().toggle());
    await view.open(0).succeed();
    act(() => view.hook().toggle());
    act(() => view.hook().toggle());

    await view.open(1).succeed(); // the player still showed the element
    expect(view.hook().phase).toBe('open');
    await view.close(0).succeed(); // and then it closed

    expect(view.hook().phase).toBe('idle');
    view.expectInStep();
  });

  it('closes a player that opens after the view is gone', async () => {
    const view = renderControlled();
    act(() => view.hook().toggle());
    view.unmount();

    await view.open(0).succeed();

    expect(player.exit).toHaveBeenCalledTimes(1);
    await view.close(0).succeed();
    expect(player.shown).toBeNull();
  });
});

describe('Floating view, automatic (Media Session)', () => {
  const handlers = new Map<string, (() => void) | null>();
  const setActionHandler = vi.fn((action: string, handler: (() => void) | null) => {
    handlers.set(action, handler);
  });
  beforeEach(() => {
    handlers.clear();
    setActionHandler.mockClear();
    Object.defineProperty(navigator, 'mediaSession', {
      configurable: true,
      value: { setActionHandler },
    });
  });
  afterEach(() => {
    Reflect.deleteProperty(navigator, 'mediaSession');
  });
  const systemRequest = () => must(handlers.get('enterpictureinpicture'))();

  it('opens the floating window when the browser asks (switching away), without a click', async () => {
    const pip = installDocumentPictureInPicture();
    const { session } = renderMeeting();
    act(() => session.emit(connected()));

    act(() => systemRequest());

    expect(await screen.findByText('Shown in the floating window')).toBeInTheDocument();
    expect(pip.api.requestWindow).toHaveBeenCalledTimes(1);
    // Asked again while open: stays open, no second window.
    act(() => systemRequest());
    expect(pip.api.requestWindow).toHaveBeenCalledTimes(1);
    expect(pip.windows[0]?.close).not.toHaveBeenCalled();
    expect(session.calls).toEqual(['connect']);
  });

  it('opens the video player with the indicator when the browser asks', async () => {
    const player = installVideoPlayer();
    try {
      const { session } = renderMeeting();
      act(() => session.emit(connected([me()])));
      indicatorReady();

      act(() => systemRequest());

      await vi.waitFor(() => expect(player.shown).toBe(indicator()));
      expect(session.calls).toEqual(['connect']);
    } finally {
      removeVideoPlayer();
    }
  });

  it('stops answering when the meeting ends and when the view goes away', () => {
    installDocumentPictureInPicture();
    const { session, unmount } = renderMeeting();
    act(() => session.emit(connected()));
    expect(handlers.get('enterpictureinpicture')).toBeTypeOf('function');

    act(() => session.emit({ status: 'disconnected', endReason: 'ended' }));
    expect(handlers.get('enterpictureinpicture')).toBeNull();

    unmount();
    expect(handlers.get('enterpictureinpicture')).toBeNull();
  });

  it('registers nothing without a floating view, and survives a browser that rejects the action', () => {
    const { session } = renderMeeting();
    act(() => session.emit(connected()));
    expect(setActionHandler).not.toHaveBeenCalled();

    installDocumentPictureInPicture();
    setActionHandler.mockImplementationOnce(() => {
      throw new TypeError('unknown action');
    });
    const second = renderMeeting();
    act(() => second.session.emit(connected()));
    expect(screen.getAllByRole('button', { name: 'Floating view' })).toHaveLength(1);
  });
});
