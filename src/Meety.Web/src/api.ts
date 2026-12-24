/** Typed client for the Meety API. All calls are same-origin JSON; the server answers errors with
 * ProblemDetails, surfaced here as ApiError (status + stable type). Tokens are never stored. Reads
 * take an optional AbortSignal: an obsolete read is cancelled, and rejects with isCancelled(). */

export type ScheduleState = 'notYetOpen' | 'early' | 'open' | 'overtime' | 'ended';

/** A scheduled meeting's planned times (ISO 8601, UTC) and its state by the server's clock. */
export interface ScheduleInfo {
  opensAt: string;
  startsAt: string;
  endsAt: string;
  now: string;
  state: ScheduleState;
  running: boolean;
}

export interface ConferenceInfo {
  key: string;
  url: string;
  /** The server's test meeting: its link keeps working after the meeting ends. */
  testMeeting?: boolean;
  /** Only for scheduled meetings. */
  schedule?: ScheduleInfo | null;
}

/** What the page does after the person leaves an integration meeting. */
export type LeaveAction = 'stay' | 'close' | 'return' | 'closeOrReturn';

const leaveActions: readonly string[] = ['stay', 'close', 'return', 'closeOrReturn'];

export interface FeaturesInfo {
  creationCodeRequired: boolean;
  /** Planning meetings for later is possible on this server. */
  schedulingAvailable?: boolean;
}

export interface PlanRequest {
  creationCode?: string;
  opensAt: string;
  startsAt: string;
  endsAt: string;
}

export interface JoinInfo {
  serverUrl: string;
  accessToken: string;
  participantId: string;
  displayName: string;
  /** The server asks the browser to report how the meeting goes (diagnostics.ts): the capability
   * its reports carry. Absent when it does not. */
  diagnostics?: string | null;
}

/** Entering an integration meeting with an admission link: the join, and how the application
 * asked the page to enter and leave. */
export interface AdmissionJoinInfo extends JoinInfo {
  camera: boolean;
  microphone: boolean;
  /** False: the others are not heard until the person turns sound on. */
  sound: boolean;
  joinDirectly: boolean;
  onLeave: LeaveAction;
  /** With return or closeOrReturn: where to go (the server checked it against the integration's origins). */
  returnUrl?: string | null;
}

export const ProblemTypes = {
  displayNameRequired: 'urn:meety:display-name-required',
  conferenceNotFound: 'urn:meety:conference-not-found',
  mediaUnavailable: 'urn:meety:media-unavailable',
  creationCodeRequired: 'urn:meety:creation-code-required',
  creationCodeInvalid: 'urn:meety:creation-code-invalid',
  rateLimited: 'urn:meety:rate-limited',
  capacityReached: 'urn:meety:capacity-reached',
  conferenceFull: 'urn:meety:conference-full',
  wrongOrigin: 'urn:meety:wrong-origin',
  meetingNotOpen: 'urn:meety:meeting-not-open',
  meetingEnded: 'urn:meety:meeting-ended',
  invalidSchedule: 'urn:meety:invalid-schedule',
  admissionInvalid: 'urn:meety:admission-invalid',
  admissionExpired: 'urn:meety:admission-expired',
  policiesUnknown: 'urn:meety:policies-unknown',
} as const;

export class ApiError extends Error {
  readonly status: number;
  readonly type: string | undefined;
  readonly detail: string | undefined;
  /** A scheduled meeting's times and state, sent with "not open" and "ended" answers. */
  readonly schedule: ScheduleInfo | undefined;

  constructor(
    status: number,
    title: string,
    type?: string,
    detail?: string,
    schedule?: ScheduleInfo,
  ) {
    super(title);
    this.name = 'ApiError';
    this.status = status;
    this.type = type;
    this.detail = detail;
    this.schedule = schedule;
  }

  /** The server or the network is temporarily unavailable (retrying may help). */
  get isTemporary(): boolean {
    return this.status === 0 || this.status === 503 || this.status === 502 || this.status === 504;
  }
}

/** A request without an answer for this long is given up and reported as "cannot be reached". */
export const requestTimeoutMs = 20_000;

/** Status of an ApiError for a success answer that is not what the API returns (a proxy page,
 * missing fields): the server, or something in front of it, answered something else. */
const unexpectedAnswer = 502;

/** Checks the shape of an answer; returns false for anything the app cannot use. */
type Check<T> = (value: unknown) => value is T;

function isObject(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null;
}

function hasStrings<K extends string>(value: unknown, ...keys: K[]): value is Record<K, string> {
  return isObject(value) && keys.every((key) => typeof value[key] === 'string');
}

function stringOrUndefined(value: unknown): string | undefined {
  return typeof value === 'string' ? value : undefined;
}

const scheduleStates: readonly string[] = ['notYetOpen', 'early', 'open', 'overtime', 'ended'];

export function isSchedule(value: unknown): value is ScheduleInfo {
  return (
    hasStrings(value, 'opensAt', 'startsAt', 'endsAt', 'now', 'state') &&
    scheduleStates.includes(value.state) &&
    typeof (value as Record<string, unknown>).running === 'boolean' &&
    [value.opensAt, value.startsAt, value.endsAt, value.now].every(
      (time) => !Number.isNaN(Date.parse(time)),
    )
  );
}

function isConference(value: unknown): value is ConferenceInfo {
  if (!hasStrings(value, 'key', 'url')) return false;
  const { testMeeting, schedule } = value as Record<string, unknown>;
  return (
    value.key !== '' &&
    value.url !== '' &&
    (testMeeting === undefined || typeof testMeeting === 'boolean') &&
    (schedule === undefined || schedule === null || isSchedule(schedule))
  );
}

/** Every field is needed to connect: an empty one is as unusable as a missing one. */
function isJoin(value: unknown): value is JoinInfo {
  return (
    hasStrings(value, 'serverUrl', 'accessToken', 'participantId', 'displayName') &&
    [value.serverUrl, value.accessToken, value.participantId, value.displayName].every(
      (field) => field !== '',
    )
  );
}
/** A return address is used only with an action that returns, and only as http(s). */
function isAdmissionJoin(value: unknown): value is AdmissionJoinInfo {
  if (!isJoin(value)) return false;
  const fields = value as unknown as Record<string, unknown>;
  const returnUrl = fields.returnUrl;
  return (
    ['camera', 'microphone', 'sound', 'joinDirectly'].every(
      (name) => typeof fields[name] === 'boolean',
    ) &&
    typeof fields.onLeave === 'string' &&
    leaveActions.includes(fields.onLeave) &&
    (returnUrl === undefined ||
      returnUrl === null ||
      (typeof returnUrl === 'string' && /^https?:\/\//u.test(returnUrl)))
  );
}

function isIdentity(value: unknown): value is { displayName: string | null } {
  return isObject(value) && (value.displayName === null || typeof value.displayName === 'string');
}
const isSavedIdentity: Check<{ displayName: string }> = (value) => hasStrings(value, 'displayName');
function isFeatures(value: unknown): value is FeaturesInfo {
  return (
    isObject(value) &&
    typeof value.creationCodeRequired === 'boolean' &&
    (value.schedulingAvailable === undefined || typeof value.schedulingAvailable === 'boolean')
  );
}

/** The caller gave up on the request (its AbortSignal): not a failure to show. A cancelled change
 * may still have reached the server. */
export function isCancelled(error: unknown): boolean {
  return error instanceof DOMException && error.name === 'AbortError';
}

/** A finished exchange: the answer and its body, read as JSON (undefined when empty or not JSON). */
type Answer = { response: Response; body: unknown };

/** Sends a request and reads its whole answer within requestTimeoutMs: an answer whose headers
 * arrive but whose body stalls is given up like one that never arrives. `signal` cancels it. */
async function send(
  method: string,
  path: string,
  body?: unknown,
  signal?: AbortSignal,
): Promise<Answer> {
  const deadline = new AbortController();
  const timer = setTimeout(() => deadline.abort(), requestTimeoutMs);
  const cancel = () => deadline.abort();
  signal?.addEventListener('abort', cancel);
  try {
    if (signal?.aborted) throw new DOMException('Cancelled.', 'AbortError');
    const response = await fetch(path, {
      method,
      credentials: 'same-origin',
      signal: deadline.signal,
      headers:
        body === undefined
          ? { Accept: 'application/json' }
          : { Accept: 'application/json', 'Content-Type': 'application/json' },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
    return { response, body: await readJson(response, deadline.signal) };
  } catch {
    // Cancelled by the caller, or a network failure or no (whole) answer in time. A state change
    // may still have reached the server, so nothing is retried automatically.
    if (signal?.aborted) throw new DOMException('Cancelled.', 'AbortError');
    throw new ApiError(0, 'The server cannot be reached.');
  } finally {
    clearTimeout(timer);
    signal?.removeEventListener('abort', cancel);
  }
}

/** The body as JSON, or undefined when it is empty or not JSON. Rejects once `signal` aborts, also
 * when the body stream itself does not notice. */
function readJson(response: Response, signal: AbortSignal): Promise<unknown> {
  return new Promise((resolve, reject) => {
    const stop = () => reject(new DOMException('Stopped.', 'AbortError'));
    if (signal.aborted) {
      stop();
      return;
    }
    signal.addEventListener('abort', stop, { once: true });
    response
      .json()
      .then(resolve, () => resolve(undefined))
      .finally(() => signal.removeEventListener('abort', stop));
  });
}

function failed({ response, body }: Answer): ApiError {
  // Not always a ProblemDetails body (for example a proxy error page).
  const fields = isObject(body) ? body : {};
  return new ApiError(
    response.status,
    stringOrUndefined(fields.title) ?? `Request failed (${response.status})`,
    stringOrUndefined(fields.type),
    stringOrUndefined(fields.detail),
    isSchedule(fields.schedule) ? fields.schedule : undefined,
  );
}

/** A request whose success answer carries data of the checked shape. */
async function request<T>(
  method: string,
  path: string,
  check: Check<T>,
  body?: unknown,
  signal?: AbortSignal,
): Promise<T> {
  const answer = await send(method, path, body, signal);
  if (!answer.response.ok) throw failed(answer);
  if (!check(answer.body))
    throw new ApiError(unexpectedAnswer, 'Unexpected answer from the server.');
  return answer.body;
}

/** A request whose success answer has no body. */
async function command(method: string, path: string): Promise<void> {
  const answer = await send(method, path);
  if (!answer.response.ok) throw failed(answer);
}

export const api = {
  getIdentity: (signal?: AbortSignal) =>
    request('GET', '/api/identity', isIdentity, undefined, signal),
  setIdentity: (displayName: string) =>
    request('PUT', '/api/identity', isSavedIdentity, { displayName }),
  forgetIdentity: () => command('DELETE', '/api/identity'),
  getFeatures: (signal?: AbortSignal) =>
    request('GET', '/api/features', isFeatures, undefined, signal),
  createConference: (creationCode?: string) =>
    request(
      'POST',
      '/api/conferences',
      isConference,
      creationCode === undefined ? undefined : { creationCode },
    ),
  getConference: (key: string, signal?: AbortSignal) =>
    request('GET', `/api/conferences/${encodeURIComponent(key)}`, isConference, undefined, signal),
  joinConference: (key: string) =>
    request('POST', `/api/conferences/${encodeURIComponent(key)}/join`, isJoin),
  planMeeting: (plan: PlanRequest) =>
    request('POST', '/api/scheduled-meetings', isConference, plan),
  /** `admission`: the link's fragment. It travels in the body only, never in an address. */
  joinAdmission: (admission: string) =>
    request('POST', '/api/admissions/join', isAdmissionJoin, { admission }),
};

/** Turns an error into a sentence for the user; never shows raw server internals. */
export function describeError(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.status === 0)
      return 'The server cannot be reached. Check your connection and try again.';
    if (error.type === ProblemTypes.mediaUnavailable)
      return 'The media server is not available right now. Try again in a moment.';
    if (error.status === unexpectedAnswer && error.type === undefined)
      return 'The server sent an unexpected answer. Try again.';
    if (error.detail) return error.detail;
    return error.message;
  }
  return 'Something went wrong. Try again.';
}
