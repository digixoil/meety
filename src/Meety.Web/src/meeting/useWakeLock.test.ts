import { act, renderHook } from '@testing-library/react';
import { StrictMode } from 'react';
import { useWakeLock } from './useWakeLock';

class FakeLock extends EventTarget {
  released = false;
  async release() {
    if (this.released) return;
    this.released = true;
    this.dispatchEvent(new Event('release'));
  }
}

let locks: FakeLock[];
let request: ReturnType<typeof vi.fn>;
let visibility: DocumentVisibilityState;

function setVisibility(state: DocumentVisibilityState) {
  visibility = state;
  document.dispatchEvent(new Event('visibilitychange'));
}

const held = () => locks.filter((lock) => !lock.released).length;

beforeEach(() => {
  locks = [];
  visibility = 'visible';
  request = vi.fn(async () => {
    const lock = new FakeLock();
    locks.push(lock);
    return lock;
  });
  Object.defineProperty(navigator, 'wakeLock', { configurable: true, value: { request } });
  Object.defineProperty(document, 'visibilityState', {
    configurable: true,
    get: () => visibility,
  });
});

afterEach(() => {
  Reflect.deleteProperty(navigator, 'wakeLock');
  Reflect.deleteProperty(document, 'visibilityState');
});

test('holds the screen while active and lets it go afterwards', async () => {
  const { rerender, unmount } = renderHook(({ active }) => useWakeLock(active), {
    initialProps: { active: true },
    wrapper: StrictMode,
  });
  await act(async () => {});
  expect(request).toHaveBeenCalledWith('screen');
  expect(held()).toBe(1); // StrictMode's second effect run does not leave a second lock

  rerender({ active: false });
  await act(async () => {});
  expect(held()).toBe(0);

  rerender({ active: true });
  await act(async () => {});
  expect(held()).toBe(1);
  unmount();
  await act(async () => {});
  expect(held()).toBe(0);
});

test('asks again when the page is visible again', async () => {
  renderHook(() => useWakeLock(true));
  await act(async () => {});
  expect(held()).toBe(1);

  // The browser drops the lock when the page is hidden.
  await act(async () => {
    setVisibility('hidden');
    await locks[0]?.release();
  });
  expect(held()).toBe(0);
  expect(request).toHaveBeenCalledTimes(1);

  await act(async () => setVisibility('visible'));
  expect(request).toHaveBeenCalledTimes(2);
  expect(held()).toBe(1);
});

test('does not ask while hidden or when not active', async () => {
  visibility = 'hidden';
  const { rerender } = renderHook(({ active }) => useWakeLock(active), {
    initialProps: { active: true },
  });
  await act(async () => {});
  expect(request).not.toHaveBeenCalled();

  rerender({ active: false });
  await act(async () => setVisibility('visible'));
  expect(request).not.toHaveBeenCalled();
});

test('a lock granted after the meeting ended is let go at once', async () => {
  let grant: (lock: FakeLock) => void = () => undefined;
  request.mockImplementationOnce(
    () =>
      new Promise<FakeLock>((resolve) => {
        grant = resolve;
      }),
  );
  const { unmount } = renderHook(() => useWakeLock(true));
  unmount();
  const late = new FakeLock();
  locks.push(late);
  await act(async () => grant(late));
  expect(late.released).toBe(true);
});

test('a refused lock or a browser without wake lock changes nothing', async () => {
  request.mockRejectedValueOnce(new DOMException('Battery saver', 'NotAllowedError'));
  const { unmount } = renderHook(() => useWakeLock(true));
  await act(async () => {});
  expect(held()).toBe(0);
  unmount();

  Reflect.deleteProperty(navigator, 'wakeLock');
  expect(() => renderHook(() => useWakeLock(true)).unmount()).not.toThrow();
});
