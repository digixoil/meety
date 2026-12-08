import { useEffect } from 'react';
import type { ScheduleInfo } from '../api';
import { recheckDelay } from '../schedule';

/** Keeps a shown schedule fresh without polling: asks again (`recheck`) just after its next
 * boundary, every few minutes while it runs past its end, and when the page becomes visible again
 * after a check fell due (sleep and background tabs delay timers). A hidden page is not asked about
 * until it is visible. `receivedAt` is when the schedule arrived (performance.now()); `recheck`
 * should be stable. Nothing runs while `paused` (in the meeting) or without a schedule. */
export function useScheduleRecheck(
  schedule: ScheduleInfo | null | undefined,
  receivedAt: { readonly current: number },
  recheck: () => void,
  paused: boolean,
) {
  useEffect(() => {
    if (!schedule || paused) return;
    const wait = recheckDelay(schedule);
    if (wait === null) return;
    const due = () => performance.now() - receivedAt.current >= wait;
    const timer = window.setTimeout(() => {
      if (document.visibilityState === 'visible') recheck();
    }, wait);
    const onVisible = () => {
      if (document.visibilityState === 'visible' && due()) recheck();
    };
    document.addEventListener('visibilitychange', onVisible);
    window.addEventListener('pageshow', onVisible);
    return () => {
      window.clearTimeout(timer);
      document.removeEventListener('visibilitychange', onVisible);
      window.removeEventListener('pageshow', onVisible);
    };
  }, [schedule, paused, receivedAt, recheck]);
}
