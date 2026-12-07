/** Typed client for the Meety API. All calls are same-origin JSON; the server answers errors with
 * ProblemDetails, surfaced here as ApiError (status + stable type). Tokens are never stored. */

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
  /** Only when the page passed a launch value the server signed for this meeting. */
  launch?: LaunchOptions | null;
}

/** How a link made by the integration API opens: devices switched on, joining at once. */
export interface LaunchOptions {
  camera: boolean;
  microphone: boolean;
  joinDirectly: boolean;
}

function isLaunch(value: unknown): value is LaunchOptions {
  return (
    isObject(value) &&
    typeof value.camera === 'boolean' &&
    typeof value.microphone === 'boolean' &&
    typeof value.joinDirectly === 'boolean'
  );
}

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
  const { schedule, launch } = value as Record<string, unknown>;
  return (
    (schedule === undefined || schedule === null || isSchedule(schedule)) &&
    (launch === undefined || launch === null || isLaunch(launch))
  );
}
const isJoin: Check<JoinInfo> = (value) =>
  hasStrings(value, 'serverUrl', 'accessToken', 'participantId', 'displayName');
function isIdentity(value: unknown): value is { displayName: string | null } {
  return isObject(value) && (value.displayName === null || typeof value.displayName === 'string');
}
const isSavedIdentity: Check<{ displayName: string }> = (value) => hasStrings(value, 'displayName');
function isFeatures(value: unknown): value is FeaturesInfo {
  return isObject(value) && typeof value.creationCodeRequired === 'boolean';
}

async function send(method: string, path: string, body?: unknown): Promise<Response> {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), requestTimeoutMs);
  try {
    return await fetch(path, {
      method,
      credentials: 'same-origin',
      signal: controller.signal,
      headers:
        body === undefined
          ? { Accept: 'application/json' }
          : { Accept: 'application/json', 'Content-Type': 'application/json' },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
  } catch {
    // Network failure or no answer in time; a state change may still have reached the server,
    // so nothing is retried automatically.
    throw new ApiError(0, 'The server cannot be reached.');
  } finally {
    clearTimeout(timer);
  }
}

async function failed(response: Response): Promise<ApiError> {
  let problem: unknown = null;
  try {
    problem = await response.json();
  } catch {
    // Not a ProblemDetails body (for example a proxy error page).
  }
  const fields = isObject(problem) ? problem : {};
  return new ApiError(
    response.status,
    stringOrUndefined(fields.title) ?? `Request failed (${response.status})`,
    stringOrUndefined(fields.type),
    stringOrUndefined(fields.detail),
    isSchedule(fields.schedule) ? fields.schedule : undefined,
  );
}

/** A request whose success answer carries data of the checked shape. */
async function request<T>(method: string, path: string, check: Check<T>, body?: unknown) {
  const response = await send(method, path, body);
  if (!response.ok) throw await failed(response);
  let value: unknown = undefined;
  try {
    value = await response.json();
  } catch {
    // Empty or not JSON: rejected below.
  }
  if (!check(value)) throw new ApiError(unexpectedAnswer, 'Unexpected answer from the server.');
  return value;
}

/** A request whose success answer has no body. */
async function command(method: string, path: string): Promise<void> {
  const response = await send(method, path);
  if (!response.ok) throw await failed(response);
}

export const api = {
  getIdentity: () => request('GET', '/api/identity', isIdentity),
  setIdentity: (displayName: string) =>
    request('PUT', '/api/identity', isSavedIdentity, { displayName }),
  forgetIdentity: () => command('DELETE', '/api/identity'),
  getFeatures: () => request('GET', '/api/features', isFeatures),
  createConference: (creationCode?: string) =>
    request(
      'POST',
      '/api/conferences',
      isConference,
      creationCode === undefined ? undefined : { creationCode },
    ),
  /** `launch`: the link's launch value, checked by the server for this meeting. */
  getConference: (key: string, launch?: string | null) =>
    request(
      'GET',
      `/api/conferences/${encodeURIComponent(key)}` +
        (launch ? `?launch=${encodeURIComponent(launch)}` : ''),
      isConference,
    ),
  joinConference: (key: string) =>
    request('POST', `/api/conferences/${encodeURIComponent(key)}/join`, isJoin),
  planMeeting: (plan: PlanRequest) =>
    request('POST', '/api/scheduled-meetings', isConference, plan),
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
