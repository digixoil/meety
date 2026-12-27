# Deployment and Operations

Meety runs as a Docker Compose stack of two services, the `app` (Meety server
and web client) and `livekit` (media server), optionally with a bundled
`traefik`. Every scenario uses the same `deploy/compose/compose.yaml`; the
`.env` file selects the scenario. Run the commands in this guide from
`deploy/compose/`.

## Contents

- [Choose a scenario](#choose-a-scenario)
- [Requirements](#requirements)
  - [Host](#host)
  - [Bandwidth](#bandwidth)
  - [Network and DNS (server scenarios)](#network-and-dns-server-scenarios)
  - [Client addresses and proxies](#client-addresses-and-proxies)
  - [Browsers](#browsers)
- [Local scenarios](#local-scenarios)
  - [Debug from the IDE](#debug-from-the-ide)
  - [Local full stack](#local-full-stack)
  - [Local full stack behind Traefik](#local-full-stack-behind-traefik)
- [Server scenarios](#server-scenarios)
  - [Prepare](#prepare)
  - [Behind an existing Traefik](#behind-an-existing-traefik)
  - [Standalone with the bundled Traefik](#standalone-with-the-bundled-traefik)
  - [TURN security](#turn-security)
  - [Before sharing the address](#before-sharing-the-address)
- [Verifying a deployment](#verifying-a-deployment)
- [Operations](#operations)
- [Troubleshooting](#troubleshooting)
- [Kubernetes](#kubernetes)

## Choose a scenario

```mermaid
flowchart TD
    Q1{Where does it run?} -->|my computer| Q2{What for?}
    Q1 -->|a server| Q3{Is there already a Traefik on the server?}
    Q2 -->|change the code, hot reload| D[local-debug]
    Q2 -->|try the whole app| F[local-full]
    Q2 -->|watch it work: logs, traces, metrics| O[local-observability]
    Q2 -->|try the routing with HTTPS| LT[local-traefik]
    Q3 -->|yes| E[server-edge]
    Q3 -->|no, Meety gets ports 80/443| S[server-standalone]
```

| Scenario | Preset | Traefik | Image | Open |
| --- | --- | --- | --- | --- |
| Debug from the IDE (LiveKit only in Docker) | `local-debug` | none | n/a | `http://127.0.0.1:5173` (Vite) |
| Local full stack | `local-full` | none | built from checkout | `http://127.0.0.1:8080` |
| Local full stack with Grafana, Loki, Tempo, Prometheus ([observability](observability.md#grafana-stack-docker-compose)) | `local-observability` | none | built from checkout | `http://127.0.0.1:8080`, Grafana `http://127.0.0.1:3000` |
| Local full stack behind Traefik | `local-traefik` | bundled, `*.localhost` | built from checkout | `https://meet.localhost` |
| Server behind an existing Traefik | `server-edge` | existing (network `frontend`) | registry | `https://meet.<domain>` |
| Standalone server | `server-standalone` | bundled, Let's Encrypt | registry | `https://meet.<domain>` |

## Requirements

### Host

| Item | Requirement |
| --- | --- |
| Operating system | Linux on x86-64 (`linux/amd64`). Release images also exist for 64-bit ARM (`linux/arm64`), built from the same code but not yet tested on ARM hardware: reports are welcome. Docker Desktop on Windows (WSL 2) or macOS works for local scenarios. |
| Docker | Docker Engine 28.1 or later with Docker Compose 2.36 or later (`docker compose`, not `docker-compose`): LiveKit's media interface has a fixed name. |
| CPU, memory | 2 vCPU and 2 GB RAM for a few small meetings (estimate). Idle, the app uses about 30 MB and LiveKit about 20 MB; LiveKit forwards media without transcoding, so meetings cost bandwidth more than CPU. |
| Disk | About 0.6 GB for images (app 0.2 GB, LiveKit 0.1 GB, Traefik 0.25 GB); logs are capped at 3 x 10 MB per container. Nothing else grows. |
| Clock | Synchronized (NTP): admission tokens are valid for minutes. |
| Tools for the deployment check | `curl`, `openssl`, `python3`, `ss` (standard on most Linux servers). |
| UDP buffers | For more than a few people per meeting, raise the host's UDP buffers: `sysctl -w net.core.rmem_max=5000000 net.core.wmem_max=5000000`, kept in `/etc/sysctl.d/`. LiveKit logs "UDP receive buffer is too small for a production set-up" while they are smaller than it expects. |

### Bandwidth

Every participant sends one video stream in up to three qualities (simulcast)
and receives every other participant's stream in the quality its screen needs.
The server therefore carries about:

- **in:** participants × 2.3 Mbit/s with camera on (all three qualities plus audio);
- **out:** participants × (participants − 1) × 0.2 to 1.7 Mbit/s, depending
  on tile size (a full-screen video gets the highest quality).

| Meeting | Server in | Server out | Each participant's download |
| --- | --- | --- | --- |
| 2 people, cameras on | ~5 Mbit/s | 0.4–3.4 Mbit/s | 0.2–1.7 Mbit/s |
| 4 people | ~10 Mbit/s | 2.4–20 Mbit/s | 0.6–5 Mbit/s |
| 10 people (default cap) | ~23 Mbit/s | 18–150 Mbit/s | 1.8–15 Mbit/s |

These are estimates from LiveKit's default encodings, not measurements; a
load test is planned. Audio only is about 50 kbit/s per stream. The server's
**upload** is usually the limit on home connections.

### Network and DNS (server scenarios)

```mermaid
flowchart LR
    subgraph Internet
        B[Browser]
    end
    subgraph Host["Server (public IPv4 or port forwarding)"]
        T[Traefik :443]
        A[app :8080]
        L[LiveKit]
    end
    B -- "HTTPS meet.domain :443" --> T
    B -- "WSS rtc.domain :443 (signaling)" --> T
    B -- "TURN/TLS turn.domain :443" --> T
    T --> A
    T -- ":7880" --> L
    T -- ":5349" --> L
    A -- "room API, private network" --> L
    B == "UDP 7882 media (preferred)" ==> L
    B == "TCP 7881 media (UDP blocked)" ==> L
    B == "UDP 3478 TURN (strict NAT)" ==> L
```

1. **Three DNS names** point to the host's public address: `meet.<domain>`
   (web app), `rtc.<domain>` (signaling) and `turn.<domain>` (TURN over TLS).
   If your LAN has its own DNS (split DNS), answer all three the same way;
   mixing a LAN answer for one and a public answer for another sends pages and
   media different ways.
2. **Ports** reach the host (open in the firewall, forwarded by the router):

   | Port | Purpose | Through Traefik |
   | --- | --- | --- |
   | TCP 443 | web app, signaling, TURN over TLS | yes |
   | TCP 80 | HTTP to HTTPS redirect, ACME (standalone) | yes |
   | UDP 7882 | WebRTC media, single multiplexed port | no |
   | TCP 7881 | WebRTC media when UDP is blocked | no |
   | UDP 3478 | TURN over UDP for strict NATs | no |

   Media never passes through an HTTP proxy. If a media port is taken on the
   host (UDP 3478 often is, by another STUN/TURN server), choose another number
   with `MEETY_RTC_TCP_PORT`, `MEETY_RTC_UDP_PORT` or `MEETY_TURN_UDP_PORT` and
   forward that number: host and container use the same number because
   LiveKit tells browsers which port to use.
3. **A reachable address.** LiveKit finds its public address with STUN
   (`MEETY_RTC_USE_EXTERNAL_IP=true`) or uses `MEETY_RTC_NODE_IP`. Behind
   carrier-grade NAT (no inbound ports), browsers outside cannot reach the
   media ports: use a host with a public address.
4. **Hairpin NAT** (devices in the server's own LAN using the public address)
   must be supported by the router, or LAN devices need split DNS for all three
   names; see [Troubleshooting](#troubleshooting).

### Client addresses and proxies

Meety limits starts, joins and name changes per visitor address, and locks
out an address after repeated wrong creation codes. Behind proxies it takes
that address from `X-Forwarded-For`, read from the right for as long as each
hop is a trusted proxy (`Meety:Proxy:TrustedNetworks`). Every proxy on the way
must be listed and must pass the address on; otherwise all visitors share one
address, so one busy person (or one wrong-code guesser) blocks everybody.

| Deployment | Proxies | Trusted networks | Also needed |
| --- | --- | --- | --- |
| Compose behind an existing Traefik | Traefik | the subnet of its Docker network (`MEETY_TRUSTED_PROXY_NETWORK`; `./verify.sh` prints it) | |
| Compose with the bundled Traefik | Traefik | the subnet of the `meety-edge` network | |
| Kubernetes facing the internet | ingress controller | its pod network | the controller keeps the source address (`externalTrafficPolicy: Local`) |
| Kubernetes behind an edge proxy | edge proxy, ingress controller | the pod network and the edge's address | as above, and the controller trusts the edge's forwarded headers |

Details, the case of an edge proxy in Docker on a cluster node (Docker
masquerades it), and a way to see what arrives: `deploy/kubernetes/README.md`,
"Client addresses". A proxy that visitors can reach directly must never be in
the list.

### Browsers

Current Chrome, Edge, Firefox and Safari on desktop, Chrome on Android and
Safari on iOS. Camera and microphone need HTTPS (except on `localhost` or
`127.0.0.1`). Automated tests run in Chromium; manual checks are listed in
[manual-testing.md](manual-testing.md).

## Local scenarios

Every local preset needs this machine's LAN IPv4 address as the media address:
browsers never send WebRTC media over the loopback interface, so LiveKit cannot
advertise `127.0.0.1`. After copying a preset, run `./set-local-ip.sh` (it
detects the address: on WSL with Docker Desktop the Windows LAN address, on
Linux the default route's source, on macOS the default interface; or pass it as
an argument). It sets `MEETY_RTC_NODE_IP` and `MEETY_RTC_BIND=0.0.0.0`. If the
address changes (other network, VPN), run it again and `docker compose up -d
--wait`. Windows may ask to allow Docker Desktop through the firewall on
private networks. Symptom when it is wrong: joining fails after a few seconds
and LiveKit logs `removing participant without connection` with
`requestsReceived: 0`.

### Debug from the IDE

```sh
cp presets/local-debug.env.example .env && ./set-local-ip.sh
docker compose up -d livekit
cd ../../src && dotnet run --project Meety.Server        # http://127.0.0.1:8080
cd Meety.Web && npm ci && npm run dev                     # http://127.0.0.1:5173
```

Vite proxies `/api`, `/health`, `/system` and `/integration` to the server.
The Aspire development stack starts all three with one command
([developer guide](developer-guide.md#a-development-stack-aspire)). The server uses
`appsettings.Development.json`, whose LiveKit key and secret match the preset.
Phones on the LAN reach the media ports through the same LAN address, but
browsers need HTTPS for camera access except on `localhost`/`127.0.0.1`, so test
phones with a server scenario.

### Local full stack

```sh
cp presets/local-full.env.example .env && ./set-local-ip.sh
docker compose up -d --build --wait
./verify.sh              # all PASS; HTTPS-only checks are skipped
```

Open exactly `http://127.0.0.1:8080` (not `localhost`): the server accepts
changes only from its configured address.

### Local full stack with observability

```sh
cp presets/local-observability.env.example .env && ./set-local-ip.sh
docker compose up -d --build --wait
```

The local full stack plus Grafana (`http://127.0.0.1:3000`, `admin` /
`admin`) with Loki, Tempo, Prometheus and Alloy; the app runs the Diagnostic
profile and LiveKit sends its events and metrics. For development only; what
to look at: [observability.md](observability.md#grafana-stack-docker-compose).

### Local full stack behind Traefik

Uses `meet.localhost`, `rtc.localhost` and `turn.localhost` (browsers resolve
`*.localhost` to 127.0.0.1). HTTPS needs host port 443 free; the HTTP-to-HTTPS
redirect listens on 8088, because port 80 is often taken on developer machines
(on Windows by the HTTP.sys driver, shown as process "System", PID 4). ACME
cannot issue certificates for `.localhost`: Traefik logs ACME errors and serves
its self-signed default certificate. Accept the browser warning once for
`https://meet.localhost` and once for `https://rtc.localhost`.

```sh
cp presets/local-traefik.env.example .env && ./set-local-ip.sh
docker compose up -d --build --wait
```

## Server scenarios

### Prepare

1. Meet the [requirements](#requirements): DNS, ports, Docker.
2. Images: releases are public on Docker Hub (`docker.io/russlank/meety`,
   the default of `MEETY_IMAGE`). For a private copy in your own registry,
   set `MEETY_IMAGE` to it and `docker login` there with a pull-only account.
3. Copy the `deploy/compose/` folder to the server (nothing else from the
   repository is needed).
4. Create LiveKit credentials
   ([configuration.md](configuration.md#generating-livekit-credentials)).

### Behind an existing Traefik

The existing Traefik must watch Docker labels, have the entry point
`websecure` (443) and a certificate resolver (default name `myresolver`), and
share a Docker network with the stack (default `frontend`). Adjust
`MEETY_TRAEFIK_ENTRYPOINT`, `MEETY_TRAEFIK_CERTRESOLVER` and
`MEETY_EDGE_NETWORK` if yours differ.

```sh
cp presets/server-edge.env.example .env && chmod 600 .env
# edit .env: domains, MEETY_VERSION, MEETY_LIVEKIT_API_KEY / _SECRET, MEETY_CREATION_CODE
docker compose pull
docker compose up -d --wait
./verify.sh
```

Labels on the services create these routers (prefixed with
`COMPOSE_PROJECT_NAME`):

| Router | Rule | Target |
| --- | --- | --- |
| `<project>-meet` (HTTP) | `Host(meet.<domain>)` | app:8080 |
| `<project>-rtc` (HTTP, WebSocket) | `Host(rtc.<domain>)` | livekit:7880 |
| `<project>-turn` (TCP, TLS terminated) | `HostSNI(turn.<domain>)` | livekit:5349 |

Other stacks, also a second Meety, can share this network. Give each its own
`COMPOSE_PROJECT_NAME`: Docker answers a plain service name such as `livekit`
with the containers of every stack in the network, so Meety's containers call
each other by `<project>-app` and `<project>-livekit`. In a `compose.yaml` from
before 0.3.2, change `Meety__LiveKit__ApiUrl` and the networks of both services
as in the current file.

### Standalone with the bundled Traefik

The bundled Traefik binds 80/443, redirects HTTP to HTTPS and obtains Let's
Encrypt certificates with the TLS-ALPN challenge. It reads Docker labels
through a read-only Docker socket and only routes containers of this Compose
project. Try `MEETY_ACME_CA_SERVER` with the staging directory first to avoid
rate limits.

```sh
cp presets/server-standalone.env.example .env && chmod 600 .env
# edit .env: domains, MEETY_ACME_EMAIL, MEETY_VERSION, LiveKit credentials, MEETY_CREATION_CODE
docker compose pull
docker compose up -d --wait
./verify.sh
```

### TURN security

The server presets enable LiveKit's embedded TURN, which helps browsers on
networks that block direct media (UDP 3478, and TLS on `turn.<domain>:443`).
Everyone in a meeting receives TURN credentials. Choose one of three levels:

| Level | Setting | What TURN can reach |
| --- | --- | --- |
| Off | `MEETY_TURN_ENABLED=false` | nothing; a few restrictive networks cannot connect |
| Standard (default) | nothing to set | LiveKit's built-in rules: no private addresses, LiveKit's own address only on its media ports, but **any other public address**, also after the meeting |
| Hardened | `./set-turn-scope.sh` | only LiveKit's media ports at this server's address |

With standard TURN, anyone who can join a meeting (anyone with a link) can
use the server to send UDP traffic to other hosts on the internet, from the
server's address ([security.md](security.md#turn)). Hardened TURN removes
that; it needs the server's media address, which the script writes to `.env`
together with the peer lists, so what LiveKit advertises and what TURN allows
cannot drift apart:

```sh
./set-turn-scope.sh 203.0.113.10        # fixed public address (or the LAN address of a LAN-only server)
./set-turn-scope.sh --discover          # the public address, found the way LiveKit finds it (STUN)
docker compose up -d --wait             # applies it (recreates LiveKit; ends active meetings)
./verify.sh                             # "hardened TURN: relays only to LiveKit at ..."
```

- **Changing public address** (home connection, router restart): run
  `./set-turn-scope.sh --discover --apply` on a schedule, for example every
  5 minutes from cron:
  `*/5 * * * * cd /path/to/deploy/compose && ./set-turn-scope.sh --discover --apply >>turn-scope.log 2>&1`.
  It does nothing while the address is unchanged; after a change it updates
  `.env` and recreates LiveKit (meetings on the old address had stopped
  working anyway). When discovery fails or reports no public address of its
  own (carrier-grade NAT), it changes nothing and exits with 3. Until it
  runs after a change, TURN refuses the new address and can still reach the
  old one, but only on LiveKit's media ports.
- **LAN-only server:** standard TURN cannot reach LiveKit at a private
  address (LiveKit refuses private peers), so TURN only helps there in
  hardened mode: `./set-turn-scope.sh <LAN address>`.
- **Relays reach LiveKit through its advertised address** from inside the
  server, so the host or the router must hairpin that address (as for LAN
  devices).
- **Back to standard:** remove the two `MEETY_TURN_*_PEER_CIDRS` lines from
  `.env`, restore the preset's media address settings (public server:
  `MEETY_RTC_USE_EXTERNAL_IP=true` and an empty `MEETY_RTC_NODE_IP`), then
  `docker compose up -d --wait`.
- **Kubernetes:** `./set-turn-scope.sh --print <address>` (or
  `--print --discover`) prints `rtc.node_ip`, `rtc.use_external_ip: false`
  and the peer lists for `livekit.yaml`; apply the Secret and recreate the
  LiveKit pod (`kubectl apply -k .` does both with the example's generators;
  with a secrets tool, restart it yourself). LiveKit's log no longer says
  "found external IP via STUN" once the lines are in use. A changing address
  needs the same steps again; there is no automation for it.
- **Upgrading Meety does not change TURN.** The TURN level is part of
  LiveKit's configuration (`.env` and `compose.yaml`, or `livekit.yaml`), not
  of the Meety image: pulling a new image leaves it as it was.
- `ci/turn-check.sh` in the repository tests both levels: what TURN relays
  to, and audio and video over TURN/UDP and TURN/TLS in real browsers.

### Before sharing the address

- Choose the TURN level ([TURN security](#turn-security)): standard
  (default), hardened or off.
- Set `MEETY_CREATION_CODE` (8 or more characters): starting a meeting then
  needs the code; joining with a link does not. Without it, anyone who finds
  the address can start meetings
  ([security.md](security.md#abuse-controls)).
- Pin a release in `MEETY_VERSION` (for example `0.5.1`); it comes from
  Docker Hub (`MEETY_IMAGE`, default `docker.io/russlank/meety`). `dev` (newest `main`)
  and branch images are only in the project's build registry.
- Run the real-device checks in [manual-testing.md](manual-testing.md) once.

## Verifying a deployment

`./verify.sh` (in `deploy/compose/`, next to `.env`) checks the running stack
from the host and prints `PASS`, `FAIL`, `WARN` or `SKIP` per check, then a
summary; the exit code is 0 when nothing failed. It never prints secrets, so
its output can be shared.

| Section | Checks |
| --- | --- |
| containers | `app` and `livekit` report healthy |
| DNS | every name resolves, all to the same address (`*.localhost` counts as loopback) |
| certificates | valid certificate on 443 for `meet`, `rtc` and `turn` (TURN over TLS) |
| web app and signaling | ready (LiveKit accepts the app's credentials), version, HSTS, Content-Security-Policy, signaling answers `OK`, the LiveKit management API is not reachable through the signaling address (HTTPS setups) |
| proxy trust | `MEETY_TRUSTED_PROXY_NETWORK` is the subnet of the proxy network (with Traefik); otherwise a warning with the value to set |
| LiveKit media address and ports | the address LiveKit gives browsers is reachable (public for servers), the media ports listen |
| TURN security | the TURN level LiveKit runs with: off or hardened matching the advertised address pass; standard warns (relays to any public address); hardened for another address fails; a public address that STUN now reports differently warns |
| API flow | set a name, a wrong creation code is refused, start a meeting, join it, a request from another site is refused |

With a creation code set, each run uses one of the host's 5 wrong-code
attempts per quarter hour. After 5 runs within 15 minutes, starting from the
host is locked until the quarter hour ends, and the script reports that as a
`WARN`.

Right after `docker compose up -d --wait`, Traefik may need a few seconds to
add the routes (it answers 404 until then); the script waits for that. What it
cannot see from the host, such as router port forwarding and real networks, is
covered by [manual-testing.md](manual-testing.md).

## Operations

| Task | Steps |
| --- | --- |
| Image tags | `X.Y.Z` (pin this in production), `X.Y`, `X`, `latest` (newest stable release) and `dev` (newest `main`, for test servers); `feature-<name>` and `fix-<name>` (newest commit of branch `feature/<name>` or `fix/<name>`, for trying a branch on a test server; project registry only), `integration-<name>` the same for several features together. Releases are built for `linux/amd64` and `linux/arm64` (Docker picks the one for the host); `dev` and branch images for `linux/amd64` only. |
| Upgrade | Set the new `MEETY_VERSION` (and LiveKit/Traefik images when changed), `docker compose pull`, `docker compose up -d --wait`, `./verify.sh`. A LiveKit restart ends active meetings; an app-only restart does not. |
| Roll back | Set the previous `MEETY_VERSION`, `docker compose up -d --wait`. |
| Back up | The volumes `<project>_app-keys` (cookie key ring) and `<project>_traefik-data` (certificates), and `.env`. Losing the key ring only resets saved display names. |
| Rotate the LiveKit secret | Generate new credentials, update `.env`, `docker compose up -d` (restarts app and LiveKit; active meetings end). |
| Change the creation code | Edit `MEETY_CREATION_CODE`, `docker compose up -d` (restarts the app only; meetings continue). |
| Scheduled meetings and API keys | Set `MEETY_SCHEDULING_SIGNING_SECRET` once and back it up with `.env`: changing or losing it makes every scheduled link sent so far stop working ([configuration.md](configuration.md#scheduled-meetings)). To replace an API key, set the new one as `MEETY_INTEGRATION_API_KEY_2`, `docker compose up -d`, move the applications, then remove the old one. Both restart the app only. |
| Logs | `docker compose logs -f app livekit`: JSON on stdout, rotated by Docker (3 x 10 MB per container). No names, links, tokens, keys or secrets. No access log in the bundled Traefik, because paths contain meeting links. Set retention for any log collector you add. |
| Health | `/health/live` (process), `/health/ready` (LiveKit's room API answers and accepts the key and secret) for monitoring. |
| Telemetry | Off by default. To export logs, traces and metrics, and for what to avoid in production (Diagnostic profile left on, public webhook route, alerts on the old health check error lines), see [observability.md](observability.md#in-production). |
| Stop / remove | `docker compose down` (keeps volumes); `docker compose down -v` also deletes the key ring and certificates. |

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| `meet` or `rtc` answers 404 | Traefik has no route: right after start, wait a few seconds; otherwise check that the containers are on the Traefik network (`docker inspect <project>-app-1 --format '{{json .NetworkSettings.Networks}}'`) and the Traefik logs. |
| Certificate error | Traefik could not get a certificate: DNS must point to the host and 443 (TLS-ALPN) must reach Traefik; see the Traefik logs for ACME errors. |
| Page loads, "Cross-origin request rejected" | Open exactly the address in `MEETY_PUBLIC_BASE_URL`. |
| "Media server unavailable" | LiveKit is down or unreachable from the app: `docker compose ps`, `docker compose logs livekit`. |
| Not ready, log "rejected the credentials" | The app's `MEETY_LIVEKIT_API_KEY`/`SECRET` do not match LiveKit's keys (both come from `.env` in Compose; check the Kubernetes secret). |
| App stops at startup naming a setting | Validation failed; the message names the key. For example the development LiveKit secret on a public address, a path in the LiveKit API URL, or `ws://` signaling with an `https` address. |
| "The server is busy" | More meeting requests at once than the server takes (64), or LiveKit answers slowly; retry, check LiveKit's load and logs. |
| Joining fails after a few seconds | Media ports do not reach the host, or LiveKit advertises the wrong address. `docker compose logs livekit \| grep 'removing participant without connection'` with `requestsReceived: 0` confirms it; check forwarding, firewall and `MEETY_RTC_NODE_IP`. |
| Works from mobile data, not from the home LAN | The router does not support hairpin NAT: enable it, or use split DNS for all three names with LAN addresses (and `MEETY_RTC_NODE_IP` set to the LAN address for LAN-only use). |
| Hardened TURN: media fails after the public address changed | `./verify.sh` warns "this host's public address is now ...": `./set-turn-scope.sh --discover --apply` (or the new fixed address), and schedule it. |
| Works at home, not from a company network | UDP is blocked there: the browser falls back to TCP 7881 or TURN over TLS on 443; check that both reach the host. |
| "Access to your camera was blocked" | The browser or the phone's system settings deny the site; see the [user guide](user-guide.md#camera-or-microphone-blocked). |
| No sound until clicked | The browser blocked autoplay: use "Turn on sound". |
| "Try again in N seconds." | A rate limit for that address (429); many people behind one shared address (office, school) share it: raise `MEETY_RATE_*` ([configuration.md](configuration.md)). If unrelated visitors hit it together, Meety sees a proxy's address instead of theirs: see [Client addresses and proxies](#client-addresses-and-proxies). |

## Kubernetes

`deploy/kubernetes/` holds a generic Kustomize example that deploys the app
and LiveKit together: a base, an example overlay to copy, and an optional
component for TURN over TLS through Traefik. Its README covers prerequisites,
install, checks, upgrade and rollback.

How it differs from Compose:

- Signaling goes through the ingress on `/rtc` only. The LiveKit management
  API is not routed. Network policies admit only the ingress controller's
  namespace to the app, and only it and the app to LiveKit signaling.
- LiveKit's media ports are `hostPort`s on the node labelled `meety.media=true`.
  Forward them to that node; the namespace therefore enforces the `privileged`
  Pod Security profile.
- Readiness uses `/health/live`, so the app stays reachable and reports
  "Media server unavailable" itself while LiveKit is down.
- Secrets are generated from git-ignored files in the overlay; a changed
  value renames the Secret, which restarts the pods that use it. With a
  secrets tool instead (External Secrets, Sealed Secrets, SOPS) restart
  them yourself after a change.
- Run one replica of the app for each LiveKit, and no other application on that
  LiveKit: the limit of active meetings and the rate limits are counted in one
  process, and every room of the LiveKit counts.
- The cluster must provide a few things the overlay cannot: `hostPort`
  support, admission for it, NetworkPolicy, a visitor address that survives
  the ingress controller, and raised UDP buffers on the media node. The
  README lists them as "Cluster requirements". It covers two scenarios: the
  cluster facing the internet, or behind an edge proxy that terminates TLS.
- `deploy/kubernetes/verify.sh <meet> <rtc> [turn]` checks any deployment
  from outside by its public names.

Compose remains fully supported.
