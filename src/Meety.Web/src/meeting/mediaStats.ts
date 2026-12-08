/** One media statistics sample from the browser's WebRTC statistics: round trip, jitter, packet
 * loss since the last sample, how the connection is made (direct, through a STUN-discovered
 * address, or relayed by TURN; UDP or TCP) and what limits the sent video. Only numbers and the
 * standard's fixed words: never addresses, ports or ids. */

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

/** Cumulative packet counters, to compute the loss since the previous sample. */
export interface PacketCounters {
  sent: number;
  sentLost: number;
  received: number;
  receivedLost: number;
}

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

/** Summarizes the reports of several tracks (they share the connection's statistics: entries are
 * taken once each, by id). */
export function summarizeStats(
  reports: Iterable<Iterable<unknown>>,
  previous: PacketCounters | null,
): { sample: MediaSample; counters: PacketCounters } {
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

  const counters: PacketCounters = { sent: 0, sentLost: 0, received: 0, receivedLost: 0 };
  let jitter: number | undefined;
  let limitation: string | undefined;
  for (const stat of all) {
    if (stat.type === 'outbound-rtp') {
      counters.sent += numberOf(stat, 'packetsSent') ?? 0;
      limitation = wordOf(stat, 'qualityLimitationReason', limitations, limitation);
    } else if (stat.type === 'remote-inbound-rtp') {
      counters.sentLost += Math.max(0, numberOf(stat, 'packetsLost') ?? 0);
    } else if (stat.type === 'inbound-rtp') {
      counters.received += numberOf(stat, 'packetsReceived') ?? 0;
      counters.receivedLost += Math.max(0, numberOf(stat, 'packetsLost') ?? 0);
      const own = numberOf(stat, 'jitter');
      if (own !== undefined) jitter = Math.max(jitter ?? 0, own);
    }
  }

  const sample: MediaSample = {};
  const rtt = numberOf(pair, 'currentRoundTripTime');
  if (rtt !== undefined) sample.rttMs = round(rtt * 1000);
  if (jitter !== undefined) sample.jitterMs = round(jitter * 1000);
  if (local) {
    sample.candidate = wordOf(local, 'candidateType', candidateTypes, 'unknown');
    sample.transport = wordOf(local, 'protocol', transports, 'unknown');
    sample.relay = wordOf(local, 'relayProtocol', relayProtocols, 'none');
  }
  if (limitation) sample.limitation = limitation;
  const since = previous ?? { sent: 0, sentLost: 0, received: 0, receivedLost: 0 };
  const sendLoss = lossPercent(counters.sentLost - since.sentLost, counters.sent - since.sent);
  const receiveLoss = lossPercent(
    counters.receivedLost - since.receivedLost,
    counters.received - since.received + (counters.receivedLost - since.receivedLost),
  );
  if (sendLoss !== undefined) sample.sendLossPercent = sendLoss;
  if (receiveLoss !== undefined) sample.receiveLossPercent = receiveLoss;
  return { sample, counters };
}

/** Lost out of expected, as a percentage; nothing when no packets moved (or counters reset). */
function lossPercent(lost: number, total: number): number | undefined {
  if (total <= 0 || lost < 0) return undefined;
  return round(Math.min(100, (lost / total) * 100));
}
