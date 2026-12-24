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

The browser talks to two places: the Meety server for everything about names
and admission, and LiveKit for the meeting itself (signaling and media).
LiveKit never sees an invitation key, and the Meety server never sees media.

## Contents

- [Components](#components)
- [Request paths](#request-paths)
- [Starting and joining a meeting](#starting-and-joining-a-meeting)
- [Meeting lifecycle](#meeting-lifecycle)
- [Server structure](#server-structure)
- [Deployment shapes](#deployment-shapes)
- [API rules](#api-rules)
- [LiveKit boundary](#livekit-boundary)
- [Web client and media](#web-client-and-media)
- [Key design choices](#key-design-choices)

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
| `/api/features` | `GET` what the home page must show (`creationCodeRequired`, `schedulingAvailable`) |
| `/api/scheduled-meetings` | `POST` plan (`{"startsAt", "endsAt", "opensAt"?, "creationCode"?}`, same code rule as starting) → 201 with a signed scheduled link; nothing created or stored. 404 without a signing secret |
| `/api/conferences` | `POST` create (name required; `{"creationCode": "..."}` when a code is configured) → 201 with key and invitation URL |
| `/api/conferences/{key}` | `GET` exists → 200, unknown or ended → 404. A scheduled link (82 characters) → 200 with its `schedule` (times, server `now`, state, running) whenever the link is genuine. `?launch=` (from an instant meeting's link): `launch` with the options when the server signed them for this key (Data Protection, purpose bound to the key), otherwise null; `url` is always the plain link |
| `/api/conferences/{key}/join` | `POST` (name required) → LiveKit URL, join token, participant id; 409 when the meeting is full. A scheduled link may start its meeting within its period; outside it 409 `meeting-not-open` or `meeting-ended` with the schedule |
| `/api/admissions/join` | `POST` with an integration admission link's fragment → LiveKit URL, join token, connection identity, name and how to enter (devices, `joinDirectly`, `onLeave`, `returnUrl`). The common link of an open meeting needs the visitor's name. 400 `admission-invalid`, 410 `admission-expired` or `meeting-ended` (another occurrence), 409 when full or `policies-unknown`. Tokens have the same grants as every other join |
| `/integration/v1/scheduled-meetings`, `/integration/v1/meetings`, `/integration/v1/meetings/{id}` | Optional API for other applications, each with its own id and keys ([integration-api.md](integration-api.md)); without an integration every `/integration` path answers ProblemDetails 404. Integration meetings are LiveKit rooms named `i_` + an HMAC of the integration and its reference; their settings travel sealed (Data Protection) in the room's metadata, so Meety stores nothing. While the API is on, a sweep at start and every minute deletes `i_` rooms past their `endsBy` (unreadable ones at creation plus the server's maximum) |
| `/integration/openapi/v1.json`, `/integration/reference/` | `GET` the integration API's OpenAPI 3.1 document (while the API is on) and its reference page (only with `Meety:Integration:ReferencePage`); no key needed. The page's inline start script is allowed by its hash in that answer's policy only |
| other `/api/*` | ProblemDetails 404, never the client page |
| `/health/live`, `/health/ready` | Liveness (process) and readiness (LiveKit's room API accepts Meety's credentials within 3 s; result reused for 5 s) |
| `/system/component-identity` | Version, commit, branch and repository of the running build |
| `/privacy` | Privacy page (client route) |
| `/feedback` | Feedback page: links to GitHub Discussions, issues and private security reports (client route; nothing is sent) |

## Starting and joining a meeting

```mermaid
sequenceDiagram
    autonumber
    actor A as Visitor A
    participant M as Meety server
    participant L as LiveKit
    actor B as Visitor B
    A->>M: PUT /api/identity {displayName}
    M-->>A: protected name cookie
    A->>M: POST /api/conferences [creationCode]
    M->>L: CreateRoom r_hash(key)
    M-->>A: 201 key + invitation link
    A->>M: POST /api/conferences/{key}/join
    M->>L: room exists and has space?
    M-->>A: join token (5 min, this room only)
    A->>L: connect (WSS), then media (UDP/TCP/TURN)
    A-->>B: shares the link (outside Meety)
    B->>M: PUT /api/identity, then POST .../join
    M-->>B: join token
    B->>L: connect, media
```

The invitation key exists only in the link; LiveKit knows the room by the
key's hash. Microphone, camera and screen stay off until a visitor turns them
on inside the meeting.

## Meeting lifecycle

```mermaid
stateDiagram-v2
    [*] --> Waiting: start (POST /api/conferences)
    Waiting --> Active: first visitor joins
    Waiting --> Ended: nobody joined within empty_timeout (300 s)
    Active --> Active: visitors join and leave
    Active --> Emptied: last visitor leaves
    Emptied --> Active: someone rejoins within departure_timeout (60 s)
    Emptied --> Ended: departure_timeout passes
    Active --> Ended: LiveKit restarts
    Ended --> [*]: link answers "not available", never revived
```

The optional test meeting ([configuration.md](configuration.md#test-meeting))
is one exception: its key is configured, its lookup always succeeds, and a
join starts it again when it has ended (within the active-meeting cap).

Scheduled meetings are the other: their link may start the meeting again,
but only from `opensAt` until `endsAt`. The link is an 82-character token:
version 1, a random 16-byte meeting id, and opensAt, startsAt and endsAt as
unsigned 32-bit big-endian Unix seconds, followed by HMAC-SHA256 over
`"meety-scheduled-meeting" 0x00` and those 29 bytes with
`Meety:Scheduling:SigningSecret`, as unpadded canonical base64url (fixed by
a test vector in the unit tests). Its room is `s_` + base64url(SHA-256(meeting
id)), so invitation keys (`r_` rooms) and scheduled links never reach each
other's rooms.

The server and the API work in UTC instants only. The web app converts in
the visitor's time zone (`src/timeZone.ts`): the device's zone, or one the
visitor chose, kept in `localStorage` (`meety.timeZone`, only when it
differs from the device's; Forget me removes it). `src/schedule.ts` turns
local date and times into instants in that zone with `Intl` (any IANA
zone, not only the device's) and refuses wall times the zone skips or
repeats on clock changes, and dates that do not exist (30 February).

The page asks the server again just after each boundary (opening, start,
end), every 5 minutes while a meeting runs past its end (it ends when the
room closes, which no boundary announces), and when a hidden page becomes
visible after a check fell due; never after the end and not in between
(`src/pages/useScheduleRecheck.ts`).

```mermaid
stateDiagram-v2
    [*] --> NotYetOpen: link signed (nothing created)
    NotYetOpen --> Open: opensAt passes (page shows "early" before startsAt)
    Open --> Running: a join starts the room (coordinator, cap)
    Running --> Open: room closes before endsAt
    Running --> Overtime: endsAt passes while running
    Overtime --> Ended: room closes
    Open --> Ended: endsAt passes without a room
    Ended --> [*]: link answers "ended", never started again
```

The end is checked again inside the room creation turn, just before the
room is created: a join that waited past the end creates nothing. LiveKit
tokens and room timeouts are the same as for any meeting; the schedule
never ends a running meeting.

Timeouts and the participant cap (10) are LiveKit settings
(`MEETY_ROOM_EMPTY_TIMEOUT`, `MEETY_ROOM_DEPARTURE_TIMEOUT`,
`MEETY_ROOM_MAX_PARTICIPANTS`).

## Server structure

One project organized by feature folder: `Hosting/` (settings, validation,
security headers, container probe, log catalog), `Diagnostics/` (health,
component identity, the request log, optional OpenTelemetry export and
Meety's metrics and spans; [observability.md](observability.md)),
`Api/` (protections for every `/api` request, rate limits, creation code,
the bound on conference requests in progress),
`Identity/` (display-name rules, protected cookie, endpoints),
`Conferences/` (invitation keys, room names, the test meeting, scheduled
links, launch options, the room creation coordinator, endpoints) and `Media/`
(the LiveKit boundary: room client and token issuer). Endpoints only translate
between HTTP and these parts; room creation for every path goes through the
coordinator.

The browser API (`ConferenceEndpoints`) and the integration API
(`IntegrationEndpoints`) each keep only their routes and access policy
(display name and creation code; integration key). What both offer lives
once: `ConferenceContracts` (request and answer records),
`ConferenceOperations` (start an instant meeting, sign a scheduled one,
invitation URLs), `ParticipantAdmission` (the last step of entering: is there
a place, and the token) and `ConferenceProblems` (every ProblemDetails answer, so
both APIs report a situation the same way). `Api/RequestBody` reads optional
and required JSON bodies and turns unreadable ones into 400 or 413. Settings are
bound from the `Meety` section (environment variables `Meety__*`), validated
once at startup and used from that one copy; the server refuses to start with
a message naming each missing or invalid key (never its value).

## Deployment shapes

The same image and the same Compose file serve every shape; environment
variables select it ([deployment.md](deployment.md)):

- local debugging: LiveKit in Docker, the server and Vite on the host, started
  by hand or by the optional `Meety.AppHost` ([developer-guide.md](developer-guide.md#a-development-stack-aspire));
- local full stack: app and LiveKit in Docker on loopback;
- local or standalone with the bundled Traefik (`COMPOSE_PROFILES=traefik`);
- server behind an existing Traefik (shared Docker network, labels).

Kubernetes: a Kustomize example in `deploy/kubernetes/` runs the same image
and LiveKit with no code changes. The app is stateless apart from the key ring,
which lives on a small volume. LiveKit publishes its media ports on one node
with `hostPort` and receives signaling through the ingress. See
[deployment.md](deployment.md#kubernetes).

## API rules

Every `/api` request passes these steps in order (`/integration` requests the
same, except the same-origin check: they are authenticated by key):

```mermaid
flowchart LR
    R[request] --> F[forwarded headers from trusted proxies only] --> H[security headers] --> P{same origin and JSON?}
    P -- no --> X403[403 / 415]
    P -- yes --> RL{rate limit for this address}
    RL -- exceeded --> X429[429 + Retry-After]
    RL -- ok --> E[endpoint: name, creation code, capacity checks]
```

- Every `/api` response is `Cache-Control: no-store`.
- State-changing requests (`POST`, `PUT`, `DELETE`, ...) must carry an
  `Origin` equal to `Meety:PublicBaseUrl` (or `Sec-Fetch-Site: same-origin`
  when the browser sends no `Origin`), otherwise 403; request bodies must be
  JSON, otherwise 415, and at most 16 KiB, otherwise 413. HTML forms on other
  sites can therefore not act for a visitor, on top of the `SameSite=Lax`
  cookie. These checks protect browsers; they do not authenticate a client.
- Conference requests (start, look up, join, integration status) call LiveKit: at most 64 run at
  the same time across all visitors; beyond that, 503 `server-busy` at once.
  Starts take turns for counting and creating rooms; a start that waits more
  than 10 s for its turn, or finds 16 starts waiting already, gets the same
  answer. Each request has 15 s in all ([budgets](#livekit-boundary)).
- Status questions of other applications have a bound of their own (8 at a
  time, 5 s each): many or slow ones never take a place from a start or join.
- Errors are ProblemDetails with a stable `type` (the web client chooses its
  message by type):

  | Type `urn:meety:…` | Status | When |
  | --- | --- | --- |
  | `display-name-required` | 400 | no (valid) name cookie for an action that needs one |
  | `invalid-display-name` | 400 | a name that cannot be used |
  | `admission-invalid`, `admission-expired`, `meeting-ended`, `policies-unknown` | 400, 410, 410, 409 | an integration admission link that Meety did not seal, has expired, or names an occurrence that no longer runs; a meeting whose settings cannot be read |
  | `wrong-origin` | 403 | state change from another address than `Meety:PublicBaseUrl` |
  | `creation-code-required`, `creation-code-invalid` | 403 | a code is configured and missing or wrong |
  | `conference-not-found` | 404 | unknown or ended meeting |
  | `conference-full` | 409 | the meeting has reached its participant cap |
  | `meeting-not-open`, `meeting-ended` | 409 | a scheduled meeting that may not be started now (with `schedule`) |
  | `invalid-schedule` | 400 | planning times that cannot be signed (with `field`) |
  | `api-key-invalid` | 401 | integration request without a configured key |
  | `rate-limited` | 429 | too many requests from this address (with `Retry-After`) |
  | `capacity-reached` | 503 | the active-meeting cap is reached |
  | `server-busy` | 503 | too many conference requests in progress (with `Retry-After`) |
  | `media-unavailable` | 503 | LiveKit unreachable, failing, slow or answering with something unusable |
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
  bodies (which contain TURN credentials) are never logged. Answers are
  checked before use: a room list must be a JSON object whose rooms all have a
  name and no negative numbers (an omitted list means no rooms, as LiveKit
  sends it), and a creation must answer with the requested room. Anything else
  is a failure, never "no rooms" or "created". Redirects are not followed;
  answers are limited to 4 MiB. A rejected token (401/403) is logged as a
  credentials problem.
- Failures are classified (`LiveKitFailure`): `Refused` (a client error or
  redirect: the call was not carried out), `ServerError` (5xx or 408, for
  example from a proxy in front of LiveKit: it may have been carried out),
  `Unreachable` (no answer) and `InvalidResponse` (an unusable success answer).
- All room creation (new meetings, scheduled meetings and the test meeting)
  goes through one coordinator, so the active-meeting cap applies the same way
  to all. When a creation may have taken effect without an answer saying so
  (every failure except `Refused`), the room is looked up once: found, the
  start succeeds; not found, it fails with 503.
- Budgets: one LiveKit call at most 5 s; a creation turn waited for at most
  10 s, by at most 16 starts (beyond that, `server-busy` at once, so waiting
  starts cannot take the permits that lookups and joins of running meetings
  need); one conference request at most 15 s in all, shorter than the web
  app's 20 s, so the browser always gets an answer. The request's token
  carries that deadline, so each LiveKit call gets only what is left; a
  request out of time answers 503 `media-unavailable`. A creation cut off by
  the deadline may still have happened: an invitation key's room stays empty
  and LiveKit removes it, and a scheduled meeting's next join finds it. One
  creation turn for all starts is kept on purpose: it makes the cap exact. A start is never retried with a new key. A room created
  after its answer was lost is empty, counts against the cap and is removed
  by LiveKit after its empty timeout. The cap is exact for one app instance.

## Web client and media

- Look: brand palette and logo from `doc/branding/` (copies of the web assets in
  `src/Meety.Web/public/branding/`, colors as CSS variables in `styles.css`,
  light or dark with the system theme); the Manrope typeface comes from the
  `@fontsource-variable/manrope` package and is served by Meety itself (no font
  requests to other sites, CSP `font-src 'self'`).

- The pre-join screen touches no media API. Its Microphone and Camera
  switches (off on every visit, kept in memory only) record which devices to
  start; the meeting connects receive-only and then starts the chosen devices
  with one `getUserMedia` call. When both are chosen and the call fails, each
  is tried alone, so one blocked or missing device does not keep the other off.
  LiveKit does not enumerate devices on connect (checked in end-to-end tests).
- Capture lives in `src/meeting/capture.ts`: Meety calls `getUserMedia` itself
  and hands the tracks to LiveKit as provided by the application. For such
  tracks the SDK neither restarts an ended track on another device nor follows
  a changed default device. A track that ends by itself (unplugged, permission
  withdrawn) is unpublished and stopped, with a message; nothing starts that
  the visitor did not choose.
- Camera switching: cameras are listed (`enumerateDevices`) only while the
  camera is on, again on a device change. The switch on the own picture flips
  front/back only where the camera in use reports its side and another camera
  is named for the other side (phones); computers often report a built-in
  camera as front-facing with no back camera, so there it moves to the other
  camera (by device id) or offers a list. The current camera stops first (phones
  open one at a time), then the new track replaces it in the same publication,
  so the others see the change without a new tile. If the new camera fails,
  the previous one is restarted; if that fails too, the camera goes off. The
  own picture is mirrored for the front camera only. A switch is stale once
  the camera is turned off, the session leaves or the connection drops; it
  checks after the capture and after the swap, because the SDK makes the new
  camera the track's own only when `replaceTrack` completes (a stop during the
  swap stops the old camera, so the new one is stopped by the switch), and a
  stale switch never falls back to the previous camera.
- Microphone and camera: turning on creates and publishes a new track; turning
  off unpublishes and stops it (hardware released). Turning on needs a live
  connection and no other device change in progress; turning off is always
  possible, also while reconnecting, and releases the device without waiting
  for the server. Screen share needs a click and the browser picker each time;
  its video and audio are published together or not at all and stop together,
  also when the browser's own "stop sharing" ends it.
- Every captured track belongs to a publication or is stopped: a failed
  publish releases the device, and a device that finishes starting after
  leaving or a lost connection is released, never published.
- A stop always wins: each stop of a source (microphone, camera, screen)
  invalidates a start of it still in flight, so what that start acquires or
  publishes afterwards is released. Stopping a screen share while its audio
  is still being published ends both.
- A session is single-use: `useMeeting` connects it once and leaves on a real
  unmount (on the next task, so React StrictMode's immediate cleanup and
  setup in development does not end the meeting); a left or failed session
  never connects again, and a rejoin gets a new session and token. A
  connection that completes after leaving is closed again. `leave()` never
  rejects (devices are stopped locally when the server cannot be told), and
  the first end reason is kept.
- The pre-join page locks its switches and Change name while joining and
  keeps the choice of the Join click with the session; a join or meeting
  start that answers after its page is gone is dropped.
- The API client (`src/api.ts`) gives up when the whole answer, body included,
  has not arrived within 20 s (reported as "cannot be reached"; nothing is
  retried) and checks the shape of every success answer, optional fields
  included; an answer it cannot use is reported as unexpected, never passed
  on. Reads take an `AbortSignal`: a page cancels a lookup that a newer one
  replaces or that its unmount makes obsolete, and a cancelled read is not
  shown as an error.
- Leaving, closing the meeting view and page unload disconnect and stop every
  local track. LiveKit's automatic reconnect keeps only tracks that were on;
  after a full disconnect the visitor rejoins from the pre-join screen with a
  new token and everything off.
- Layout: a grid of tiles (camera or avatar per participant, one tile per
  screen share). Clicking a tile focuses it; the other tiles float as
  thumbnails. The rules live in `src/meeting/layout.ts`: a manual pick wins
  while its tile exists, a remote screen share is focused automatically unless
  the user sent it back to the grid, and a vanished tile is never focused.
- Full view, the view a meeting opens in: the meeting section covers the
  window (`position: fixed`, page scrolling locked). `src/meeting/gridShape.ts` picks columns and rows that
  give the largest 16:9 tiles for the window's shape; `useAutoHide` fades the
  floating controls after 3 s and wakes them on pointer movement within
  160 px of the bottom edge or 96 px of a wake zone (the camera switch and its
  list, marked `data-wake-zone` and found by position, because faded controls
  ignore the pointer), on touch, or while the controls or a wake zone are
  hovered or focused.
  Esc leaves the focused video first, then full view.
- Steady layout: what comes and goes floats instead of moving the videos.
  Banners (connecting, reconnecting, sound blocked, device errors) float at
  the top in both views; captions have a fixed height that already holds the
  muted badge; the muted note, camera switch and speaking ring are drawn over
  the tiles.
- Meeting sounds: `src/meeting/meetingEvents.ts` turns two snapshots into
  events (own join or reconnect, others joining or leaving, connection lost,
  end), never one event per person already present; `src/meeting/sounds.ts`
  plays them as short tones synthesized with the Web Audio API (no sound
  files), at most once per 400 ms per kind. The audio context is unlocked by
  the Join click (iOS Safari needs a gesture). The same events are announced
  in a polite live region. The on/off choice is kept in `localStorage`
  (`meety.sounds`, only when off).
- Blocked autoplay shows a "Turn on sound" button; device errors (denied, not
  found, in use) are explained without leaving the meeting.
- Floating view (`src/meeting/floating/`): one meeting, more than one way to
  show it. `MeetingView` stays the meeting's only owner (`useMeeting` once);
  the floating view gets its snapshot and session and never connects or
  leaves. Where the browser has Document Picture-in-Picture (Chromium on
  computers), a click opens a window (`documentPictureInPicture.requestWindow`,
  sized for up to three 16:9 tiles at 320 px), copies the page's style sheets
  into it (same origin, same security headers; shown after at most 3 s even if
  a sheet does not load), and renders `FloatingMeeting` into it through a React
  portal: the other participants' tiles stacked at the window's width (never
  the own tiles; 16:9 while they fit, else sharing the window's height down
  to 5rem before the list scrolls; alone: the Meety symbol as inline SVG, since
  the window's document has no base address for images, and "Waiting for
  others"), and two buttons shown on hover or focus
  (back to the meeting, close). When the number of tiles changes, the window's
  height is asked to follow (`resizeBy` at its current width); browsers allow
  that only with recent user activation and otherwise throw, which is caught. The meeting's controls stay in the page, which shows a placeholder
  instead of its tiles, so there is one set of video elements. Elsewhere, if
  the browser offers video Picture-in-Picture and canvas capture, the player
  shows a meeting indicator, not a participant's video: `floating/statusFeed.ts`
  draws a fixed 480×270 canvas made to be read at a glance in a small player
  (`statusPresentation.ts`): the brand symbol with the number of people in
  the meeting (the visitor included) in large type, and below a coloured dot
  with the state in a word or two (in meeting, waiting, connecting,
  reconnecting, open); no number while not connected, no names, no link) and captures it with
  `captureStream(0)`, asking for one frame per status change
  (`requestFrame`; where that is missing, the browser sends a frame when the
  canvas changes). While the player is open the picture is also sent again at
  once, every second and when the player resizes (some players show black
  when no frame follows their opening); nothing runs while it is closed. `FloatingStatusSource` keeps an out-of-sight muted video
  element on that stream while the meeting runs, so a click can open the
  player at once (browsers require the click and a first picture); the stream
  is stopped with the element. Nothing is cloned, decoded or processed from
  remote video, nothing is published, there is no audio track and no device
  is requested. The page cannot set the player window's size or position (the
  system does); its picture's size and shape never change. Closing the player
  is reconciled with the browser: when it refuses to close, the view shows it
  as open again. This replaces an earlier design that cropped a remote video
  into the player (unstable window sizes and stale pictures on phones). Automatic entry: while
  a meeting runs, a Media Session `enterpictureinpicture` handler opens the
  floating view when the browser calls it (Chrome on computers when switching
  tabs or programs during a call; registered in a `try`, removed at the end).
  In all cases audio stays in the page's own audio elements, screen reader
  announcements are made in one place (the floating window while it is open),
  and the pinned SDK treats an element in the floating window or the player as
  visible, also while the page is hidden. Every request has a number: a window
  or player that arrives after a newer request, a close, the end of the meeting
  or the view's unmount is closed, never shown. The video player is one
  player for one element, so its answers are settled by what the browser
  shows, whatever their order: the current request shows a player that shows
  the element as open (also after its own request failed, since an older one
  may have opened it), and an older answer closes the player unless the
  current request still waits for its answer or follows it. A close the
  browser refuses leaves the player shown as open. A window closed by the
  visitor or the browser returns the view to the page; the controller also checks
  `closed`, because a window replaced by another floating window closes
  without a `pagehide` event. No header changes were needed (the
  Permissions-Policy does not restrict `picture-in-picture`).
- Screen wake lock: the meeting view holds a `screen` wake lock only while the
  meeting runs, that is connected or reconnecting (`useWakeLock`); not while
  connecting, and it is released when the meeting ends or the view closes. The browser releases it when the page
  is hidden; the view asks again when the page is visible. A refused or missing
  wake lock changes nothing else.
- Phones in the background: the SDK disables the own camera's picture
  (`enabled = false`) after 5 s hidden, so the others would see black, and for
  tracks the application captured itself it never resumes it. The session
  therefore mutes the camera publication after the same 5 s (the others see
  the initials; for application-provided tracks the SDK's mute neither stops
  nor restarts the camera) and unmutes and re-enables it when the page is
  visible again. Mute and unmute run one at a time (`reconcileCamera`): each
  step decides from the state at that moment (visibility, camera generation,
  ownership, the expected track) and checks it again after the SDK answers, so
  quick returns and departures, a camera switch (the switch reconciles when it
  ends), a stop, a lost camera or leaving cannot leave the camera muted or
  turn a stopped one on again. Only the track the session muted is unmuted;
  nothing is captured anew. When unmuting fails, the camera is turned off with
  a message instead of being shown as on while the others see nothing (not
  retried; turning it on captures afresh).
- Snapshots: the session rebuilds its snapshot on every room event (several a
  second while people talk), but keeps each participant's view and the
  snapshot itself when nothing visible changed, and then notifies nobody; a
  change replaces only the views that changed. Device and connection changes
  are never delayed or batched.
- Code map of the web client: `src/pages/` holds the routes
  (`ConferencePage` is the pre-join workflow; `ConferenceParts` what it shows
  in each state). `src/meeting/` holds the meeting: `session.ts` (the
  `MeetingSession` contract React uses), `livekitSession.ts` (its only
  implementation and the single owner of tracks, generations and connection
  state), `participantProjection.ts` and `endReasons.ts` (pure mappings from
  SDK objects), `capture.ts` (device access), `MeetingView.tsx` (layout,
  focus and full view) with `MeetingControls`, `CameraSwitch` and
  `MeetingEnded`, and `floating/` (the floating view).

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
