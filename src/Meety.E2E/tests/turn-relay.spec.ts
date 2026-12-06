import { expect, test, type Browser, type Page } from '@playwright/test';
import { enterMeeting, expectRemoteAudio, expectVideoPlaying, joinFromLink, startMeeting } from './helpers';

/** Media over LiveKit's embedded TURN only (ci/turn-check.sh relay). Both browsers allow relay
 * candidates only and use only the TURN server of one transport: "udp" (turn:, UDP 3478) or "tls"
 * (turns: on 443 through the reverse proxy). Skipped unless MEETY_E2E_TURN names the transport. */
const transport = process.env.MEETY_E2E_TURN;

/** Forces every RTCPeerConnection onto relay candidates of one TURN transport and records them. */
const forceRelay = (wanted: string) => {
  const Native = window.RTCPeerConnection;
  const record = { connections: [] as RTCPeerConnection[], offered: [] as string[] };
  (window as unknown as { __relay: typeof record }).__relay = record;
  const restrict = (config?: RTCConfiguration): RTCConfiguration => {
    const servers = (config?.iceServers ?? []).map((server) => {
      const urls = ([] as string[]).concat(server.urls);
      record.offered.push(...urls);
      return { ...server, urls: urls.filter((url) => (wanted === 'tls' ? url.startsWith('turns:') : url.startsWith('turn:'))) };
    });
    return { ...config, iceTransportPolicy: 'relay', iceServers: servers.filter((server) => server.urls.length > 0) };
  };
  class RelayOnly extends Native {
    constructor(config?: RTCConfiguration) {
      super(restrict(config));
      record.connections.push(this);
    }
    override setConfiguration(config?: RTCConfiguration): void {
      super.setConfiguration(restrict(config));
    }
  }
  window.RTCPeerConnection = RelayOnly;
};

interface Route {
  localType: string;
  localAddress: string;
  relayedFrom: string;
  relayProtocol: string;
  url: string;
  remoteAddress: string;
  remoteType: string;
  bytesReceived: number;
}

/** The selected candidate pair of every connected peer connection. */
function routes(page: Page): Promise<Route[]> {
  return page.evaluate(async () => {
    const record = (window as unknown as { __relay: { connections: RTCPeerConnection[] } }).__relay;
    const result: Route[] = [];
    for (const connection of record.connections) {
      if (connection.connectionState !== 'connected') continue;
      const stats = new Map<string, Record<string, unknown>>();
      (await connection.getStats()).forEach((entry: Record<string, unknown>) => stats.set(entry.id as string, entry));
      for (const entry of stats.values()) {
        if (entry.type !== 'transport' || !entry.selectedCandidatePairId) continue;
        const pair = stats.get(entry.selectedCandidatePairId as string);
        const local = pair && stats.get(pair.localCandidateId as string);
        const remote = pair && stats.get(pair.remoteCandidateId as string);
        if (!pair || !local || !remote) continue;
        result.push({
          localType: local.candidateType as string,
          localAddress: `${local.address as string}:${local.port as number}`,
          relayedFrom: local.relatedAddress ? `${local.relatedAddress as string}:${local.relatedPort as number}` : '',
          relayProtocol: (local.relayProtocol as string) ?? '',
          url: (local.url as string) ?? '',
          remoteAddress: `${remote.address as string}:${remote.port as number}`,
          remoteType: remote.candidateType as string,
          bytesReceived: (pair.bytesReceived as number) ?? 0,
        });
      }
    }
    return result;
  });
}

async function relayVisitor(browser: Browser): Promise<Page> {
  // The local stack serves a self-signed certificate.
  const context = await browser.newContext({ ignoreHTTPSErrors: true, permissions: ['camera', 'microphone'] });
  await context.addInitScript(forceRelay, transport ?? '');
  return context.newPage();
}

// The local stack's TURN/TLS certificate is self-signed; WebRTC checks it separately from pages.
test.use({
  launchOptions: {
    args: ['--use-fake-device-for-media-stream', '--use-fake-ui-for-media-stream', '--autoplay-policy=no-user-gesture-required', '--ignore-certificate-errors'],
  },
});

test.describe('TURN relay', () => {
  test.skip(!transport, 'set MEETY_E2E_TURN=udp|tls (ci/turn-check.sh relay)');
  // One retry: on Docker Desktop the relay reaches LiveKit back through the Windows host, and the
  // first connection of a fresh stack occasionally fails ICE. ci/turn-check.sh reports a retry.
  test.describe.configure({ retries: 1 });

  test(`audio and video flow over TURN/${transport ?? '-'} only`, async ({ browser }) => {
    const host = await relayVisitor(browser);
    const guest = await relayVisitor(browser);

    const link = await startMeeting(host, 'Relay host');
    await enterMeeting(host);
    await joinFromLink(guest, link, 'Relay guest');
    await enterMeeting(guest);
    for (const page of [host, guest]) {
      await page.getByRole('button', { name: 'Microphone: off' }).click();
      await page.getByRole('button', { name: 'Camera: off' }).click();
    }

    for (const [page, other] of [[host, 'Relay guest'], [guest, 'Relay host']] as const) {
      await expectVideoPlaying(page, other);
      await expectRemoteAudio(page);
    }

    const expectedProtocol = transport === 'tls' ? 'tls' : 'udp';
    for (const page of [host, guest]) {
      const offered = await page.evaluate(() => (window as unknown as { __relay: { offered: string[] } }).__relay.offered);
      expect(offered.some((url) => url.startsWith(transport === 'tls' ? 'turns:' : 'turn:'))).toBe(true);

      const before = await routes(page);
      expect(before.length).toBeGreaterThan(0);
      // The local candidate is the TURN allocation, or a peer-reflexive candidate learnt on it
      // (LiveKit sees the relay's packets from another address, e.g. Docker's gateway): either way
      // it belongs to the TURN server and protocol under test. No host or srflx candidate exists.
      for (const route of before) {
        expect(['relay', 'prflx']).toContain(route.localType);
        expect(route.relayProtocol).toBe(expectedProtocol);
        expect(route.url.startsWith(transport === 'tls' ? 'turns:' : 'turn:')).toBe(true);
      }
      // Recorded for the ICE candidate addresses LiveKit's TURN relays to.
      console.log(`TURN/${transport} routes: ${JSON.stringify(before.map(({ bytesReceived, ...rest }) => rest))}`);
      const received = (list: Route[]) => list.reduce((sum, route) => sum + route.bytesReceived, 0);
      await expect.poll(async () => received(await routes(page))).toBeGreaterThan(received(before));
    }
  });
});
