import { useEffect } from 'react';

/** Keeps the screen on (no dimming, no screen lock, no screen saver) while `active`, where the
 * browser offers a screen wake lock. The browser drops the lock whenever the page is hidden, so it
 * is asked for again when the page is visible again. A refused lock (power saving, no permission)
 * only means the screen may turn off as usual; the meeting goes on. */
export function useWakeLock(active: boolean): void {
  useEffect(() => {
    if (!active || !('wakeLock' in navigator)) return;
    let stopped = false;
    let lock: WakeLockSentinel | null = null;
    let asking = false;

    const ask = async () => {
      if (stopped || asking || lock !== null || document.visibilityState !== 'visible') return;
      asking = true;
      try {
        const granted = await navigator.wakeLock.request('screen');
        if (stopped) {
          void granted.release().catch(() => undefined);
          return;
        }
        lock = granted;
        granted.addEventListener('release', () => {
          if (lock === granted) lock = null;
        });
      } catch {
        // Refused: the screen follows the device's own settings.
      } finally {
        asking = false;
      }
    };
    const onVisibility = () => void ask();

    void ask();
    document.addEventListener('visibilitychange', onVisibility);
    return () => {
      stopped = true;
      document.removeEventListener('visibilitychange', onVisibility);
      const held = lock;
      lock = null;
      void held?.release().catch(() => undefined);
    };
  }, [active]);
}
