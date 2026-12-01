# Architecture

Meety is one ASP.NET Core application plus one LiveKit media server, optionally
behind Traefik. The application owns the user workflow (display name, creating
meetings, admission tokens); LiveKit owns rooms, participants and media.

```mermaid
flowchart TD
    A[Browser A] -->|HTTPS meet.*| T[Traefik]
    B[Browser B] -->|HTTPS meet.*| T
    A -->|WSS rtc.*| T
    T -->|HTTP 8080| M[Meety server: API + web client]
    T -->|HTTP 7880 signaling| L[LiveKit: rooms, SFU, TURN]
    T -->|TCP 5349 turn.* TLS terminated| L
    M -->|private room API + health| L
    A <-->|WebRTC media UDP 7882 / TCP 7881 / TURN UDP 3478| L
    B <-->|WebRTC media| L
```

## Components

| Component | Responsibility | State |
| --- | --- | --- |
| `Meety.Server` | Serves the web client; display-name cookie; creates rooms; issues room-scoped LiveKit tokens; health and identity endpoints | None, except the Data Protection key ring (protects the cookie) |
| `Meety.Web` | Browser UI: name, start, pre-join, meeting; LiveKit JavaScript SDK | Browser memory only (no tokens in storage) |
| LiveKit | Room lifecycle and expiry, selective forwarding of media, embedded TURN | In memory (a restart ends all meetings) |
| Traefik | TLS, routing of `meet.*`, `rtc.*` and `turn.*` | ACME certificates |

There is no database and no duplicate room registry: LiveKit is authoritative
for whether a room exists. Room expiry is LiveKit's `empty_timeout` (never
joined) and `departure_timeout` (after the last participant left);
`auto_create` is off, so an old link or token can never recreate a room.

## Request paths

| Path | Served by |
| --- | --- |
| `/` and client routes such as `/conference/{key}` | `index.html` of the web client (no caching) |
| `/assets/*` | Content-hashed client files (cached for a year) |
| `/api/*` | Minimal API endpoints; unknown paths return a ProblemDetails 404, never the client page |
| `/health/live`, `/health/ready` | Liveness (process) and readiness (LiveKit reachable within 3 s) |
| `/system/component-identity` | Version, commit, branch and repository of the running build |

## Server structure

One project organized by feature folder: `Hosting/` (settings, validation,
security headers, container probe, log catalog), `Diagnostics/` (health,
identity). Feature folders for identity, conferences and the LiveKit boundary
are added as the features land. Settings are bound from the `Meety` section
(environment variables `Meety__*`) and validated at startup; the server refuses
to start with a message naming each missing or invalid key (never its value).

## Deployment shapes

The same image and the same Compose file serve every shape; environment
variables select it ([deployment.md](deployment.md)):

- local debugging: LiveKit in Docker, the server and Vite on the host;
- local full stack: app and LiveKit in Docker on loopback;
- local or standalone with the bundled Traefik (`COMPOSE_PROFILES=traefik`);
- server behind an existing Traefik (shared Docker network, labels).

Kubernetes is planned. The application is already stateless apart from the key
ring, configured only through environment variables, and exposes probe
endpoints, so the move needs manifests, not code changes. LiveKit on Kubernetes
usually needs host networking for its media ports; that is decided when the
Kubernetes deployment is built.

## Key design choices

- **LiveKit is part of the stack**, configured from the same `.env`. Its whole
  configuration is rendered into `LIVEKIT_CONFIG` by Compose, because LiveKit
  v1.13 ignores a mounted file when that variable is set and rejected the
  `LIVEKIT_KEYS` variable in tests.
- **Bridge networking with a single multiplexed UDP port** (7882) instead of
  host networking: enough for small meetings, keeps Traefik label discovery,
  and avoids exposing a port range.
- **TURN/TLS through Traefik**: `turn.<domain>:443` is a TCP router with SNI;
  Traefik terminates TLS and forwards plain TCP to LiveKit (`external_tls`).
  TURN over UDP 3478 is published directly.
- **Chiseled, non-root runtime image** with read-only root filesystem; the
  container health check calls the server itself (`--probe`), because the image
  has no shell or curl.
