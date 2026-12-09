import { describe, expect, it } from 'vitest';
import { summarizeStats } from './mediaStats';

/** One connection's transport, selected pair and local candidate (ids as Chrome gives them: the
 * same in both of LiveKit's connections). */
function connection(rtt: number, candidateType: string) {
  return [
    { id: 'T1', type: 'transport', selectedCandidatePairId: 'CP1' },
    { id: 'CP1', type: 'candidate-pair', localCandidateId: 'L1', currentRoundTripTime: rtt },
    {
      id: 'L1',
      type: 'local-candidate',
      candidateType,
      protocol: 'udp',
      relayProtocol: 'tls',
      address: '203.0.113.7',
      port: 3478,
    },
  ];
}

const sent = (packetsSent: number, packetsLost: number, extra: object = {}) => [
  { id: 'O1', type: 'outbound-rtp', packetsSent, ...extra },
  { id: 'RI1', type: 'remote-inbound-rtp', localId: 'O1', packetsLost },
];

const received = (id: string, packetsReceived: number, packetsLost: number, jitter?: number) => ({
  id,
  type: 'inbound-rtp',
  packetsReceived,
  packetsLost,
  jitter,
});

describe('media statistics', () => {
  it('summarizes each path from its own connection, though ids repeat across them', () => {
    const publish = summarizeStats(
      'publish',
      [
        [
          ...connection(0.0423, 'relay'),
          ...sent(1000, 10, { qualityLimitationReason: 'bandwidth' }),
        ],
      ],
      null,
    );
    const subscribe = summarizeStats(
      'subscribe',
      [
        [...connection(0.0151, 'host'), received('I1', 900, 100, 0.012)],
        [...connection(0.0151, 'host'), received('I2', 100, 0, 0.03)],
      ],
      null,
    );

    expect(publish.sample).toEqual({
      rttMs: 42.3,
      candidate: 'relay',
      transport: 'udp',
      relay: 'tls',
      limitation: 'bandwidth',
      sendLossPercent: 1,
    });
    expect(subscribe.sample).toEqual({
      rttMs: 15.1,
      jitterMs: 30,
      candidate: 'host',
      transport: 'udp',
      relay: 'tls',
      receiveLossPercent: 9.1,
    });
    expect(JSON.stringify([publish.sample, subscribe.sample])).not.toContain('203.0.113.7');
  });

  it('gives loss since the previous sample, per stream', () => {
    const first = summarizeStats(
      'subscribe',
      [[received('I1', 900, 100), received('I2', 100, 0)]],
      null,
    );
    const second = summarizeStats(
      'subscribe',
      [[received('I1', 1880, 120), received('I2', 100, 0)]],
      first.counters,
    );
    const publishFirst = summarizeStats('publish', [sent(1000, 10)], null);
    const publishSecond = summarizeStats('publish', [sent(2000, 10)], publishFirst.counters);

    expect(second.sample.receiveLossPercent).toBe(2);
    expect(publishSecond.sample.sendLossPercent).toBe(0);
  });

  it('counts a new or restarted stream from zero, and forgets a stream that left', () => {
    const first = summarizeStats(
      'subscribe',
      [[received('I1', 5000, 0), received('I2', 500, 0)]],
      null,
    );
    // I1 restarted (counters went back, as after a reconnection); I2 left; I3 is new.
    const second = summarizeStats(
      'subscribe',
      [[received('I1', 90, 10), received('I3', 100, 0)]],
      first.counters,
    );

    expect(second.sample.receiveLossPercent).toBe(5); // 10 lost of 200 expected
    expect([...second.counters.keys()]).toEqual(['I1', 'I3']);
  });

  it('never reports negative loss when packetsLost goes down', () => {
    const first = summarizeStats('subscribe', [[received('I1', 900, 100)]], null);
    const second = summarizeStats('subscribe', [[received('I1', 1000, 95)]], first.counters);

    expect(second.sample.receiveLossPercent).toBe(0);
  });

  it('leaves out what the statistics do not give', () => {
    // A sent stream the far end has not reported on yet: no send loss, rather than 0 %.
    const unreported = summarizeStats(
      'publish',
      [[{ id: 'O1', type: 'outbound-rtp', packetsSent: 100 }]],
      null,
    );
    const idle = summarizeStats('subscribe', [[received('I1', 0, 0)]], null);
    const words = summarizeStats(
      'subscribe',
      [
        [
          {
            id: 'CP1',
            type: 'candidate-pair',
            nominated: true,
            state: 'succeeded',
            localCandidateId: 'L1',
          },
          { id: 'L1', type: 'local-candidate', candidateType: 'weird', protocol: 'quic' },
        ],
      ],
      null,
    );

    expect(unreported.sample).toEqual({});
    expect(idle.sample).toEqual({});
    expect(words.sample).toEqual({ candidate: 'unknown', transport: 'unknown', relay: 'none' });
  });
});
