import { useCallback, useEffect, useEffectEvent, useRef, useState, type RefObject } from 'react';
import {
  documentPictureInPicture,
  floatingSupport,
  floatingWindowSize,
  prepareFloatingDocument,
  watchWindowClosed,
  type FloatingSupport,
} from './platform';

export const floatingMessages = {
  openFailed: 'The floating view did not open.',
  setupFailed: 'The floating view could not be shown.',
  notReady: 'The floating view is not ready. Try again.',
} as const;

type Phase = 'idle' | 'opening' | 'open';

interface State {
  phase: Phase;
  /** Root element in the floating window (interactive floating view only). */
  container: HTMLElement | null;
  message: string | null;
}

const idle: State = { phase: 'idle', container: null, message: null };

export interface FloatingView {
  support: FloatingSupport;
  phase: Phase;
  container: HTMLElement | null;
  message: string | null;
  /** The element the browser's video player shows: the meeting indicator (video floating view
   * only). */
  videoRef: RefObject<HTMLVideoElement | null>;
  /** Opens (from a click: browsers require one), or closes when open; ignored while opening. */
  toggle(): void;
  /** Closes the floating view and asks the browser to bring the meeting's window forward. */
  returnToMeeting(): void;
  /** Closes the floating view; the meeting window stays where it is. */
  close(): void;
  dismissMessage(): void;
}

/** The floating view's presentation state, for a meeting that stays owned by the meeting view:
 * opening, closing or losing the floating view never connects, leaves or touches a device. One
 * floating view at a time; every request has a number, and a result that arrives after a newer
 * request, a close, the end of the meeting or the view's unmount is closed again, never shown.
 * (One exception, for the video player: the player that a newer request asked for, see
 * `videoAnswered`.)
 *
 * In the page, the visitor's requests cannot overlap: the button is ignored while opening, and a
 * meeting that ended does not run again in the same view. Overlaps come from `close()` while
 * opening and from opening again before the browser answered a close; both are handled.
 *
 * `active`: the meeting is running (false once it ended). `tiles`: how many tiles the floating
 * window shows (its size). */
export function useFloatingView({
  active,
  tiles,
}: {
  active: boolean;
  tiles: number;
}): FloatingView {
  const [support] = useState(() => floatingSupport());
  const [state, setState] = useState<State>(idle);
  const videoRef = useRef<HTMLVideoElement>(null);
  const generation = useRef(0);
  /** The video request waiting for the browser's answer (0: none). Cleared by its answer,
   * whatever it is. */
  const pendingVideo = useRef(0);
  /** Closes what the current request opened (window or video player). */
  const closeOpened = useRef<(() => void) | null>(null);
  /** The tile count the open floating window was last sized for. */
  const sizedFor = useRef(tiles);
  /** The meeting runs (for callbacks that arrive after a render). */
  const meetingRunning = useRef(active);
  useEffect(() => {
    meetingRunning.current = active;
  }, [active]);

  /** Makes every pending request stale and closes what is open; no state change. */
  const release = useCallback(() => {
    generation.current += 1;
    const close = closeOpened.current;
    closeOpened.current = null;
    close?.();
  }, []);

  // The end of the meeting and the view's unmount close the floating view and drop a pending
  // request (its window is closed when it arrives).
  useEffect(() => {
    if (!active) return;
    return release;
  }, [active, release]);

  // Someone joined or left while the floating window is open: its height follows (at the width
  // the visitor left it), where the browser allows it. Browsers allow resizing only shortly after
  // a click; otherwise the tiles share the window's height (styles) and nothing is lost.
  const container = state.container;
  useEffect(() => {
    const win = container?.ownerDocument.defaultView;
    if (!win || sizedFor.current === tiles) return;
    sizedFor.current = tiles;
    const wanted = floatingWindowSize(tiles, win.innerWidth).height;
    try {
      win.resizeBy(0, wanted - win.innerHeight);
    } catch {
      // No recent click: the window keeps its size.
    }
  }, [container, tiles]);

  // Automatic floating view: browsers that support it (Chrome on computers; Chrome on Android
  // is preparing it) call this Media Session action when the visitor switches to another tab or
  // app during the call, and allow opening without a click. Registered only while the meeting
  // runs, and removed at its end, so it never acts on another meeting.
  const onSystemRequest = useEffectEvent(() => {
    if (!active || state.phase !== 'idle') return;
    if (support === 'document') openDocument();
    else if (support === 'video') openVideo();
  });
  useEffect(() => {
    if (!active || support === 'none') return;
    const media = navigator.mediaSession as MediaSession | undefined;
    if (!media || typeof media.setActionHandler !== 'function') return;
    const action = 'enterpictureinpicture' as MediaSessionAction;
    try {
      media.setActionHandler(action, () => onSystemRequest());
    } catch {
      return; // The browser does not know the action: no automatic floating view.
    }
    return () => {
      try {
        media.setActionHandler(action, null);
      } catch {
        // Nothing registered.
      }
    };
  }, [active, support]);

  function openDocument() {
    const api = documentPictureInPicture();
    if (!api) {
      setState({ ...idle, message: floatingMessages.openFailed });
      return;
    }
    const current = ++generation.current;
    setState({ phase: 'opening', container: null, message: null });
    sizedFor.current = tiles;
    // Called at once, inside the click: the browser requires the click for the request.
    let request: Promise<Window>;
    try {
      request = api.requestWindow(floatingWindowSize(tiles));
    } catch (error) {
      request = Promise.reject(error);
    }
    request.then(
      async (win) => {
        if (current !== generation.current) {
          win.close();
          return;
        }
        let stopWatching = () => {};
        closeOpened.current = () => {
          stopWatching();
          win.close();
        };
        try {
          const root = await prepareFloatingDocument(document, win.document);
          if (current !== generation.current) return; // closed meanwhile by release()
          if (win.closed) {
            release();
            setState(idle);
            return;
          }
          stopWatching = watchWindowClosed(win, () => {
            if (current !== generation.current) return;
            // Closed by the visitor or the browser: back to the meeting view, still in the meeting.
            closeOpened.current = null;
            generation.current += 1;
            setState(idle);
          });
          setState({ phase: 'open', container: root, message: null });
        } catch {
          if (current !== generation.current) return;
          release();
          setState({ ...idle, message: floatingMessages.setupFailed });
        }
      },
      () => {
        if (current === generation.current) {
          setState({ ...idle, message: floatingMessages.openFailed });
        }
      },
    );
  }

  function openVideo() {
    const element = videoRef.current;
    if (!element?.srcObject) {
      setState({ ...idle, message: floatingMessages.setupFailed });
      return;
    }
    if (element.readyState < HTMLMediaElement.HAVE_METADATA) {
      setState({ ...idle, message: floatingMessages.notReady });
      return;
    }
    const current = ++generation.current;
    pendingVideo.current = current;
    setState({ phase: 'opening', container: null, message: null });
    // Called at once, inside the click: the browser requires the click for the request. Never
    // queued behind an older request's answer: the click would have expired by then.
    let request: Promise<unknown>;
    try {
      request = element.requestPictureInPicture();
    } catch (error) {
      request = Promise.reject(error);
    }
    request.then(
      () => videoAnswered(element, current, false),
      () => videoAnswered(element, current, true),
    );
  }

  /** The browser answered video request `request`. There is one player and one element, so what
   * counts is whether the player shows the element now, not which request opened it: the current
   * request shows that player as open (also after its own failure: an older request may have
   * opened it), and an older answer closes it unless the current request still waits for its
   * answer or follows it already. */
  function videoAnswered(element: HTMLVideoElement, request: number, failed: boolean) {
    if (pendingVideo.current === request) pendingVideo.current = 0;
    if (request !== generation.current) {
      if (!videoOwned()) exitVideoPlayer(element, () => adoptUnowned(element));
    } else if (failed && element.ownerDocument.pictureInPictureElement !== element) {
      setState({ ...idle, message: floatingMessages.openFailed });
    } else {
      adoptVideo(element, request);
    }
  }

  /** The player shows the element: follow it until it closes (by the browser, the visitor, or a
   * close from here). A close the browser refuses leaves the player open, and the state says so
   * again (`exitVideoPlayer` reports it). */
  function adoptVideo(element: HTMLVideoElement, current = ++generation.current) {
    if (!meetingRunning.current || element.ownerDocument.pictureInPictureElement !== element) {
      if (current === generation.current) setState(idle);
      return;
    }
    const onLeave = () => {
      if (current !== generation.current) return;
      closeOpened.current = null;
      generation.current += 1;
      setState(idle);
    };
    element.addEventListener('leavepictureinpicture', onLeave, { once: true });
    closeOpened.current = () => {
      element.removeEventListener('leavepictureinpicture', onLeave);
      exitVideoPlayer(element, () => adoptUnowned(element));
    };
    setState({ phase: 'open', container: null, message: null });
  }

  /** The current request owns the player: it waits for the browser's answer, or follows the
   * player it adopted. Both facts are cleared when they end, so ownership never outlives them. */
  function videoOwned() {
    return pendingVideo.current === generation.current || closeOpened.current !== null;
  }

  /** The browser refused to close a player no request owns: it stays, so it is shown as open
   * again. A request that owns it meanwhile keeps it (and settles it itself). */
  function adoptUnowned(element: HTMLVideoElement) {
    if (!videoOwned()) adoptVideo(element);
  }

  const close = () => {
    release();
    setState(idle);
  };

  const phase = active ? state.phase : 'idle';
  return {
    support,
    phase,
    container: active ? state.container : null,
    message: active ? state.message : null,
    videoRef,
    toggle() {
      if (!active || phase === 'opening') return;
      if (phase === 'open') close();
      else if (support === 'document') openDocument();
      else if (support === 'video') openVideo();
    },
    returnToMeeting() {
      close();
      try {
        window.focus();
      } catch {
        // The browser may refuse; the visitor switches to the window themselves.
      }
    },
    close() {
      if (phase !== 'idle') close();
    },
    dismissMessage() {
      setState((current) => ({ ...current, message: null }));
    },
  };
}

/** Asks the browser to close its player when it shows `element`; `stillOpen` runs when the
 * browser refused and the player still shows it. */
function exitVideoPlayer(element: HTMLVideoElement, stillOpen: () => void) {
  const owner = element.ownerDocument;
  if (owner.pictureInPictureElement !== element) return;
  let request: Promise<void>;
  try {
    request = owner.exitPictureInPicture();
  } catch (error) {
    request = Promise.reject(error);
  }
  request.catch(() => {
    if (owner.pictureInPictureElement === element) stillOpen();
  });
}
