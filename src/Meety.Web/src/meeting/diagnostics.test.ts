import { describe, expect, it, vi } from 'vitest';
import { createDiagnostics, deviceFailure, errorType } from './diagnostics';

function harness(arrives = true) {
  let now = 1000;
  const sent: { participantId: string; events: Record<string, unknown>[] }[] = [];
  let tick: (() => void) | undefined;
  const listeners = new Map<string, (event: Event) => void>();
  const diagnostics = createDiagnostics('participant-1', {
    send: (body) => {
      sent.push(JSON.parse(body));
      return Promise.resolve(arrives);
    },
    now: () => now,
    setInterval: (callback) => {
      tick = callback;
      return 1;
    },
    clearInterval: vi.fn(),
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
    advance: (ms: number) => (now += ms),
    tick: () => tick?.(),
  };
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
        participantId: 'participant-1',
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
    const { diagnostics, sent, advance, tick } = harness(false);

    diagnostics.record({ name: 'session.reconnecting', attributes: { scope: 'signal' } });
    tick();
    await Promise.resolve();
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
