import { canShowStatus } from './statusFeed';

/** Browser parts of the floating view: Document Picture-in-Picture (an always-on-top window
 * with the other participants' tiles) and video Picture-in-Picture (the browser's floating
 * player, showing a meeting indicator Meety draws). Both are detected at run time; neither
 * changes the meeting session. */

/** The Document Picture-in-Picture API (Chromium browsers; not in TypeScript's DOM types). */
export interface DocumentPictureInPicture {
  requestWindow(options?: { width?: number; height?: number }): Promise<Window>;
  readonly window: Window | null;
}

export type FloatingSupport = 'document' | 'video' | 'none';

export function documentPictureInPicture(win: Window = window): DocumentPictureInPicture | null {
  const api = (win as Window & { documentPictureInPicture?: DocumentPictureInPicture })
    .documentPictureInPicture;
  return api && typeof api.requestWindow === 'function' ? api : null;
}

/** The floating view this browser offers: the window where it exists, else the browser's video
 * player with the meeting indicator (Safari, Chrome on Android; needs canvas capture for the
 * indicator), else none (the button is not shown). */
export function floatingSupport(win: Window = window): FloatingSupport {
  if (documentPictureInPicture(win)) return 'document';
  const video = (win as Window & { HTMLVideoElement?: typeof HTMLVideoElement }).HTMLVideoElement;
  if (
    win.document.pictureInPictureEnabled === true &&
    typeof video?.prototype.requestPictureInPicture === 'function' &&
    canShowStatus(win)
  ) {
    return 'video';
  }
  return 'none';
}

/** Size of the floating window for `tiles` tiles stacked at 16:9 at `width` (up to three at
 * full size; more share the height, see the styles); the browser may choose another size and
 * lets the visitor resize it. */
export function floatingWindowSize(tiles: number, width = 320): { width: number; height: number } {
  const tileHeight = (width - 8) * (9 / 16);
  const rows = Math.min(Math.max(tiles, 1), 3);
  return { width, height: Math.round(rows * tileHeight + (rows - 1) * 4 + 8) };
}
/** How long the floating window waits for its style sheets before showing anyway. */
export const styleWaitMs = 3000;
/** How often an open floating window is checked for having closed without a "pagehide" (a
 * window replaced by another Picture-in-Picture request closes silently). */
export const closedCheckMs = 500;

/** Prepares the floating window's document: neutral title (no meeting link or names in the
 * system's window list), the page's own style sheets (same origin, so the same security policy
 * applies), and an empty root element for the view. Resolves once the style sheets have loaded,
 * failed or `styleWaitMs` passed: an unstyled view is still usable. */
export async function prepareFloatingDocument(
  source: Document,
  target: Document,
  waitMs = styleWaitMs,
): Promise<HTMLElement> {
  target.title = 'Meety';
  target.documentElement.lang = source.documentElement.lang || 'en';
  const loads: Promise<void>[] = [];
  for (const node of source.head.querySelectorAll('link[rel="stylesheet"], style')) {
    const copy = target.importNode(node, true) as HTMLElement;
    // By tag name: `instanceof` does not work across documents of different windows.
    if (copy.tagName === 'LINK') {
      // The absolute address: the floating document has no base address of its own.
      (copy as HTMLLinkElement).href = (node as HTMLLinkElement).href;
      loads.push(
        new Promise<void>((resolve) => {
          copy.addEventListener('load', () => resolve(), { once: true });
          copy.addEventListener('error', () => resolve(), { once: true });
        }),
      );
    }
    target.head.append(copy);
  }
  if (loads.length > 0) {
    let timer: ReturnType<typeof setTimeout> | undefined;
    await Promise.race([
      Promise.all(loads),
      new Promise<void>((resolve) => {
        timer = setTimeout(resolve, waitMs);
      }),
    ]);
    clearTimeout(timer);
  }
  target.body.className = 'floating-body';
  const root = target.createElement('div');
  root.className = 'floating-root';
  target.body.append(root);
  return root;
}

/** Calls `onClosed` once when the floating window goes away: closed by the visitor, by the
 * browser, or replaced by another floating window (which fires no "pagehide"). Returns the
 * function that stops watching. */
export function watchWindowClosed(
  win: Window,
  onClosed: () => void,
  checkMs = closedCheckMs,
): () => void {
  let done = false;
  const finish = () => {
    if (done) return;
    stop();
    onClosed();
  };
  const timer = setInterval(() => {
    if (win.closed) finish();
  }, checkMs);
  function stop() {
    done = true;
    clearInterval(timer);
    win.removeEventListener('pagehide', finish);
  }
  win.addEventListener('pagehide', finish);
  return stop;
}
