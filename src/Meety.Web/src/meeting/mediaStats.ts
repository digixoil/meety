/** Media statistics samples from the browser's WebRTC statistics, one per path: what this browser
 * sends (publish) and what it receives (subscribe). LiveKit uses a connection for each, so their
 * statistics are summarized apart: ids are only unique within one connection, and each has its own
 * round trip and candidate pair.
 *
 * A sample has the round trip, jitter (received media), packet loss since the previous sample, how
 * the connection is made (direct, through a STUN-discovered address, or relayed by TURN; UDP or
 * TCP) and what limits the sent video. Only numbers and the standard's fixed words: never
 * addresses, ports or ids. A value the statistics do not give is left out, never guessed. */

export type MediaPath = 'publish' | 'subscribe';

export interface MediaSample {
  rttMs?: number;
  jitterMs?: number;
  sendLossPercent?: number;
  receiveLossPercent?: number;
  candidate?: string;
  transport?: string;
  relay?: string;
  limitation?: string;
}

/** Cumulative packet counters per stream (by its statistics id), to compute the loss since the
 * previous sample. */
export type StreamCounters = Map<string, { packets: number; lost: number }>;

type Stat = Record<string, unknown> & { id: string; type: string };

const candidateTypes = new Set(['host', 'srflx', 'prflx', 'relay']);
const transports = new Set(['udp', 'tcp']);
const relayProtocols = new Set(['udp', 'tcp', 'tls']);
const limitations = new Set(['none', 'cpu', 'bandwidth', 'other']);

function numberOf(stat: Stat | undefined, key: string): number | undefined {
  const value = stat?.[key];
  return typeof value === 'number' && Number.isFinite(value) ? value : undefined;
}

function wordOf(stat: Stat | undefined, key: string, allowed: Set<string>, fallback?: string) {
  const value = stat?.[key];
  return typeof value === 'string' && allowed.has(value) ? value : fallback;
}

function round(value: number) {
  return Math.round(value * 10) / 10;
}

/** Summarizes the reports of one path's tracks (they share the connection's statistics: entries
 * are taken once each, by id). `previous` is the counters this path's last sample returned: a
 * stream it does not have is new (its counters start at zero), one whose counters went back was
 * restarted (the same), and one no longer reported is forgotten. */
export function summarizeStats(
  path: MediaPath,
  reports: Iterable<Iterable<unknown>>,
  previous: StreamCounters | null,
): { sample: MediaSample; counters: StreamCounters } {
  const stats = new Map<string, Stat>();
  for (const report of reports) {
    for (const entry of report) {
      const stat = entry as Stat;
      if (typeof stat?.id === 'string' && typeof stat.type === 'string') stats.set(stat.id, stat);
    }
  }

  const all = [...stats.values()];
  const transport = all.find((stat) => stat.type === 'transport' && stat.selectedCandidatePairId);
  const pair =
    (transport && stats.get(String(transport.selectedCandidatePairId))) ??
    all.find(
      (stat) =>
        stat.type === 'candidate-pair' && stat.nominated === true && stat.state === 'succeeded',
    );
  const local = pair ? stats.get(String(pair.localCandidateId)) : undefined;

  const sample: MediaSample = {};
  const rtt = numberOf(pair, 'currentRoundTripTime');
  if (rtt !== undefined) sample.rttMs = round(rtt * 1000);
  if (local) {
    sample.candidate = wordOf(local, 'candidateType', candidateTypes, 'unknown');
    sample.transport = wordOf(local, 'protocol', transports, 'unknown');
    sample.relay = wordOf(local, 'relayProtocol', relayProtocols, 'none');
  }

  const counters: StreamCounters = new Map();
  const loss = { lost: 0, expected: 0 };
  const add = (id: string, packets: number, lost: number, withLost: boolean) => {
    counters.set(id, { packets, lost });
    const before = previous?.get(id);
    const restarted = !before || packets < before.packets;
    const packetsSince = packets - (restarted ? 0 : before.packets);
    // packetsLost may go down (late or duplicated packets): never a negative loss.
    const lostSince = Math.max(0, lost - (restarted ? 0 : before.lost));
    loss.lost += lostSince;
    loss.expected += withLost ? packetsSince + lostSince : packetsSince;
  };

  if (path === 'publish') {
    // The most telling limitation of the sent streams (any over none).
    let limitation: string | undefined;
    for (const stat of all) {
      if (stat.type !== 'outbound-rtp') continue;
      const reason = wordOf(stat, 'qualityLimitationReason', limitations);
      if (reason && (limitation === undefined || limitation === 'none')) limitation = reason;
    }
    if (limitation) sample.limitation = limitation;
    // What the far end reports losing of each sent stream, against what was sent of that stream.
    for (const remote of all) {
      if (remote.type !== 'remote-inbound-rtp') continue;
      const sent = numberOf(stats.get(String(remote.localId)), 'packetsSent');
      if (sent === undefined) continue;
      add(remote.id, sent, Math.max(0, numberOf(remote, 'packetsLost') ?? 0), false);
    }
    const sendLoss = lossPercent(loss.lost, loss.expected);
    if (sendLoss !== undefined) sample.sendLossPercent = sendLoss;
  } else {
    let jitter: number | undefined;
    for (const stat of all) {
      if (stat.type !== 'inbound-rtp') continue;
      const received = numberOf(stat, 'packetsReceived');
      if (received !== undefined) {
        add(stat.id, received, Math.max(0, numberOf(stat, 'packetsLost') ?? 0), true);
      }
      const own = numberOf(stat, 'jitter');
      if (own !== undefined) jitter = Math.max(jitter ?? 0, own);
    }
    if (jitter !== undefined) sample.jitterMs = round(jitter * 1000);
    const receiveLoss = lossPercent(loss.lost, loss.expected);
    if (receiveLoss !== undefined) sample.receiveLossPercent = receiveLoss;
  }

  return { sample, counters };
}

/** Lost out of expected, as a percentage; nothing when no packets moved. */
function lossPercent(lost: number, expected: number): number | undefined {
  if (expected <= 0) return undefined;
  return round(Math.min(100, (lost / expected) * 100));
}
