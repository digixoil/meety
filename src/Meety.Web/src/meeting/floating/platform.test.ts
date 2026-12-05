import {
  documentPictureInPicture,
  floatingSupport,
  prepareFloatingDocument,
  watchWindowClosed,
} from './platform';

class Canvas {
  captureStream() {}
}

function fakeWindow(extra: Record<string, unknown> = {}, pictureInPictureEnabled = false) {
  return {
    document: { pictureInPictureEnabled },
    HTMLVideoElement: { prototype: {} },
    HTMLCanvasElement: Canvas,
    ...extra,
  } as unknown as Window;
}

describe('floatingSupport', () => {
  it('prefers the interactive window, then the video player, else none', () => {
    const requestWindow = vi.fn();
    expect(floatingSupport(fakeWindow({ documentPictureInPicture: { requestWindow } }))).toBe(
      'document',
    );
    class Video {
      requestPictureInPicture() {}
    }
    expect(floatingSupport(fakeWindow({ HTMLVideoElement: Video }, true))).toBe('video');
    // The video player, but no canvas capture for the meeting indicator: none.
    expect(
      floatingSupport(
        fakeWindow({ HTMLVideoElement: Video, HTMLCanvasElement: { prototype: {} } }, true),
      ),
    ).toBe('none');
    // The video API present but disabled (permissions policy, settings): none.
    expect(floatingSupport(fakeWindow({ HTMLVideoElement: Video }, false))).toBe('none');
    expect(floatingSupport(fakeWindow())).toBe('none');
    expect(documentPictureInPicture(fakeWindow({ documentPictureInPicture: {} }))).toBeNull();
  });
});

describe('prepareFloatingDocument', () => {
  afterEach(() => {
    document.head.innerHTML = '';
  });

  it('sets a neutral title and copies the page styles, with absolute style sheet addresses', async () => {
    document.head.innerHTML =
      '<style>.x{color:red}</style><link rel="stylesheet" href="/assets/app.css"><link rel="icon" href="/i.svg">';
    const target = document.implementation.createHTMLDocument('Meeting with Bob');
    const preparing = prepareFloatingDocument(document, target, 50);
    const link = target.head.querySelector('link');
    link?.dispatchEvent(new Event('load'));
    const root = await preparing;

    expect(target.title).toBe('Meety');
    expect(target.head.querySelector('style')?.textContent).toBe('.x{color:red}');
    expect(link?.getAttribute('href')).toBe(new URL('/assets/app.css', location.href).href);
    expect(target.head.querySelectorAll('link')).toHaveLength(1); // not the icon
    expect(root.className).toBe('floating-root');
    expect(target.body.contains(root)).toBe(true);
  });

  it('shows the view after a bounded wait when a style sheet never loads', async () => {
    document.head.innerHTML = '<link rel="stylesheet" href="/assets/app.css">';
    const target = document.implementation.createHTMLDocument('');
    const root = await prepareFloatingDocument(document, target, 20);
    expect(target.body.contains(root)).toBe(true);
  });
});

describe('watchWindowClosed', () => {
  class FakeWindow extends EventTarget {
    closed = false;
  }

  it('reports a closed window once, from "pagehide" or from its closed state', async () => {
    const win = new FakeWindow();
    const onClosed = vi.fn();
    watchWindowClosed(win as unknown as Window, onClosed, 10);
    win.dispatchEvent(new Event('pagehide'));
    win.closed = true;
    await new Promise((resolve) => setTimeout(resolve, 40));
    expect(onClosed).toHaveBeenCalledTimes(1);

    // A window replaced by another floating window closes without "pagehide".
    const silent = new FakeWindow();
    const onSilent = vi.fn();
    watchWindowClosed(silent as unknown as Window, onSilent, 10);
    silent.closed = true;
    await vi.waitFor(() => expect(onSilent).toHaveBeenCalledTimes(1));
  });

  it('reports nothing after it was stopped', async () => {
    const win = new FakeWindow();
    const onClosed = vi.fn();
    const stop = watchWindowClosed(win as unknown as Window, onClosed, 10);
    stop();
    win.closed = true;
    win.dispatchEvent(new Event('pagehide'));
    await new Promise((resolve) => setTimeout(resolve, 30));
    expect(onClosed).not.toHaveBeenCalled();
  });
});
