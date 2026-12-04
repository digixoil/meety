import { api, ApiError, describeError, requestTimeoutMs } from './api';
import { json, mockApi } from './test-utils';

const key = 'AbCdEfGhIjKlMnOpQrSt_g';
const joinPath = `POST /api/conferences/${key}/join`;

async function failure(promise: Promise<unknown>): Promise<ApiError> {
  try {
    await promise;
  } catch (error) {
    expect(error).toBeInstanceOf(ApiError);
    return error as ApiError;
  }
  throw new Error('expected the call to fail');
}

describe('api', () => {
  afterEach(() => {
    vi.useRealTimers();
  });

  it('accepts a well-formed join answer', async () => {
    const answer = {
      serverUrl: 'wss://rtc.example.test',
      accessToken: 'token',
      participantId: 'p-1',
      displayName: 'Alice',
    };
    mockApi({ [joinPath]: () => json(answer) });

    await expect(api.joinConference(key)).resolves.toEqual(answer);
  });

  it('gives up on a request that gets no answer, as "cannot be reached"', async () => {
    vi.useFakeTimers();
    vi.spyOn(globalThis, 'fetch').mockImplementation(
      (_input, init) =>
        new Promise((_resolve, reject) => {
          init?.signal?.addEventListener('abort', () =>
            reject(new DOMException('aborted', 'AbortError')),
          );
        }),
    );

    const joining = failure(api.joinConference(key));
    await vi.advanceTimersByTimeAsync(requestTimeoutMs);
    const error = await joining;

    expect(error.status).toBe(0);
    expect(describeError(error)).toBe(
      'The server cannot be reached. Check your connection and try again.',
    );
  });

  it('rejects a join answer without the fields the meeting needs', async () => {
    mockApi({ [joinPath]: () => json({ serverUrl: 'wss://rtc.example.test' }) });

    const error = await failure(api.joinConference(key));

    expect(describeError(error)).toBe('The server sent an unexpected answer. Try again.');
    expect(error.message).not.toContain('token');
  });

  it('rejects a page that is not JSON (a proxy error page with status 200)', async () => {
    mockApi({
      'GET /api/conferences/x': () =>
        new Response('<html>Gateway</html>', { headers: { 'Content-Type': 'text/html' } }),
    });

    const error = await failure(api.getConference('x'));

    expect(describeError(error)).toBe('The server sent an unexpected answer. Try again.');
  });

  it('rejects an empty answer where data is expected', async () => {
    mockApi({ [joinPath]: () => new Response(null, { status: 204 }) });

    const error = await failure(api.joinConference(key));

    expect(describeError(error)).toBe('The server sent an unexpected answer. Try again.');
  });

  it('handles an error answer whose body is JSON null', async () => {
    mockApi({ [joinPath]: () => json(null, 500) });

    const error = await failure(api.joinConference(key));

    expect(error.status).toBe(500);
    expect(error.message).toBe('Request failed (500)');
  });
});
