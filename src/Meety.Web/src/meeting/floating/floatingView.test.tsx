import { act, fireEvent, render, screen, within } from '@testing-library/react';
import { StrictMode } from 'react';
import { FakeSession, participant } from '../fakeSession';
import { MeetingView } from '../MeetingView';
import type { MediaRef, MeetingSnapshot, ParticipantView } from '../session';
import { floatingMessages } from './useFloatingView';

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
  await screen.findByText('The meeting is shown in the floating window.');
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
    expect(pip.api.requestWindow).toHaveBeenCalledWith({ width: 360, height: 320 });
    expect(win.document.title).toBe('Meety');
    expect(view.getByText('Bob Stone')).toBeInTheDocument();
    expect(view.getByText('2 participants')).toBeInTheDocument();
    expect(view.getByRole('toolbar', { name: 'Meeting controls' })).toBeInTheDocument();
    expect(floatingButton()).toHaveAttribute('aria-pressed', 'true');
    // No second set of tiles in the meeting page.
    expect(screen.queryByRole('list', { name: 'Participants' })).not.toBeInTheDocument();
    expect(session.calls).toEqual(['connect']);
  });

  it('controls the same session from the floating window, and leaving closes it', async () => {
    const pip = installDocumentPictureInPicture();
    const { session } = renderMeeting();
    act(() => session.emit(connected()));
    const { win, view } = await openFloating(pip);

    fireEvent.click(view.getByRole('button', { name: 'Microphone: off' }));
    act(() => session.emit({ microphoneOn: true }));
    fireEvent.click(view.getByRole('button', { name: 'Microphone: on' }));
    fireEvent.click(view.getByRole('button', { name: 'Leave' }));

    expect(session.calls).toEqual(['connect', 'microphone:true', 'microphone:false', 'leave']);
    expect(win.close).toHaveBeenCalled();
    expect(await screen.findByText('You left the meeting.')).toBeInTheDocument();
  });

  it('stops a device from the floating window while reconnecting, but starts none', async () => {
    const pip = installDocumentPictureInPicture();
    const { session } = renderMeeting();
    act(() => session.emit({ ...connected(), cameraOn: true }));
    const { view } = await openFloating(pip);
    act(() => session.emit({ status: 'reconnecting' }));

    expect(view.getByText('Connection lost. Reconnecting…')).toBeInTheDocument();
    fireEvent.click(view.getByRole('button', { name: 'Microphone: off' }));
    fireEvent.click(view.getByRole('button', { name: 'Camera: on' }));

    expect(session.calls).toEqual(['connect', 'camera:false']);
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
    fireEvent.click(screen.getByRole('button', { name: 'Show the meeting here' }));
    expect(second.win.close).toHaveBeenCalled();

    const third = await openFloating(pip);
    const focus = vi.spyOn(window, 'focus').mockImplementation(() => undefined);
    fireEvent.click(third.view.getByRole('button', { name: 'Back to the meeting window' }));
    expect(third.win.close).toHaveBeenCalled();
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

  it('shows a remote screen share, never the own one', async () => {
    const pip = installDocumentPictureInPicture();
    const { session } = renderMeeting();
    act(() => session.emit(connected([me({ screen: media('mine') }), bob()])));
    const { view } = await openFloating(pip);
    expect(view.getByText('Bob Stone')).toBeInTheDocument();
    expect(view.queryByLabelText(/^Screen of/u)).not.toBeInTheDocument();

    act(() => session.emit(connected([me(), bob({ screen: media('theirs') })])));
    expect(view.getByLabelText('Screen of Bob Stone')).toBeInTheDocument();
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

describe('Floating view (video player)', () => {
  let shown: HTMLVideoElement | null = null;
  const exit = vi.fn(async () => {
    const element = shown;
    shown = null;
    element?.dispatchEvent(new Event('leavepictureinpicture'));
  });
  const enter = (element: HTMLVideoElement) => {
    shown = element;
    element.dispatchEvent(new Event('enterpictureinpicture'));
    return {} as PictureInPictureWindow;
  };
  const request = vi.fn(async function (this: HTMLVideoElement) {
    return enter(this);
  });

  beforeEach(() => {
    shown = null;
    exit.mockClear();
    request.mockClear();
    Object.defineProperty(document, 'pictureInPictureEnabled', { configurable: true, value: true });
    Object.defineProperty(document, 'pictureInPictureElement', {
      configurable: true,
      get: () => shown,
    });
    Object.defineProperty(document, 'exitPictureInPicture', { configurable: true, value: exit });
    Object.defineProperty(HTMLVideoElement.prototype, 'requestPictureInPicture', {
      configurable: true,
      value: request,
    });
  });
  afterEach(() => {
    for (const name of [
      'pictureInPictureEnabled',
      'pictureInPictureElement',
      'exitPictureInPicture',
    ]) {
      Reflect.deleteProperty(document, name);
    }
    Reflect.deleteProperty(HTMLVideoElement.prototype, 'requestPictureInPicture');
  });

  const source = () => must(document.querySelector<HTMLVideoElement>('video.floating-source'));
  const ready = () =>
    Object.defineProperty(source(), 'readyState', { configurable: true, value: 1 });

  it('explains that there is no video yet and asks the browser nothing', () => {
    const { session } = renderMeeting();
    act(() => session.emit(connected([me({ camera: media('mine') }), bob()])));

    fireEvent.click(floatingButton());

    expect(screen.getByText(floatingMessages.noVideo)).toBeInTheDocument();
    expect(request).not.toHaveBeenCalled();
  });

  it('asks the visitor to try again while the video is not ready', () => {
    const { session } = renderMeeting();
    act(() => session.emit(connected([me(), bob({ camera: media('bob') })])));

    fireEvent.click(floatingButton());

    expect(screen.getByText(floatingMessages.notReady)).toBeInTheDocument();
    expect(request).not.toHaveBeenCalled();
  });

  it("shows a remote participant's video in the player; closing it changes nothing else", async () => {
    const video = media('bob');
    const { session } = renderMeeting();
    act(() => session.emit(connected([me(), bob({ camera: video })])));
    ready();

    fireEvent.click(floatingButton());

    await vi.waitFor(() => expect(floatingButton()).toHaveAttribute('aria-pressed', 'true'));
    expect(request).toHaveBeenCalledTimes(1);
    expect(shown).toBe(source());
    expect(video.attach).toHaveBeenCalledWith(source());
    // The meeting page keeps its tiles.
    expect(screen.getByRole('list', { name: 'Participants' })).toBeInTheDocument();

    act(() => shown?.dispatchEvent(new Event('leavepictureinpicture')));
    expect(floatingButton()).toHaveAttribute('aria-pressed', 'false');
    expect(session.calls).toEqual(['connect']);
  });

  it('closes the player with a note when its video goes away and no other exists', async () => {
    const { session } = renderMeeting();
    act(() => session.emit(connected([me(), bob({ camera: media('bob') })])));
    ready();
    fireEvent.click(floatingButton());
    await vi.waitFor(() => expect(floatingButton()).toHaveAttribute('aria-pressed', 'true'));

    act(() => session.emit(connected([me(), bob()])));

    expect(exit).toHaveBeenCalled();
    expect(await screen.findByText(floatingMessages.videoEnded)).toBeInTheDocument();
    expect(session.calls).toEqual(['connect']);
  });

  it('closes the player when leaving', async () => {
    const { session } = renderMeeting();
    act(() => session.emit(connected([me(), bob({ camera: media('bob') })])));
    ready();
    fireEvent.click(floatingButton());
    await vi.waitFor(() => expect(floatingButton()).toHaveAttribute('aria-pressed', 'true'));

    fireEvent.click(screen.getByRole('button', { name: 'Leave' }));

    expect(exit).toHaveBeenCalled();
  });

  it('explains a refused request', async () => {
    request.mockRejectedValueOnce(Object.assign(new Error('no'), { name: 'NotAllowedError' }));
    const { session } = renderMeeting();
    act(() => session.emit(connected([me(), bob({ camera: media('bob') })])));
    ready();

    fireEvent.click(floatingButton());

    expect(await screen.findByText(floatingMessages.openFailed)).toBeInTheDocument();
    expect(floatingButton()).toHaveAttribute('aria-pressed', 'false');
  });
});
