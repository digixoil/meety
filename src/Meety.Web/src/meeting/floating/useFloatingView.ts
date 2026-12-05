import { useCallback, useEffect, useRef, useState, type RefObject } from 'react';
import {
  documentPictureInPicture,
  floatingSupport,
  floatingWindowSize,
  prepareFloatingDocument,
  watchWindowClosed,
  type FloatingSupport,
} from './platform';

export const floatingMessages = {
  openFailed: 'The browser did not open the floating view. You are still in the meeting.',
  setupFailed: 'The floating view could not be shown. You are still in the meeting.',
  noVideo:
    'There is no video to show in the floating view yet: it shows the video of another participant.',
  notReady: 'The video is not ready yet. Try again in a moment.',
  videoEnded: 'The floating view closed: there is no video to show.',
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
  /** The element the browser's video player shows (video floating view only). */
  videoRef: RefObject<HTMLVideoElement | null>;
  /** Opens (from a click: browsers require one), or closes when open; ignored while opening. */
  toggle(): void;
  /** Closes the floating view and asks the browser to bring the meeting's window forward. */
  returnToMeeting(): void;
  dismissMessage(): void;
}

/** The floating view's presentation state, for a meeting that stays owned by the meeting view:
 * opening, closing or losing the floating view never connects, leaves or touches a device. One
 * floating view at a time; every request has a number, and a result that arrives after a newer
 * request, a close, the end of the meeting or the view's unmount is closed again, never shown.
 *
 * `active`: the meeting is running (false once it ended). `hasVideo`: a remote video exists for
 * the browser's video player. */
export function useFloatingView({
  active,
  hasVideo,
}: {
  active: boolean;
  hasVideo: boolean;
}): FloatingView {
  const [support] = useState(() => floatingSupport());
  const [state, setState] = useState<State>(idle);
  const videoRef = useRef<HTMLVideoElement>(null);
  const generation = useRef(0);
  /** Closes what the current request opened (window or video player). */
  const handle = useRef<(() => void) | null>(null);
  const hasVideoNow = useRef(hasVideo);
  /** Set when the video player is closed because its video went away. */
  const videoGone = useRef(false);

  /** Makes every pending request stale and closes what is open; no state change. */
  const release = useCallback(() => {
    generation.current += 1;
    const close = handle.current;
    handle.current = null;
    close?.();
  }, []);

  // The end of the meeting and the view's unmount close the floating view and drop a pending
  // request (its window is closed when it arrives).
  useEffect(() => {
    if (!active) return;
    return release;
  }, [active, release]);

  useEffect(() => {
    hasVideoNow.current = hasVideo;
    if (support !== 'video' || hasVideo) return;
    // The video shown in the browser's player went away and there is no other: close it.
    const element = videoRef.current;
    if (element && element.ownerDocument.pictureInPictureElement === element) {
      videoGone.current = true;
      exitVideo(element);
    }
  }, [support, hasVideo]);

  function openDocument() {
    const api = documentPictureInPicture();
    if (!api) {
      setState({ ...idle, message: floatingMessages.openFailed });
      return;
    }
    const current = ++generation.current;
    setState({ phase: 'opening', container: null, message: null });
    // Called at once, inside the click: the browser requires the click for the request.
    let request: Promise<Window>;
    try {
      request = api.requestWindow(floatingWindowSize);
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
        handle.current = () => {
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
            handle.current = null;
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
    if (!element || !hasVideo) {
      setState({ ...idle, message: floatingMessages.noVideo });
      return;
    }
    if (element.readyState < HTMLMediaElement.HAVE_METADATA) {
      setState({ ...idle, message: floatingMessages.notReady });
      return;
    }
    const current = ++generation.current;
    videoGone.current = false;
    setState({ phase: 'opening', container: null, message: null });
    let request: Promise<unknown>;
    try {
      request = element.requestPictureInPicture();
    } catch (error) {
      request = Promise.reject(error);
    }
    request.then(
      () => {
        if (current !== generation.current || !hasVideoNow.current) {
          const gone = current === generation.current;
          exitVideo(element);
          if (gone) {
            generation.current += 1;
            setState({ ...idle, message: floatingMessages.videoEnded });
          }
          return;
        }
        const onLeave = () => {
          if (current !== generation.current) return;
          handle.current = null;
          generation.current += 1;
          setState({ ...idle, message: videoGone.current ? floatingMessages.videoEnded : null });
        };
        element.addEventListener('leavepictureinpicture', onLeave, { once: true });
        handle.current = () => {
          element.removeEventListener('leavepictureinpicture', onLeave);
          exitVideo(element);
        };
        setState({ phase: 'open', container: null, message: null });
      },
      () => {
        if (current === generation.current) {
          setState({ ...idle, message: floatingMessages.openFailed });
        }
      },
    );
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
    dismissMessage() {
      setState((current) => ({ ...current, message: null }));
    },
  };
}

function exitVideo(element: HTMLVideoElement) {
  const owner = element.ownerDocument;
  if (owner.pictureInPictureElement === element) {
    owner.exitPictureInPicture().catch(() => undefined);
  }
}
