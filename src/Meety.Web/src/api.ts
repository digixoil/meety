/** Typed client for the Meety API. All calls are same-origin JSON; the server answers errors with
 * ProblemDetails, surfaced here as ApiError (status + stable type). Tokens are never stored. */

export interface ConferenceInfo {
  key: string;
  url: string;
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
} as const;

export class ApiError extends Error {
  readonly status: number;
  readonly type: string | undefined;
  readonly detail: string | undefined;

  constructor(status: number, title: string, type?: string, detail?: string) {
    super(title);
    this.name = 'ApiError';
    this.status = status;
    this.type = type;
    this.detail = detail;
  }

  /** The server or the network is temporarily unavailable (retrying may help). */
  get isTemporary(): boolean {
    return this.status === 0 || this.status === 503 || this.status === 502 || this.status === 504;
  }
}

async function request<T>(method: string, path: string, body?: unknown): Promise<T> {
  let response: Response;
  try {
    response = await fetch(path, {
      method,
      credentials: 'same-origin',
      headers:
        body === undefined
          ? { Accept: 'application/json' }
          : { Accept: 'application/json', 'Content-Type': 'application/json' },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
  } catch {
    throw new ApiError(0, 'The server cannot be reached.');
  }

  if (response.status === 204) {
    return undefined as T;
  }

  if (!response.ok) {
    let problem: { title?: string; type?: string; detail?: string } = {};
    try {
      problem = (await response.json()) as typeof problem;
    } catch {
      // Not a ProblemDetails body (for example a proxy error page).
    }
    throw new ApiError(
      response.status,
      problem.title ?? `Request failed (${response.status})`,
      problem.type,
      problem.detail,
    );
  }

  return (await response.json()) as T;
}

export const api = {
  getIdentity: () => request<{ displayName: string | null }>('GET', '/api/identity'),
  setIdentity: (displayName: string) =>
    request<{ displayName: string }>('PUT', '/api/identity', { displayName }),
  forgetIdentity: () => request<undefined>('DELETE', '/api/identity'),
  getFeatures: () => request<{ creationCodeRequired: boolean }>('GET', '/api/features'),
  createConference: (creationCode?: string) =>
    request<ConferenceInfo>(
      'POST',
      '/api/conferences',
      creationCode === undefined ? undefined : { creationCode },
    ),
  getConference: (key: string) =>
    request<ConferenceInfo>('GET', `/api/conferences/${encodeURIComponent(key)}`),
  joinConference: (key: string) =>
    request<JoinInfo>('POST', `/api/conferences/${encodeURIComponent(key)}/join`),
};

/** Turns an error into a sentence for the user; never shows raw server internals. */
export function describeError(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.status === 0)
      return 'The server cannot be reached. Check your connection and try again.';
    if (error.type === ProblemTypes.mediaUnavailable)
      return 'The media server is not available right now. Try again in a moment.';
    if (error.detail) return error.detail;
    return error.message;
  }
  return 'Something went wrong. Try again.';
}
