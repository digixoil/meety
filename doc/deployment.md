# Deployment and Operations

Meety runs as a Docker Compose stack: the `app` (Meety server and web client),
`livekit` (media) and, optionally, `traefik`. All scenarios use
`deploy/compose/compose.yaml`; the `.env` file selects the shape. Start from a
preset:

| Scenario | Preset | Traefik | Image | Open |
| --- | --- | --- | --- | --- |
| Debug from the IDE (LiveKit only in Docker) | `local-debug` | none | n/a | `http://127.0.0.1:5173` (Vite) |
| Local full stack | `local-full` | none | built from checkout | `http://127.0.0.1:8080` |
| Local full stack behind Traefik | `local-traefik` | bundled, `*.localhost` | built from checkout | `https://meet.localhost` |
| Server behind an existing Traefik | `server-edge` | existing (network `frontend`) | registry | `https://meet.<domain>` |
| Standalone server | `server-standalone` | bundled, Let's Encrypt | registry | `https://meet.<domain>` |

Compose v2 is required. Run the commands from `deploy/compose/`.

## Local scenarios

### Debug from the IDE

```sh
cp presets/local-debug.env.example .env
docker compose up -d livekit
cd ../../src && dotnet run --project Meety.Server        # http://127.0.0.1:8080
cd Meety.Web && npm ci && npm run dev                     # http://127.0.0.1:5173
```

Vite proxies `/api`, `/health` and `/system` to the server. The server uses
`appsettings.Development.json`, whose LiveKit key and secret match the preset.
For phones on the LAN set `MEETY_RTC_NODE_IP` to the machine's LAN address and
`MEETY_RTC_BIND=0.0.0.0` (browsers need HTTPS for camera access except on
`localhost`, so test phones with the `local-traefik` or a server scenario).

### Local full stack

```sh
cp presets/local-full.env.example .env
docker compose up -d --build
docker compose ps        # app and livekit become "healthy"
```

### Local full stack behind Traefik

Uses `meet.localhost`, `rtc.localhost` and `turn.localhost` (browsers resolve
`*.localhost` to 127.0.0.1). HTTPS needs host port 443 free; the HTTP-to-HTTPS
redirect listens on 8088, because port 80 is often taken on developer machines
(on Windows by the HTTP.sys driver, shown as process "System", PID 4). Traefik
needs a few seconds after start to discover the containers; until then it
answers 404. ACME cannot issue
certificates for `.localhost`: Traefik logs ACME errors and serves its
self-signed default certificate. Accept the browser warning once for
`https://meet.localhost` and once for `https://rtc.localhost`.

```sh
cp presets/local-traefik.env.example .env
docker compose up -d --build
```

## Server scenarios

### Prerequisites

1. DNS: `meet.<domain>`, `rtc.<domain>` and `turn.<domain>` point to the host.
2. Firewall / NAT port forwarding to the host:

   | Port | Purpose |
   | --- | --- |
   | TCP 443 (and 80) | Traefik: web app, signaling, TURN/TLS, ACME |
   | UDP 7882 | WebRTC media (single multiplexed port) |
   | TCP 7881 | WebRTC over TCP fallback |
   | UDP 3478 | TURN over UDP |

   Media never passes through an HTTP proxy. Behind carrier-grade NAT without
   inbound ports, browsers outside the network cannot reach the media ports;
   use a host with a public address.
3. Registry access: `docker login registry.digixoil.se` (pull account) when the
   registry requires authentication.
4. LiveKit credentials ([configuration.md](configuration.md#generating-livekit-credentials)).

### Behind an existing Traefik

The existing Traefik must watch Docker labels, have the entry point
`websecure` (443) and a certificate resolver (default name `myresolver`), and
share a Docker network with the stack (default `frontend`). Adjust
`MEETY_TRAEFIK_ENTRYPOINT`, `MEETY_TRAEFIK_CERTRESOLVER` and
`MEETY_EDGE_NETWORK` if yours differ.

```sh
cp presets/server-edge.env.example .env && chmod 600 .env
# edit .env: domains, MEETY_VERSION, MEETY_LIVEKIT_API_KEY / _SECRET
docker compose pull
docker compose up -d
```

Labels on the services create these routers (prefixed with
`COMPOSE_PROJECT_NAME`):

| Router | Rule | Target |
| --- | --- | --- |
| `<project>-meet` (HTTP) | `Host(meet.<domain>)` | app:8080 |
| `<project>-rtc` (HTTP, WebSocket) | `Host(rtc.<domain>)` | livekit:7880 |
| `<project>-turn` (TCP, TLS terminated) | `HostSNI(turn.<domain>)` | livekit:5349 |

### Standalone with the bundled Traefik

The bundled Traefik binds 80/443, redirects HTTP to HTTPS and obtains Let's
Encrypt certificates with the TLS-ALPN challenge. It reads Docker labels
through a read-only Docker socket and only routes containers of this Compose
project. Try `MEETY_ACME_CA_SERVER` with the staging directory first to avoid
rate limits.

```sh
cp presets/server-standalone.env.example .env && chmod 600 .env
# edit .env: domains, MEETY_ACME_EMAIL, MEETY_VERSION, LiveKit credentials
docker compose pull
docker compose up -d
```

## Verifying a deployment

```sh
docker compose ps                                   # all services healthy
curl -fsS https://meet.<domain>/health/ready        # Healthy (LiveKit reachable)
curl -fsS https://meet.<domain>/system/component-identity
curl -fsS https://rtc.<domain>/                     # OK
docker compose logs --since 10m app livekit
```

## Operations

| Task | Steps |
| --- | --- |
| Image tags | `X.Y.Z` (pin this in production), `X.Y`, `X`, `latest` (newest stable release) and `dev` (newest `main`, for test servers). |
| Upgrade | Set the new `MEETY_VERSION` (and LiveKit/Traefik images when changed), `docker compose pull`, `docker compose up -d`, verify as above. A LiveKit restart ends active meetings; an app-only restart does not. |
| Roll back | Set the previous `MEETY_VERSION`, `docker compose up -d`. |
| Back up | The volumes `<project>_app-keys` (cookie key ring) and `<project>_traefik-data` (certificates), and `.env`. Losing the key ring only resets saved display names. |
| Rotate the LiveKit secret | Generate new credentials, update `.env`, `docker compose up -d` (restarts app and LiveKit; active meetings end). |
| Logs | JSON on stdout, rotated by Docker (3 x 10 MB per container). No access log in the bundled Traefik, because paths contain meeting links. Set retention for any log collector you add. |
| Clock | Keep the host clock synchronized (NTP): LiveKit tokens are time-bound. |
| Stop / remove | `docker compose down` (keeps volumes); `docker compose down -v` also deletes the key ring and certificates. |

## Kubernetes (planned)

`deploy/kubernetes/` is reserved for manifests or a chart that deploy the
application and LiveKit together. Until then Compose is the supported
deployment.
