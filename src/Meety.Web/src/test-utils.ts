/** Routes fetch calls to handlers by "METHOD /path"; records every call. */
export type Handler = (init: RequestInit | undefined) => Response | Promise<Response>;

export function json(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

export function problem(status: number, type: string, title = 'Problem'): Response {
  return new Response(JSON.stringify({ status, type, title }), {
    status,
    headers: { 'Content-Type': 'application/problem+json' },
  });
}

export function mockApi(routes: Record<string, Handler>) {
  const calls: { method: string; path: string; body: unknown }[] = [];
  const spy = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const path =
      typeof input === 'string' ? input : input instanceof URL ? input.pathname : input.url;
    const method = (init?.method ?? 'GET').toUpperCase();
    calls.push({ method, path, body: init?.body ? JSON.parse(String(init.body)) : undefined });
    const handler = routes[`${method} ${path}`];
    if (!handler) {
      return problem(404, 'urn:test:unrouted', `No mock for ${method} ${path}`);
    }
    return handler(init);
  });
  return { calls, spy };
}

/** Media APIs that must never be called before an explicit user action. */
export function watchMediaDevices() {
  const getUserMedia = vi.fn();
  const enumerateDevices = vi.fn();
  const getDisplayMedia = vi.fn();
  Object.defineProperty(navigator, 'mediaDevices', {
    configurable: true,
    value: { getUserMedia, enumerateDevices, getDisplayMedia },
  });
  return { getUserMedia, enumerateDevices, getDisplayMedia };
}

export function expectNoMediaAccess(media: ReturnType<typeof watchMediaDevices>) {
  expect(media.getUserMedia).not.toHaveBeenCalled();
  expect(media.enumerateDevices).not.toHaveBeenCalled();
  expect(media.getDisplayMedia).not.toHaveBeenCalled();
}
