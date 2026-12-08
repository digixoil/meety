import { describe, expect, it } from 'vitest';
import { summarizeStats } from './mediaStats';

const connection = [
  { id: 'T1', type: 'transport', selectedCandidatePairId: 'CP1' },
  { id: 'CP1', type: 'candidate-pair', localCandidateId: 'L1', currentRoundTripTime: 0.0423 },
  {
    id: 'L1',
    type: 'local-candidate',
    candidateType: 'relay',
    protocol: 'udp',
    relayProtocol: 'tls',
    address: '203.0.113.7',
    port: 3478,
  },
];

describe('media statistics', () => {
  it('summarizes round trip, jitter, connection kind and loss since the last sample', () => {
    const first = summarizeStats(
      [
        [
          ...connection,
          {
            id: 'O1',
            type: 'outbound-rtp',
            packetsSent: 1000,
            qualityLimitationReason: 'bandwidth',
          },
          { id: 'R1', type: 'remote-inbound-rtp', packetsLost: 10 },
        ],
        [
          ...connection,
          { id: 'I1', type: 'inbound-rtp', packetsReceived: 900, packetsLost: 100, jitter: 0.012 },
          { id: 'I2', type: 'inbound-rtp', packetsReceived: 100, packetsLost: 0, jitter: 0.03 },
        ],
      ],
      null,
    );
    const second = summarizeStats(
      [
        [
          ...connection,
          { id: 'O1', type: 'outbound-rtp', packetsSent: 2000 },
          { id: 'R1', type: 'remote-inbound-rtp', packetsLost: 10 },
          { id: 'I1', type: 'inbound-rtp', packetsReceived: 1880, packetsLost: 120 },
          { id: 'I2', type: 'inbound-rtp', packetsReceived: 100, packetsLost: 0 },
        ],
      ],
      first.counters,
    );

    expect(first.sample).toEqual({
      rttMs: 42.3,
      jitterMs: 30,
      candidate: 'relay',
      transport: 'udp',
      relay: 'tls',
      limitation: 'bandwidth',
      sendLossPercent: 1,
      receiveLossPercent: 9.1,
    });
    expect(second.sample).toMatchObject({ sendLossPercent: 0, receiveLossPercent: 2 });
    expect(JSON.stringify(first.sample)).not.toContain('203.0.113.7');
  });

  it('gives unknown words as unknown, and no loss when nothing moved', () => {
    const { sample } = summarizeStats(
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

    expect(sample).toEqual({ candidate: 'unknown', transport: 'unknown', relay: 'none' });
  });
});
