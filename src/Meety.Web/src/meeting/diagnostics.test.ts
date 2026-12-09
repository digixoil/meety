import { describe, expect, it, vi } from 'vitest';
import { createDiagnostics, deviceFailure, errorType } from './diagnostics';

function harness(answer: number | (() => Promise<number>) = 204) {
  let now = 1000;
  const sent: { capability: string; events: Record<string, unknown>[] }[] = [];
  const clearInterval = vi.fn();
  let tick: (() => void) | undefined;
  const listeners = new Map<string, (event: Event) => void>();
  const diagnostics = createDiagnostics('capability-1', {
    send: (body) => {
      sent.push(JSON.parse(body));
      return typeof answer === 'number' ? Promise.resolve(answer) : answer();
    },
    now: () => now,
    setInterval: (callback) => {
      tick = callback;
      return 1;
    },
    clearInterval,
    errors: {
      addEventListener: (type: string, listener: (event: Event) => void) =>
        listeners.set(type, listener),
      removeEventListener: (type: string) => listeners.delete(type),
    } as unknown as Window,
  });
  return {
    diagnostics,
    sent,
    listeners,
    clearInterval,
    advance: (ms: number) => (now += ms),
    tick: () => tick?.(),
  };
}

/** Lets the answer to a report be handled. */
async function settle() {
  for (let i = 0; i < 10; i++) await Promise.resolve();
}

describe('meeting diagnostics', () => {
  it('sends batches with each event’s age, never an absolute time', () => {
    const { diagnostics, sent, advance, tick } = harness();

    diagnostics.record({ name: 'session.connect', outcome: 'ok', durationMs: 250 });
    advance(1500);
    tick();
    tick();

    expect(sent).toEqual([
      {
        capability: 'capability-1',
        events: [{ name: 'session.connect', outcome: 'ok', durationMs: 250, ageMs: 1500 }],
      },
    ]);
  });

  it('sends what is left on close, then nothing more', () => {
    const { diagnostics, sent, listeners } = harness();

    diagnostics.record({ name: 'device.stop', attributes: { device: 'camera' } });
    diagnostics.close();
    diagnostics.record({ name: 'device.stop', attributes: { device: 'microphone' } });
    diagnostics.close();

    expect(sent).toHaveLength(1);
    expect(sent[0]?.events).toHaveLength(1);
    expect(listeners.size).toBe(0);
  });

  it('reports a page error by its kind only, never its message', () => {
    const { diagnostics, sent, listeners } = harness();

    listeners.get('error')?.({
      error: new TypeError('cannot read name of Alice at https://meet.example/conference/key'),
    } as unknown as Event);
    listeners.get('unhandledrejection')?.({} as Event);
    diagnostics.close();

    expect(sent[0]?.events.map((event) => event.attributes)).toEqual([
      { errorType: 'type_error' },
      { errorType: 'rejection' },
    ]);
    expect(JSON.stringify(sent)).not.toContain('Alice');
  });

  it('sends a report that did not arrive again, with the events’ ages at that time', async () => {
    const { diagnostics, sent, advance, tick } = harness(503);

    diagnostics.record({ name: 'session.reconnecting', attributes: { scope: 'signal' } });
    tick();
    await settle();
    advance(3000);
    tick();

    expect(sent).toHaveLength(2);
    expect(sent[1]?.events).toEqual([
      { name: 'session.reconnecting', attributes: { scope: 'signal' }, ageMs: 3000 },
    ]);
  });

  it('sends a full batch at once and keeps at most one report’s worth', () => {
    const { diagnostics, sent } = harness();

    for (let i = 0; i < 20; i++) diagnostics.record({ name: 'participants.changed' });

    expect(sent).toHaveLength(1);
    expect(sent[0]?.events).toHaveLength(20);
  });

  it('keeps what happened over routine samples when the queue is full', async () => {
    const { diagnostics, sent, tick } = harness(0);

    diagnostics.record({ name: 'session.reconnecting', attributes: { scope: 'full' } });
    for (let i = 0; i < 18; i++) diagnostics.record({ name: 'media.stats' });
    tick(); // not arrived: all 19 back in the queue
    await settle();
    for (let i = 0; i < 60; i++) diagnostics.record({ name: 'media.stats' });
    diagnostics.record({ name: 'session.disconnected', attributes: { reason: 'connection_lost' } });
    diagnostics.close();
    await settle(); // the batch in flight at the end failed too: sent once more

    const names = sent.flatMap((report) => report.events.map((event) => event.name));
    expect(sent.every((report) => report.events.length <= 50)).toBe(true);
    expect(names.filter((name) => name === 'session.disconnected')).toHaveLength(3);
    expect(names.filter((name) => name === 'session.reconnecting')).toHaveLength(3);
  });

  it('stops for good when the server does not take the reports', async () => {
    const { diagnostics, sent, tick, listeners, clearInterval } = harness(403);

    diagnostics.record({ name: 'session.connect', outcome: 'ok' });
    tick();
    await settle();
    diagnostics.record({ name: 'session.reconnecting', attributes: { scope: 'signal' } });
    tick();
    diagnostics.close();

    expect(sent).toHaveLength(1);
    expect(clearInterval).toHaveBeenCalledOnce();
    expect(listeners.size).toBe(0);
  });

  it('drops a report the server finds unacceptable, and gives an event up after three tries', async () => {
    const rejected = harness(400);
    rejected.diagnostics.record({ name: 'session.connect', outcome: 'ok' });
    rejected.tick();
    await settle();
    rejected.tick();

    const failing = harness(500);
    failing.diagnostics.record({ name: 'session.connect', outcome: 'ok' });
    for (let i = 0; i < 5; i++) {
      failing.tick();
      await settle();
    }

    expect(rejected.sent).toHaveLength(1);
    expect(failing.sent).toHaveLength(3);
  });

  it('a sender that throws or rejects disturbs nothing', async () => {
    let calls = 0;
    const { diagnostics, sent, tick } = harness(() => {
      calls += 1;
      if (calls === 1) throw new Error('sender broke');
      return Promise.reject(new Error('sender rejected'));
    });

    diagnostics.record({ name: 'session.connect', outcome: 'ok' });
    expect(() => tick()).not.toThrow();
    await settle();
    tick();
    await settle();
    expect(() => diagnostics.close()).not.toThrow();
    await settle();
    expect(sent).toHaveLength(3); // each event at most three times
  });

  it('names device failures and error kinds from fixed words', () => {
    expect(deviceFailure(Object.assign(new Error('x'), { name: 'NotAllowedError' }))).toBe(
      'denied',
    );
    expect(deviceFailure(Object.assign(new Error('x'), { name: 'NotReadableError' }))).toBe(
      'in_use',
    );
    expect(deviceFailure('weird')).toBe('failed');
    expect(errorType(new RangeError('x'))).toBe('range_error');
    expect(errorType(Object.assign(new Error('x'), { name: 'CustomError' }))).toBe('other');
  });
});
