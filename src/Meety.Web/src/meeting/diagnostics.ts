/** What the browser reports about a meeting when the server asks for it (its Diagnostic
 * observability profile): connecting, reconnections, why the meeting ended here, devices,
 * connection quality and media statistics, page errors. The server records each report in the
 * trace of this participant's join, so a developer sees both sides of a meeting in one place.
 *
 * Only fixed words and numbers are sent: event names, outcomes and attribute values from the
 * server's catalog. Never names, device labels, addresses, links or error messages. Off unless the
 * join answer gives a capability (only reports carrying it are taken); then reports go out every
 * few seconds and once more when the meeting ends. */

export type DiagnosticName =
  | 'session.connect'
  | 'session.reconnecting'
  | 'session.reconnected'
  | 'session.disconnected'
  | 'connection.quality'
  | 'media.stats'
  | 'device.start'
  | 'device.stop'
  | 'device.lost'
  | 'camera.switch'
  | 'microphone.switch'
  | 'camera.background'
  | 'audio.playback'
  | 'participants.changed'
  | 'page.error';

export interface DiagnosticEvent {
  name: DiagnosticName;
  outcome?: string;
  /** How long it took, for events that are a step (connecting, starting a device). */
  durationMs?: number;
  attributes?: Record<string, string | number>;
}

export interface MeetingDiagnostics {
  record(event: DiagnosticEvent): void;
  /** Sends what is left and stops; later events are ignored. */
  close(): void;
}

/** Diagnostics switched off: nothing is kept or sent. */
export const noDiagnostics: MeetingDiagnostics = {
  record: () => undefined,
  close: () => undefined,
};

export const diagnosticsEndpoint = '/api/diagnostics/browser';
const flushIntervalMs = 5000;
const maxBatch = 20;
/** The server takes at most 50 events a report; anything beyond that is dropped here. */
const maxQueued = 50;
/** A report not answered by then counts as not arrived. */
const sendTimeoutMs = 5000;
/** How often one event is sent before it is given up. */
const maxAttempts = 3;

/** Samples that come again soon: the first to give way when the queue is full, so that what
 * happened (a reconnection, why the meeting ended, a device failure) is kept. */
const routine = new Set<DiagnosticName>([
  'media.stats',
  'connection.quality',
  'participants.changed',
]);

interface Queued extends DiagnosticEvent {
  at: number;
  attempts: number;
}

export interface DiagnosticsOptions {
  /** Resolves to the answer's HTTP status, or 0 when none came (network, timeout). */
  send?: (body: string) => Promise<number>;
  now?: () => number;
  setInterval?: (callback: () => void, ms: number) => unknown;
  clearInterval?: (handle: unknown) => void;
  /** Where page errors are listened for (the window). */
  errors?: Pick<Window, 'addEventListener' | 'removeEventListener'>;
}

/** Sends with keepalive, so the last report survives the page closing, and a deadline. Never
 * throws: diagnostics never disturb the meeting, and a failed report is not itself reported. */
function sendReport(body: string): Promise<number> {
  try {
    return fetch(diagnosticsEndpoint, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body,
      keepalive: true,
      credentials: 'same-origin',
      signal:
        typeof AbortSignal.timeout === 'function' ? AbortSignal.timeout(sendTimeoutMs) : undefined,
    }).then(
      (response) => response.status,
      () => 0,
    );
  } catch {
    return Promise.resolve(0);
  }
}

/** What to do with a report, by the server's answer. */
function verdict(status: number): 'done' | 'stop' | 'drop' | 'retry' {
  if (status >= 200 && status < 300) return 'done';
  // Not taken here (the server does not ask for reports, or this capability is not valid): stop.
  if (status === 401 || status === 403 || status === 404) return 'stop';
  if (status === 0 || status === 408 || status === 429 || status >= 500) return 'retry';
  return 'drop'; // the report itself was not acceptable: sending it again would not help
}

/** Keeps the queue within its bound: the oldest routine sample goes first, else the oldest event,
 * so the newest events (the end of a meeting) stay. */
function bounded(queue: Queued[]): Queued[] {
  const kept = [...queue];
  while (kept.length > maxQueued) {
    const index = kept.findIndex((event) => routine.has(event.name));
    kept.splice(index >= 0 ? index : 0, 1);
  }
  return kept;
}

/** Best effort, in bounded memory: a report that did not arrive is sent again with the next one
 * (each event at most three times); one the server refuses for good stops the reports. Nothing is
 * stored beyond the page; a report in flight when the meeting ends is sent again if it fails, as
 * long as the page lives. */
export function createDiagnostics(
  capability: string,
  options: DiagnosticsOptions = {},
): MeetingDiagnostics {
  const send = options.send ?? sendReport;
  const now = options.now ?? (() => performance.now());
  const startTimer = options.setInterval ?? ((callback, ms) => setInterval(callback, ms));
  const stopTimer =
    options.clearInterval ?? ((handle) => clearInterval(handle as ReturnType<typeof setInterval>));
  const errors = options.errors ?? (typeof window === 'undefined' ? undefined : window);
  let queue: Queued[] = [];
  let closed = false;
  let sending = false;

  const stop = () => {
    if (closed) return;
    closed = true;
    stopTimer(timer);
    errors?.removeEventListener('error', onError);
    errors?.removeEventListener('unhandledrejection', onRejection);
  };

  // One report at one time. A report that did not arrive (the network dropped, which is when
  // these events matter most) goes back to the front of the queue, within the queue's bound; each
  // event's age is taken when it is sent, so a late report still places it correctly.
  const flush = (final = false) => {
    if (queue.length === 0 || (sending && !final)) return;
    const batch = queue.map((event) => ({ ...event, attempts: event.attempts + 1 }));
    queue = [];
    const sentAt = now();
    const events = batch.map(({ name, outcome, durationMs, attributes, at }) => ({
      name,
      outcome,
      durationMs,
      attributes,
      ageMs: Math.max(0, Math.round(sentAt - at)),
    }));
    sending = true;
    let delivery: Promise<number>;
    try {
      delivery = send(JSON.stringify({ capability, events }));
    } catch {
      delivery = Promise.resolve(0);
    }
    void delivery
      .catch(() => 0)
      .then((status) => {
        sending = false;
        switch (verdict(status)) {
          case 'stop':
            queue = [];
            stop();
            break;
          case 'retry':
            queue = bounded([...batch.filter((event) => event.attempts < maxAttempts), ...queue]);
            // In flight when the meeting ended (a lost connection, often): one more report now.
            if (closed) flush(true);
            break;
          default:
            break;
        }
      });
  };

  const record = (event: DiagnosticEvent) => {
    if (closed) return;
    if (
      queue.length >= maxQueued &&
      routine.has(event.name) &&
      queue.every((queued) => !routine.has(queued.name))
    ) {
      return; // full of events that matter more
    }
    queue = bounded([...queue, { ...event, at: now(), attempts: 0 }]);
    if (queue.length >= maxBatch) flush();
  };

  // Only the kind of error: its message may hold anything (names, links).
  function onError(event: Event) {
    const error = (event as ErrorEvent).error as unknown;
    record({ name: 'page.error', attributes: { errorType: errorType(error) } });
  }
  function onRejection() {
    record({ name: 'page.error', attributes: { errorType: 'rejection' } });
  }
  errors?.addEventListener('error', onError);
  errors?.addEventListener('unhandledrejection', onRejection);
  const timer = startTimer(() => flush(), flushIntervalMs);

  return {
    record,
    close() {
      if (closed) return;
      flush(true); // the last report goes out even while an earlier one is still on its way
      stop();
    },
  };
}

const errorTypes: Record<string, string> = {
  Error: 'error',
  TypeError: 'type_error',
  RangeError: 'range_error',
  ReferenceError: 'reference_error',
  SyntaxError: 'syntax_error',
};

export function errorType(error: unknown): string {
  if (typeof DOMException !== 'undefined' && error instanceof DOMException) return 'dom_exception';
  if (error instanceof Error) return errorTypes[error.name] ?? 'other';
  return 'other';
}

/** A device that could not be started, by the browser's error name. */
export function deviceFailure(error: unknown): string {
  const name = error instanceof Error ? error.name : '';
  switch (name) {
    case 'NotAllowedError':
    case 'SecurityError':
      return 'denied';
    case 'NotFoundError':
    case 'OverconstrainedError':
      return 'not_found';
    case 'NotReadableError':
    case 'AbortError':
      return 'in_use';
    default:
      return 'failed';
  }
}
