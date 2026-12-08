/** What the browser reports about a meeting when the server asks for it (its Diagnostic
 * observability profile): connecting, reconnections, why the meeting ended here, devices,
 * connection quality and media statistics, page errors. The server records each report in the
 * trace of this participant's join, so a developer sees both sides of a meeting in one place.
 *
 * Only fixed words and numbers are sent: event names, outcomes and attribute values from the
 * server's catalog. Never names, device labels, addresses, links or error messages. Off unless the
 * join answer says so; then reports go out every few seconds and once more when the meeting ends. */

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

interface Queued extends DiagnosticEvent {
  at: number;
}

export interface DiagnosticsOptions {
  /** Resolves false when the report did not arrive; its events are then sent again later. */
  send?: (body: string) => Promise<boolean>;
  now?: () => number;
  setInterval?: (callback: () => void, ms: number) => unknown;
  clearInterval?: (handle: unknown) => void;
  /** Where page errors are listened for (the window). */
  errors?: Pick<Window, 'addEventListener' | 'removeEventListener'>;
}

/** Sends with keepalive, so the last report survives the page closing. Never throws: diagnostics
 * never disturb the meeting, and a failed report is not itself reported. */
function sendReport(body: string): Promise<boolean> {
  return fetch(diagnosticsEndpoint, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body,
    keepalive: true,
    credentials: 'same-origin',
  }).then(
    (response) => response.ok,
    () => false,
  );
}

export function createDiagnostics(
  participantId: string,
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

  // One report at one time. A report that did not arrive (the network dropped, which is when
  // these events matter most) goes back to the front of the queue, within the queue's bound; each
  // event's age is taken when it is sent, so a late report still places it correctly.
  const flush = (final = false) => {
    if (queue.length === 0 || (sending && !final)) return;
    const batch = queue;
    queue = [];
    const sentAt = now();
    const events = batch.map(({ at, ...event }) => ({
      ...event,
      ageMs: Math.max(0, Math.round(sentAt - at)),
    }));
    sending = true;
    void send(JSON.stringify({ participantId, events })).then((arrived) => {
      sending = false;
      if (!arrived && !closed) queue = [...batch, ...queue].slice(0, maxQueued);
    });
  };

  const record = (event: DiagnosticEvent) => {
    if (closed || queue.length >= maxQueued) return;
    queue.push({ ...event, at: now() });
    if (queue.length >= maxBatch) flush();
  };

  // Only the kind of error: its message may hold anything (names, links).
  const onError = (event: Event) => {
    const error = (event as ErrorEvent).error as unknown;
    record({ name: 'page.error', attributes: { errorType: errorType(error) } });
  };
  const onRejection = () => record({ name: 'page.error', attributes: { errorType: 'rejection' } });
  errors?.addEventListener('error', onError);
  errors?.addEventListener('unhandledrejection', onRejection);
  const timer = startTimer(() => flush(), flushIntervalMs);

  return {
    record,
    close() {
      if (closed) return;
      flush(true); // the last report goes out even while an earlier one is still on its way
      closed = true;
      stopTimer(timer);
      errors?.removeEventListener('error', onError);
      errors?.removeEventListener('unhandledrejection', onRejection);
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
