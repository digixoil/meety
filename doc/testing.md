# Testing

## Contents

- [Layers](#layers)
- [Running](#running)
- [Conventions](#conventions)
- [Stack smoke check](#stack-smoke-check)

## Layers

| Layer | Project / tool | Scope | Runs in |
| --- | --- | --- | --- |
| Unit | `src/Meety.UnitTests` (xUnit v3) | settings validation (URL parts, the published development secret), component identity, security headers, display-name rules, invitation keys, room names, token grants; the LiveKit room client against invalid answers (JSON null, null or nameless rooms, negative numbers, a creation answer without the room, error statuses, no connection); room creation (lost answers looked up once and never retried, refusals and server errors, count failures, bounded turns and waiters, cancellation); the creation code under simultaneous wrong attempts; scheduled-meeting links (a fixed test vector, every changed character, non-canonical spellings, other secret or version, planning limits and normalisation, states to the second), the schedule checked inside the creation turn and again after the room count, integration keys (rotation, failure budget, the longest key accepted, the integration a key belongs to), settings ranges (key length and characters, integration ids, origins, limits, room secrets, blank entries ignored), participant handles | `ci/gates.sh dotnet` |
| Integration | `src/Meety.IntegrationTests` (xUnit v3, WebApplicationFactory) | HTTP behavior: health, identity API and cookie, conferences and join, origin/JSON rules, ProblemDetails, SPA fallback, headers, startup failure, log safety, rate limits and the active-meeting cap under simultaneous starts; the bound on conference requests in progress (busy answer without calling LiveKit, also without the cap; health and identity not counted; a flood of slow starts refused at once while lookups and joins of a running meeting are served), the 15 s budget per request (a slow LiveKit answered in time, the turn freed, a slow scheduled first join without a second room), extreme planning dates, body size and bodies without a declared length, JSON null, unexpected defects (500 without details or keys), readiness with credentials and at most one LiveKit call per interval, the real room client unreachable without credentials in the logs; the visitor's address behind one or two trusted proxies (each visitor its own budget, added header entries ignored, untrusted hops stop the chain); scheduled meetings (planning under the code rule, page states, starting within the period, after the end, the end passing while waiting for the turn, simultaneous joins, cap, keys never reaching `s_` rooms, secret replaced, scheduling off) and the integration API (no keys, wrong keys and their limit, shared request rules without same-origin, a removed key; meetings by reference: occurrences, same and other settings, `createBefore`, invalid fields, limits within the integration's, status running and absent, LiveKit down, two integrations isolated, ending by occurrence, unreadable metadata, listing, a racing creation, a rotated room secret, the sweep at the latest end (unreadable rooms after the maximum, other rooms untouched, LiveKit down, one room failing while the others end and ended once LiveKit recovers, a stop after failures in a row, each room read again so a replaced occurrence stays, cancellation); admissions: personal links and credentials with a connection each, the usual token grants, reload replacing its own connection, expiry, binding to the occurrence, forged fragments, the common link of open meetings, full meetings, the per-participant limit, invalid fields, removal of one connection, nothing in the logs; notifications: the three types and their reasons, the signature, one per LiveKit event, retries and refusals, a slow integration that neither delays another nor takes more than its share of slots, nothing for other integrations, unreadable or ordinary rooms and other identities, nothing of LiveKit's payload passed on or logged), the OpenAPI document and reference page (served only with keys and the page setting, the page's script hash in its policy only, privacy settings, a contract snapshot, which is also the published `doc/api/integration-openapi-v1.json`: `MEETY_UPDATE_SNAPSHOTS=1` after an intended change) with a movable clock; LiveKit replaced by in-memory room stores | `ci/gates.sh dotnet` |
| API compatibility | `ApiCompatibilityTests` in the integration project | the integration API's description against the one of the last release: nothing removed, nothing newly required, no answer field that may now be `null`, except for changes that are announced (possible before 1.0.0) | Needs nothing; a copy of the released description is in `src/Meety.IntegrationTests/Released` |
| LiveKit contract | `LiveKitContractTests` in the integration project | room client and tokens against the pinned LiveKit: create, lookup, token acceptance, forged tokens, expiry and non-recreation (also of a scheduled `s_` room, then started again under its name); integration rooms created with their timeouts, limit and metadata, a repeat keeping the first, listing, participants, removal and deletion of what is not there | Testcontainers locally; Woodpecker service container in CI (`MEETY_IT_LIVEKIT_URL`) |
| Frontend unit | `src/Meety.Web/src/**/*.test.ts(x)` (Vitest, Testing Library, jsdom) | routing (also 82-character scheduled links), planning (local times, next day, times the clocks skip or repeat refused, openings, the code), admission links (joining at once with the link's devices, the fragment kept in the address and sent only in the body, the switches preset and a second redemption on Join, brief refusals, a name for the common link, another fragment in the same tab, sound off until turned on, closing or returning on leaving, no rejoin after removal, no copy link), an established meeting kept when a late lookup fails, scheduled-meeting states, one timer to the next boundary, a check on return to a hidden page, a room closed during a scheduled meeting, components, media-control logic; media ownership in the LiveKit session (failed publish, late capture after leaving, stop while reconnecting, screen share rollback), devices chosen before joining, a device that stops by itself, the camera list only while on, camera switching (order, front/back, fallback to the previous camera, late results after leaving), the microphone list only while on and again when a device connects (Chrome's stand-ins left out), microphone switching (current one stopped first and on meanwhile, back to the previous one, off when neither starts, released after leaving) and its chooser, a stop during a start in flight (screen audio, camera), a microphone captured while the camera still waits for permission (ended at once by Leave, by turning it off and by a lost connection), single-use sessions and StrictMode, the camera switch control and the muted note, full view (opens first, controls fade and wake near the bottom edge or the camera switch), a stop or leave during the camera swap (the stand-in, like the SDK, takes the new camera only after the swap), the end of a session (leaving while connecting, late connection, failed connect, first end reason), the pre-join choice locked while joining, late join and start answers, the API client (timeout also while reading the body, cancellation, malformed answers and wrongly typed optional fields), overtime rechecks and nonexistent dates, snapshot identity (no notification for room events that change nothing, only changed participants replaced), participant projection and end reasons, a camera that cannot resume turned off, the own camera paused for the others after 5 s in the background and resumed on return (phones only, no new capture), and its races (return while pausing, hidden again while resuming, turned off, switched, lost or left meanwhile; microphone never paused), the floating view (one window or player, the other participants stacked, back and close buttons, automatic opening through the Media Session action and its removal at the end, same session, never connect or leave, closing returns to the page, a window closed without `pagehide`, late windows after leave or unmount closed, video player answers in any order (late successes and failures around a newer request, refused and late closes, unmount while opening), refused requests, end of the meeting, one set of audio elements and one live region, the floating window's height following joins and leaves (refused without a click), the meeting indicator (the number of people and a short state, no names, no number while not connected, drawing, a frame only on change, sent again while the player is open, zero-rate capture with a fallback, stream stopped on leaving and unmount, unchanged by cameras, shares and focus, a late player closed, a refused close reconciled, StrictMode), the video player's not-ready and setup-failure cases), against a stand-in for the SDK and fake floating windows | `ci/gates.sh web` |
| Telemetry | `TelemetryTests` (integration), `RoomCreationCoordinatorTests` with `MetricsProbe` (unit) | no pipeline without an endpoint, `OTEL_SDK_DISABLED` wins; every flow exported to in-memory exporters yields route-named spans, Meety's metrics (joins, planned meetings) and logs, the request log by route template, the environment in the resource, no spans or request logs for health probes; at Development log levels no log line holds a key or name; LiveKit calls named in traces with their outcome (`LiveKitRoomClientTests`); and no meeting key, token, reference, occurrence, API key, name, cookie, user agent, foreign trace id or baggage; metric tags stay within their fixed values | `ci/gates.sh dotnet` |
| Development stack | `ci/apphost-check.sh` | the AppHost starts LiveKit, server and Vite; a meeting starts and joins, another origin is refused; LiveKit stopped and started (not-ready, then recovered), server restarted; traces reach the dashboard without keys; everything removed after stop; `MEETY_APPHOST_CHECK_BROWSER=1` adds audio and video between two browsers | developer machine |
| Grafana stack | `ci/observability-check.sh` | the Compose observability stack starts under its own project; a meeting through the API; the join trace holds the browser report and LiveKit's `room_started` (correlated); app and LiveKit logs in Loki (IPs masked, no keys, ids or capabilities); app, readiness and LiveKit metrics in Prometheus; Grafana's data sources answer; the Docker API proxy refuses file copies and writes; everything removed | developer machine |
| Stack | `ci/compose-check.sh`, `ci/kubernetes-check.sh`, manual smoke checks | Compose files and presets; the Kubernetes example rendered and validated against the Kubernetes and Traefik schemas, media ports consistent; running stack health | CI (config), developer (running) |
| TURN | `ci/turn-check.sh`, `ci/turn-scope-test.py`, `ci/turn-probe/`, `src/Meety.E2E/tests/turn-relay.spec.ts` | generator: exact peer lists (every IPv4 address but the media address, all IPv6), allowance for private addresses, refused addresses, atomic `.env` changes, discovery against fake STUN servers (written, unchanged, no answer, disagreement, private answer); LiveKit from `compose.yaml`: standard TURN reaches third-party public peers (also after the credentials expire: the control), hardened TURN refuses them and LiveKit's other ports, a stale address after an address change, LAN-only servers in both levels, the Kubernetes example with the printed lines, discovery against LiveKit's STUN, expired credentials, 12 relays per participant; browsers forced onto TURN/UDP and TURN/TLS through Traefik exchange audio and video, standard and hardened | generator in CI; all of it on a developer machine before releases |
| Accessibility | `src/Meety.E2E/tests/accessibility.spec.ts` (axe-core, WCAG 2.2 A/AA) | every screen at 1280x800 and 390x844, also the floating window and the page behind it; keyboard-only flow (S31); the planning form, the planned link and a scheduled meeting not open yet (`scheduled.spec.ts`) | `ci/e2e.sh` |
| End-to-end | `src/Meety.E2E` (Playwright, Chromium with simulated camera and microphone) | real browsers against the running stack: no capture before an explicit action (incl. no device enumeration), audio and video between two and three visitors, device release on off and leave, pre-join switches (one request after entering, off again after rejoining), cameras listed only while on, switching to a simulated second camera (previous camera released, video continues for the others), a camera ending by itself (off with a message, nothing restarted), the muted note, full view (opens first, fills the window at three sizes, controls fade and return, captions keep one height), the floating view in real Chromium under the server's security headers (a Document Picture-in-Picture window with the page's styles and a remote video playing in it, not the own tile, the page's controls act meanwhile, its back and close buttons and the browser's close keep the meeting, a participant joining with video fits without scrolling, alone it shows the Meety symbol centred, leaving from the page closes it, it closes when the page goes back to the start; without the window API the browser's player shows the meeting indicator alone, with sound only and with videos (480x270, never resizing, the same stream through camera and focus changes, no frames while closed and about one a second while open, its status following joins and leaves, no device request, nothing published, stopped on leaving)), the phone toolbar on one row across the width, also with 200% text and on a 320 px phone, a phone-like browser in the background (the other side sees the initials after 5 s, video again on return, no new capture), meeting sounds, creator leaves, the meeting-full refusal, reload resets devices, direct links, ended meetings, scheduled meetings (planned for later and not open yet without any device request, opened early by two people, the integration API's meetings and scheduled links and a wrong key), an integration meeting's state from creation to its end, admission links (a personal link joining at once with camera and microphone, the common link after a name, both seeing and hearing each other; forged and expired links refused; a page opened by a script closing itself on leaving), the API reference page (no policy violation, no other origin, a request sent from it with a typed key, the key not kept) | `ci/e2e.sh` (developer machine; CI integration planned) |
| Deployment check | `deploy/compose/verify.sh` | a running stack from its host: health, DNS, certificates, headers, media address and ports, API flow | after every deployment |
| Deployment check from outside | `deploy/kubernetes/verify.sh <meet> <rtc> [turn]` | any deployment by its public names: DNS, certificates, readiness, headers, signaling, `/twirp` not exposed, API flow up to a token LiveKit accepts, TURN over TLS | after every Kubernetes deployment; also for Compose |
| Manual | real devices and networks ([manual-testing.md](manual-testing.md)) | permission dialogs, mobile browsers, NAT/TURN across networks, restricted networks | before releases |

Simulated media and mocks do not prove that real devices or internet paths
work; releases include the manual checks.

## Running

```sh
ci/gates.sh                                      # everything CI runs
cd src && dotnet test --solution Meety.slnx      # .NET tests
cd src/Meety.Web && npm test                     # frontend tests
ci/e2e.sh                                        # end-to-end (Docker): stack + Playwright container
ci/e2e.sh -g S07                                 # one scenario
ci/turn-check.sh                                 # TURN levels and media over TURN (Docker)
ci/turn-check.sh generator                       # set-turn-scope.sh only (no Docker)
ci/apphost-check.sh                              # development stack (Docker, Aspire)
ci/observability-check.sh                        # Grafana stack (Docker, curl, Python)
```

`ci/e2e.sh` builds the `local-full` stack under the Compose project
`meety-e2e` with a new signing secret and integration key for the run, the API reference page on, short room timeouts (10 s empty, 5 s after the last person
leaves), a 3-person cap and raised rate limits (all browsers share one
address), and after the browser tests stops and starts LiveKit to check that
the app reports not-ready, refuses to start meetings, and recovers. It runs Playwright in `mcr.microsoft.com/playwright` (same version as
`src/Meety.E2E/package.json`; browsers and their system libraries included) on
the host network, and removes the stack afterwards (`MEETY_E2E_KEEP_STACK=1`
keeps it). An init script records every `getUserMedia`, `getDisplayMedia` and
`enumerateDevices` call and every captured track, so tests can assert both that
nothing was requested and that tracks were really stopped. Scenario ids (S03,
S04, ...) in test names refer to the project's test scenario list; the
scenarios that only manual tests cover are described in
[manual-testing.md](manual-testing.md).

`ci/turn-check.sh` runs its relay checks on throwaway Docker networks
(`203.0.113.0/24`, which LiveKit treats as public, and `10.99.0.0/24`) with a
small TURN client (`ci/turn-probe/`) that derives TURN credentials from the
test key pair the way LiveKit does. Its browser part starts the
`local-traefik` stack twice: standard TURN with the gateway of an otherwise
unused `198.51.100.0/24` network as the media address (public to LiveKit), and
hardened TURN on this machine's LAN address (`set-local-ip.sh --print`;
`MEETY_TURNCHECK_ADDRESS` overrides). In both, relays reach LiveKit back
through the published port, as on a server. It needs host port 443 free.
The browser test allows one retry (on Docker Desktop a fresh stack
occasionally fails ICE for both levels alike) and reports it; it is skipped in
`ci/e2e.sh`.

The pictures in `doc/images/` (dark color scheme) come from
`tests/screenshots.spec.ts`, which runs only on request. Alice and Bob each get
their own browser, whose simulated camera shows their avatar from
`doc/images/source/` (how to replace one in its README; without one,
Chromium's test pattern) and Bob's simulated microphone plays a generated speech-like sound so
the speaking ring appears. Pictures and sound are converted at run time
(`tests/fakeCamera.ts`); nothing large is committed.

```sh
MEETY_E2E_DOC_SHOTS=doc-shots ci/e2e.sh screenshots.spec.ts   # writes src/Meety.E2E/doc-shots/*.png
```

The files are written by the container's root user; copy them to
`doc/images/` and remove the folder (for example with
`docker run --rm -v "$PWD/src/Meety.E2E:/w" alpine rm -rf /w/doc-shots`).

The .NET test projects use Microsoft.Testing.Platform (`src/global.json`); a run
in which no test ran fails.

The LiveKit contract tests start `livekit/livekit-server` (same pin as the
Compose stack) with Testcontainers when Docker is available. To use an existing
server instead, set `MEETY_IT_LIVEKIT_URL`, `MEETY_IT_LIVEKIT_API_KEY` and
`MEETY_IT_LIVEKIT_API_SECRET` (it must run with `auto_create: false` and the
short timeouts in `LiveKitServer.cs`). Without Docker and without that variable
the contract tests are skipped locally; in CI (`CI` set) they fail instead.

## Conventions

- Test names: `Method_State_ExpectedBehavior` (for example
  `Validate_ShortSecret_FailsWithoutEchoingTheSecret`).
- Every new behavior gets tests for its failure paths.
- Tests never contain real credentials, names or meeting keys; use obvious
  placeholders (`test-key`, `*.example.test`).
- Timing-dependent tests (room expiry) poll with a deadline instead of fixed
  sleeps and use short, configured timeouts.
- Security-relevant output (logs, error bodies, identity) is checked for the
  absence of secrets.
- End-to-end: a meeting opens in full view, where the controls fade after
  3 s and then ignore clicks. `enterMeeting` leaves the pointer on the
  controls so later clicks work at any speed; a test of the fading moves the
  pointer away itself.

## Stack smoke check

After `docker compose up -d --wait` with any preset, `deploy/compose/verify.sh`
checks the running stack ([deployment.md](deployment.md#verifying-a-deployment)).
The same by hand with the `local-full` preset:

```sh
curl -fsS http://127.0.0.1:8080/health/live
curl -fsS http://127.0.0.1:8080/health/ready          # LiveKit accepts the credentials
curl -fsS http://127.0.0.1:8080/system/component-identity
curl -s -o /dev/null -w '%{http_code}\n' http://127.0.0.1:8080/api/unknown   # 404 problem+json
curl -fsS http://127.0.0.1:7880/                      # LiveKit: OK
```
