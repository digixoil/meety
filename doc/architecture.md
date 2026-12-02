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
| `Meety.Web` | Browser UI: name, start, pre-join, meeting; `livekit-client` behind a small session module (`src/meeting/`) | Browser memory only (no tokens in storage) |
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
| `/api/identity` | `GET` saved name, `PUT` set name, `DELETE` forget name (protected cookie) |
| `/api/conferences` | `POST` create (name required) → 201 with key and invitation URL |
| `/api/conferences/{key}` | `GET` exists → 200, unknown or ended → 404 |
| `/api/conferences/{key}/join` | `POST` (name required) → LiveKit URL, join token, participant id |
| other `/api/*` | ProblemDetails 404, never the client page |
| `/health/live`, `/health/ready` | Liveness (process) and readiness (LiveKit reachable within 3 s) |
| `/system/component-identity` | Version, commit, branch and repository of the running build |

## Server structure

One project organized by feature folder: `Hosting/` (settings, validation,
security headers, container probe, log catalog), `Diagnostics/` (health,
component identity), `Api/` (protections for every `/api` request),
`Identity/` (display-name rules, protected cookie, endpoints),
`Conferences/` (invitation keys, room names, endpoints) and `Media/` (the
LiveKit boundary: room client and token issuer). Settings are bound from the `Meety` section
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

## API rules

- Every `/api` response is `Cache-Control: no-store`.
- State-changing requests (`POST`, `PUT`, `DELETE`, ...) must carry an
  `Origin` equal to `Meety:PublicBaseUrl` (or `Sec-Fetch-Site: same-origin`
  when the browser sends no `Origin`), otherwise 403; request bodies must be
  JSON, otherwise 415. HTML forms on other sites can therefore not act for a
  visitor, on top of the `SameSite=Lax` cookie.
- Errors are ProblemDetails with a stable `type`: `urn:meety:display-name-required`
  (400), `urn:meety:conference-not-found` (404),
  `urn:meety:media-unavailable` (503).
- Non-canonical keys answer 404 without asking LiveKit.

## LiveKit boundary

Meety calls LiveKit's RoomService directly (Twirp, JSON) and signs access
tokens itself (HS256); there is no LiveKit SDK dependency.

- The room for invitation key `K` is named `r_` + base64url(SHA-256(`K`)).
  LiveKit logs, admin views and tokens contain only this hash, never the key
  that grants access.
- Rooms are created with the name only; limits and timeouts come from the
  LiveKit configuration (one authoritative place).
- Admin tokens (server only) grant `roomCreate`, `roomList`, `roomAdmin` for
  60 s. Join tokens grant exactly: `room`, `roomJoin`, `canSubscribe`,
  `canPublish`, `canPublishSources` (camera, microphone, screen share and its
  audio) and `canPublishData: false`, for 5 minutes (LiveKit adds about 60 s
  leeway). They can never create, list, administer, record or configure rooms.
- Each join gets a new random participant id (`sub`); the display name is the
  token `name`.
- LiveKit errors, timeouts (5 s) and unreachability become 503; response
  bodies (which contain TURN credentials) are never logged.

## Web client and media

- The pre-join screen touches no media API. The meeting connects receive-only;
  LiveKit does not enumerate devices on connect (checked in end-to-end tests).
- Microphone and camera: turning on creates and publishes a new track; turning
  off unpublishes and stops it (hardware released). Screen share needs a click
  and the browser picker each time; the browser's own "stop sharing" ends it.
- Leaving, closing the meeting view and page unload disconnect and stop every
  local track. LiveKit's automatic reconnect keeps only tracks that were on;
  after a full disconnect the visitor rejoins from the pre-join screen with a
  new token and everything off.
- Layout: a grid of tiles (camera or avatar per participant, one tile per
  screen share). Clicking a tile focuses it; the other tiles float as
  thumbnails. The rules live in `src/meeting/layout.ts`: a manual pick wins
  while its tile exists, a remote screen share is focused automatically unless
  the user sent it back to the grid, and a vanished tile is never focused.
- Full view: the meeting section covers the window (`position: fixed`, page
  scrolling locked). `src/meeting/gridShape.ts` picks columns and rows that
  give the largest 16:9 tiles for the window's shape; `useAutoHide` fades the
  floating controls after 3 s and wakes them on pointer movement within
  160 px of the bottom edge, on touch, or while they are hovered or focused.
  Esc leaves the focused video first, then full view.
- Blocked autoplay shows a "Turn on sound" button; device errors (denied, not
  found, in use) are explained without leaving the meeting.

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
