# Changelog

All notable changes are recorded here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and versions follow
[Semantic Versioning](https://semver.org/).

## [Unreleased]

## [0.7.0] - 2026-12-27

Choosing the microphone and camera during a meeting, controls made for phones, and
more reliable integration meetings and notifications. The version skips 0.6 so
that Meety and Meety Nexus share their first two numbers again. The integration
API is unchanged; only the description of `endsBy` is more precise.

Upgrading: needs Docker Engine 28.1+ and Docker Compose 2.36+ (until now Engine 24+).
Compare your `.env` with the preset; no setting is new. Known limitations as in 0.5.0, below.

### Added

- Holding the microphone button (on a phone, where the small button on its
  corner is hard to hit) or a right click on it opens the list of microphones;
  the microphone stays on. Only while another microphone exists.
- The list of microphones shows what each one is (Bluetooth, the phone itself,
  speaker, headset); on touch screens its rows are taller, and the list is
  no longer see-through.
- The same for the camera: holding the camera button or a right click on it
  lists every camera (on a phone the front, the back and any other) to choose
  from; the camera stays on.

- Choosing the microphone during a meeting: a small button on the microphone
  button opens the list while the microphone is on and another one exists. A
  device connected during the meeting, such as a Bluetooth headset, is listed
  as soon as the browser reports it; Meety never switches by itself. The
  microphone in use stops first; if the chosen one cannot start, the previous
  one comes back, or else the microphone goes off with a message. Diagnostics
  report `microphone.switch` like `camera.switch`.

### Changed

- Web: the **Leave** button shows a laid-down handset, the usual sign for ending a call.
- Share screen is no longer shown where the browser cannot share a screen
  (Android and iPhone browsers); a share under way can always be stopped.
- **Show all** in the focused view is a grid button, like the camera switch
  below it.

### Fixed

- Web on phones: a notice such as "Sound is off" is one compact line above the controls in the full view, instead of
  covering the own picture and **Show all** at the top.
- The microphone in use had no check mark in the list on Android, where the
  microphone reports an id the list does not have; it is now also found by its
  name.
- Leaving while the browser still asked about the camera (after the joint
  request for microphone and camera failed) kept the microphone running until
  that question was answered. A captured microphone or camera now stops at
  once on Leave, when the connection is lost for good, or when that device is
  turned off, whatever else is still waiting.
- Integration meetings past `endsBy`: a meeting that LiveKit failed to end
  no longer stops the check for the others; it is tried again at the next
  check. Each meeting is read again before it is ended, so a meeting created
  again meanwhile stays. Logs: 1606 a meeting not ended, 1607 a check stopped
  after three failures in a row, 1608 a summary (found, ended, failed, the most
  overdue). The integration guide now says what `endsBy` promises: the meeting
  becomes due to end then and is ended at Meety's next check, about a minute
  later while healthy; until then it runs and admits.
- Notifications: a slow or failing integration endpoint could hold every one
  of the 16 sending slots, also through the pauses between attempts, and keep
  other integrations' notifications waiting. An attempt now holds a slot only
  while it sends, each integration gets at most 4 at a time, and a shutdown
  waits for the deliveries under way to stop.
- Docker Compose: calls could stay at "Connecting" after LiveKit restarted. LiveKit sent media from
  its address in the internal network, whose packets never reach browsers; it now takes media only
  on the edge network's interface.

## [0.5.1] - 2026-12-25

Corrections from the review of 0.5.0: admission links that can always be
used, and two refusals that the integration API described too loosely.

Upgrading: set `MEETY_VERSION=0.5.1` (Kubernetes: `newTag` in the overlay);
also on Docker Hub as `docker.io/russlank/meety:0.5.1`. Nothing else changes in
the configuration. An application that generates its client from the API
description sees `displayName` of an admission as required: the server has
always refused a request without it.

### Changed

- The integration API description marks `displayName` of an admission as
  required and not null, as the endpoint has always answered: a request
  without it was refused with `400`. Generated clients now require it.

### Fixed

- An admission link is never longer than Meety's page reads: a link that would
  be gives `400` naming `returnUrl` instead of a link that cannot be redeemed
  (a long address with characters outside ASCII could reach that length).
- `.` and `..` are refused as meeting references: in a URL they would name the
  list of meetings or its parent.

## [0.5.0] - 2026-12-24

Meetings for other applications: each application has its own meetings, lets
people in one connection at a time, and hears when someone comes or goes.

Upgrading: set `MEETY_VERSION=0.5.0` (Kubernetes: `newTag` in the overlay);
also on Docker Hub as `docker.io/russlank/meety:0.5.0`. Meetings on Meety's own
page and scheduled meetings work as before. An application that uses the
integration API must be changed for it, and configured as an integration
(`MEETY_INTEGRATION_ID`, `MEETY_INTEGRATION_API_KEY`): Meety Nexus from 0.5.0
does that.

**The integration API changes incompatibly.** Applications that use
`/integration/v1/meetings` must be changed; scheduled meetings are unchanged.

### Changed

- Each application is configured as an integration with its own id and keys
  (`MEETY_INTEGRATION_ID`, `MEETY_INTEGRATION_API_KEY`; Kubernetes:
  `Meety__Integrations__0__Id` and `__Keys__0`). Its key reaches only its own
  meetings. `Meety:Integration:ApiKeys` is gone.
- `POST /integration/v1/meetings` creates a meeting under the application's
  own reference, or finds the one running (200; 409 with other settings; 410
  after `createBefore`), with access, timeouts, a connection limit and a
  longest duration. It answers `id`, `occurrence`, `access`, `createdAt` and
  `endsBy` instead of `key`, `url`, `testMeeting`, `schedule` and `launch`,
  and no longer takes `camera`, `microphone`, `joinDirectly` or `closeOnLeave`.
  Integration meetings do not count against the server's meeting cap.

### Added

- `POST /integration/v1/meetings/{id}/admissions` lets one person in as one
  connection: a personal link for Meety's page (sealed in the fragment, at
  most 15 minutes, only for this occurrence), media credentials, or both.
  `DELETE /integration/v1/meetings/{id}/connections/{connection}` disconnects
  one. An open meeting's answer carries a common `link`.
- Meety's page at `/join` enters with such a link: the devices it asks for,
  at once or after the pre-join screen, sound off until turned on, and
  closing the tab or returning to the application on leaving, and 5 seconds
  after the meeting ended (**Close** does it at once). A removed person is
  not offered to rejoin.
- The integration guide starts with five minutes of curl, follows the life
  of a meeting and ends with a checklist; `doc/api/meeting-states.json`
  says what each request answers in each state, checked against the server.
- Signed notifications (`connection.joined`, `connection.left`,
  `meeting.ended`) to an application's address, built from LiveKit's webhooks
  (`MEETY_INTEGRATION_NOTIFICATION_URL`, `_SECRET`, `_KEY_ID`; needs
  `MEETY_LIVEKIT_WEBHOOKS`).
- `GET /integration/v1/meetings` lists the application's running meetings;
  `GET /integration/v1/meetings/{id}` says whether one runs and who is
  connected; `DELETE /integration/v1/meetings/{id}` ends it.
- Settings `MEETY_INTEGRATION_MAX_DURATION_MINUTES` (1440),
  `MEETY_INTEGRATION_MAX_CONNECTIONS` (0),
  `MEETY_INTEGRATION_MAX_CONNECTIONS_PER_PARTICIPANT` (4), and the optional
  `MEETY_INTEGRATION_RETURN_ORIGIN` and `MEETY_INTEGRATION_ROOM_SECRET`.

### Removed

- The status by meeting key (`GET /integration/v1/meetings/{key}`) and
  `POST /integration/v1/meetings/{key}/media-credentials` (credentials are now
  an admission's delivery). Launch links are gone with the instant meetings,
  and so are `launch` in the scheduled meeting's answer and
  `MEETY_INTEGRATION_LAUNCH_MINUTES`.

### Known limitations

- The `linux/arm64` image has not been run on ARM hardware yet; the
  application files are the same as in the tested `linux/amd64` image.
- Admission links (the part after `#`) were tried in Chromium; Firefox,
  Safari and links opened from phone apps or QR scanners are not checked yet.
- After a meeting has ended, Meety's page relies on LiveKit's client not to
  reconnect; a removed connection of a modified client can come back for up
  to about 10 minutes with its refreshed token.
- Notifications are hints: one can be lost or come late, so an application
  reads the status as well.

## [0.4.3] - 2026-12-16

"Try again" no longer forgets what a link asked for.

Upgrading: set `MEETY_VERSION=0.4.3` (Kubernetes: `newTag` in the overlay);
also on Docker Hub as `docker.io/russlank/meety:0.4.3`. No new settings, and
no other file changes. The integration API is unchanged.

### Fixed

- "Try again" on "Meeting not reachable right now" keeps what the link asked for, such as joining at
  once and closing the tab after leaving.

## [0.4.2] - 2026-12-13

A meeting opened by another application can close its tab after leaving.

Upgrading: set `MEETY_VERSION=0.4.2` (Kubernetes: `newTag` in the overlay);
also on Docker Hub as `docker.io/russlank/meety:0.4.2`. No new settings, and
no other file changes. The integration API gains one optional field; nothing
that worked before changes.

### Added

- Integration API: `closeOnLeave` in the optional body of an instant meeting.
  Leaving then closes the meeting's tab; where the browser does not allow
  that, the tab says it can be closed. Signed into the link like the other
  launch options; without it Meety behaves as before. Older callers are
  unaffected, and older Meety servers ignore the field.

## [0.4.1] - 2026-12-13

The screen stays on while a meeting runs.

Upgrading: set `MEETY_VERSION=0.4.1` (Kubernetes: `newTag` in the overlay);
also on Docker Hub as `docker.io/russlank/meety:0.4.1`. No new settings, and
no other file changes. The integration API is unchanged.

### Added

- The screen stays on while a meeting runs: no dimming, screen lock or screen
  saver, most of all on phones (where the browser supports a screen wake lock).
  It is released when the meeting ends.

## [0.4.0] - 2026-12-11

People can take part in a meeting with a client of their own, such as an app,
together with people on Meety's page.

**The integration API has no compatibility promise any more until Meety 1.0.0.**
The promise made in 0.3.2 is on hold. This release only adds to the API:
applications written for 0.3.2 keep working without a change.

Upgrading: set `MEETY_VERSION=0.4.0` (Kubernetes: `newTag` in the overlay);
also on Docker Hub as `docker.io/russlank/meety:0.4.0`. No new settings, and
no other file changes.

### Added

- Integration API: `POST /integration/v1/meetings/{key}/media-credentials` gives
  [what a client of your own needs](doc/integration-api.md#admissions)
  to take part in a running meeting with one of LiveKit's SDKs, without Meety's
  page. No new settings. An [example](doc/api/example-media-client.py) shows it.

### Changed

- The [compatibility promise](doc/integration-api.md#what-may-change) of the
  integration API, made in 0.3.2, is on hold and begins with Meety 1.0.0. Until
  then a release may change the API incompatibly and says so here. This release
  does not: what 0.3.2 offers works as before.

### Known limitations

- The `linux/arm64` image has not been run on ARM hardware yet; the
  application files are the same as in the tested `linux/amd64` image.
- Anyone with a link can join while the meeting exists: no host, waiting room
  or removal of participants. A planned link cannot be withdrawn on its own
  (only all of them, by changing the signing secret); the test meeting's link
  does not expire while it is set.
- Integration API keys give full access to all operations; there are no
  per-application rights. Starting and planning are not deduplicated: a
  repeated instant request may start a second meeting (it ends unused after
  the empty timeout). The status of a meeting does not say how many people are
  in it, and its end shows only after LiveKit's timeouts.
- Media credentials cannot be withdrawn: they let somebody enter one meeting
  under one name for about five minutes. Tested with LiveKit's SDKs for JavaScript and
  Python, not on phones.
- Launch options switch devices on without a click in Meety, after the
  calling application's own choice; the browser still asks for permission.
  Not yet tested on real phones beyond Android Chrome.
- No end-to-end encryption: the media server can read the media it forwards.
- One app instance per deployment: rate limits, the bound on requests in
  progress and the meeting cap are exact only within one instance.
- Readiness proves that LiveKit's room API accepts the credentials, not that
  media or TURN reach visitors; `verify.sh` and real calls check those.
- A meeting whose creation answer was lost and that LiveKit creates later
  stays empty and counts against the meeting cap until LiveKit removes it
  (empty timeout, 5 minutes by default).
- Standard TURN (the default) lets anyone in a meeting relay UDP from the
  server to any public address; hardened TURN needs the server's address
  (renewed by a schedule when it changes) and has no automation on Kubernetes
  ([security.md](doc/security.md#turn)). TURN is verified in isolated tests
  and on one real server, not yet across NAT types, mobile networks, Firefox
  and Safari.
- Floating view: the window with the participants needs Chrome or Edge on a
  computer; elsewhere the browser's video player shows the number of people
  and the state, no videos. The new look is checked in Chromium only, not yet
  on Android Chrome or Safari.
- Not yet checked on real devices: a device that stops by itself and the
  pre-join prompts on Safari and Firefox ([manual-testing.md](doc/manual-testing.md),
  M7, M9). Not yet tested: iOS Safari in the release checklist, and a network
  that blocks UDP.
- Observability ([observability.md](doc/observability.md#limitations)): no
  traces from inside LiveKit (its webhooks, metrics and log are what is
  seen); webhooks are lifecycle events to the second; browser reports are
  samples, best effort, and start only once a participant has joined. The map
  from participant to join trace lives in one instance's memory, so with
  several instances some telemetry is not joined to its trace. In the
  Diagnostic profile a participant can still send made-up reports about their
  own participation (bounded and rate-limited): use it for a limited time.
- The Aspire development stack's LiveKit view (webhooks, metrics) needs Docker
  buildx.

## [0.3.2] - 2026-12-11

Other applications can follow a meeting, and the integration API promises to
stay compatible. Several Meety installations can share one proxy network.

Upgrading: set `MEETY_VERSION=0.3.2` (Kubernetes: `newTag` in the overlay);
also on Docker Hub as `docker.io/russlank/meety:0.3.2`. No new settings. With
Docker Compose also take the new `compose.yaml`: if other stacks share the
proxy's network, the old one can connect the app to their LiveKit. An
existing `MEETY_LIVEKIT_WEBHOOK_URLS` with `http://app:8080` keeps working; in
such a network change it to `http://${COMPOSE_PROJECT_NAME}-app:8080`.

### Added

- Integration API: `GET /integration/v1/meetings/{key}` says
  [whether a meeting is running](doc/integration-api.md#meeting-status).
- The integration API has a [compatibility promise](doc/integration-api.md#what-may-change):
  what may change within `/integration/v1`, and how long an old version stays.
- The description of the integration API names the problem types of every answer,
  and the guide shows [how the API is used](doc/integration-api.md#the-life-of-a-meeting).

### Fixed

- Compose: with several stacks in the proxy's network, for example two Meety
  installations, the app could reach the LiveKit of another stack. The
  containers now call each other by names that begin with the project's name.

### Known limitations

- The `linux/arm64` image has not been run on ARM hardware yet; the
  application files are the same as in the tested `linux/amd64` image.
- Anyone with a link can join while the meeting exists: no host, waiting room
  or removal of participants. A planned link cannot be withdrawn on its own
  (only all of them, by changing the signing secret); the test meeting's link
  does not expire while it is set.
- Integration API keys give full access to all operations; there are no
  per-application rights. Starting and planning are not deduplicated: a
  repeated instant request may start a second meeting (it ends unused after
  the empty timeout). The status of a meeting does not say how many people are
  in it, and its end shows only after LiveKit's timeouts.
- Launch options switch devices on without a click in Meety, after the
  calling application's own choice; the browser still asks for permission.
  Not yet tested on real phones beyond Android Chrome.
- No end-to-end encryption: the media server can read the media it forwards.
- One app instance per deployment: rate limits, the bound on requests in
  progress and the meeting cap are exact only within one instance.
- Readiness proves that LiveKit's room API accepts the credentials, not that
  media or TURN reach visitors; `verify.sh` and real calls check those.
- A meeting whose creation answer was lost and that LiveKit creates later
  stays empty and counts against the meeting cap until LiveKit removes it
  (empty timeout, 5 minutes by default).
- Standard TURN (the default) lets anyone in a meeting relay UDP from the
  server to any public address; hardened TURN needs the server's address
  (renewed by a schedule when it changes) and has no automation on Kubernetes
  ([security.md](doc/security.md#turn)). TURN is verified in isolated tests
  and on one real server, not yet across NAT types, mobile networks, Firefox
  and Safari.
- Floating view: the window with the participants needs Chrome or Edge on a
  computer; elsewhere the browser's video player shows the number of people
  and the state, no videos. The new look is checked in Chromium only, not yet
  on Android Chrome or Safari.
- Not yet checked on real devices: a device that stops by itself and the
  pre-join prompts on Safari and Firefox ([manual-testing.md](doc/manual-testing.md),
  M7, M9). Not yet tested: iOS Safari in the release checklist, and a network
  that blocks UDP.
- Observability ([observability.md](doc/observability.md#limitations)): no
  traces from inside LiveKit (its webhooks, metrics and log are what is
  seen); webhooks are lifecycle events to the second; browser reports are
  samples, best effort, and start only once a participant has joined. The map
  from participant to join trace lives in one instance's memory, so with
  several instances some telemetry is not joined to its trace. In the
  Diagnostic profile a participant can still send made-up reports about their
  own participation (bounded and rate-limited): use it for a limited time.
- The Aspire development stack's LiveKit view (webhooks, metrics) needs Docker
  buildx.

## [0.3.1] - 2026-12-09

Release images for 64-bit ARM.

Upgrading: set `MEETY_VERSION=0.3.1` (Kubernetes: `newTag` in the overlay);
also on Docker Hub as `docker.io/russlank/meety:0.3.1`. No new settings and
no change for x86-64 hosts: Docker picks the image for the host's platform.

### Added

- Release images for 64-bit ARM (`linux/arm64`) next to `linux/amd64`, under
  the same tags; Docker picks the one for the host. The ARM image contains
  the same application files as the tested x86-64 image, on .NET's ARM base
  image, but has not been run on ARM hardware yet: reports are welcome.
  Development and branch images stay `linux/amd64` only.

### Known limitations

- The `linux/arm64` image has not been run on ARM hardware yet; the
  application files are the same as in the tested `linux/amd64` image.
- Anyone with a link can join while the meeting exists: no host, waiting room
  or removal of participants. A planned link cannot be withdrawn on its own
  (only all of them, by changing the signing secret); the test meeting's link
  does not expire while it is set.
- Integration API keys give full access to both operations; there are no
  per-application rights. Requests are not deduplicated: a repeated instant
  request may start a second meeting (it ends unused after the empty
  timeout).
- Launch options switch devices on without a click in Meety, after the
  calling application's own choice; the browser still asks for permission.
  Not yet tested on real phones beyond Android Chrome.
- No end-to-end encryption: the media server can read the media it forwards.
- One app instance per deployment: rate limits, the bound on requests in
  progress and the meeting cap are exact only within one instance.
- Readiness proves that LiveKit's room API accepts the credentials, not that
  media or TURN reach visitors; `verify.sh` and real calls check those.
- A meeting whose creation answer was lost and that LiveKit creates later
  stays empty and counts against the meeting cap until LiveKit removes it
  (empty timeout, 5 minutes by default).
- Standard TURN (the default) lets anyone in a meeting relay UDP from the
  server to any public address; hardened TURN needs the server's address
  (renewed by a schedule when it changes) and has no automation on Kubernetes
  ([security.md](doc/security.md#turn)). TURN is verified in isolated tests
  and on one real server, not yet across NAT types, mobile networks, Firefox
  and Safari.
- Floating view: the window with the participants needs Chrome or Edge on a
  computer; elsewhere the browser's video player shows the number of people
  and the state, no videos. The new look is checked in Chromium only, not yet
  on Android Chrome or Safari.
- Not yet checked on real devices: a device that stops by itself and the
  pre-join prompts on Safari and Firefox ([manual-testing.md](doc/manual-testing.md),
  M7, M9). Not yet tested: iOS Safari in the release checklist, and a network
  that blocks UDP.
- Observability ([observability.md](doc/observability.md#limitations)): no
  traces from inside LiveKit (its webhooks, metrics and log are what is
  seen); webhooks are lifecycle events to the second; browser reports are
  samples, best effort, and start only once a participant has joined. The map
  from participant to join trace lives in one instance's memory, so with
  several instances some telemetry is not joined to its trace. In the
  Diagnostic profile a participant can still send made-up reports about their
  own participation (bounded and rate-limited): use it for a limited time.
- The Aspire development stack's LiveKit view (webhooks, metrics) needs Docker
  buildx.

## [0.3.0] - 2026-12-09

Optional observability for operators and developers: OpenTelemetry export,
a request log with an outcome per request, a Diagnostic profile with reports
from the browsers in a meeting and LiveKit's webhooks, a Grafana stack for
Docker Compose, and a development stack with one command (Aspire).

Upgrading: set `MEETY_VERSION=0.3.0` (Kubernetes: `newTag` in the overlay);
also on Docker Hub as `docker.io/russlank/meety:0.3.0`. Nothing changes until
you opt in: every new setting is off by default (`MEETY_OTLP_ENDPOINT`,
`MEETY_OBSERVABILITY_PROFILE`, `MEETY_LIVEKIT_WEBHOOKS`,
`MEETY_LIVEKIT_WEBHOOK_URLS`, `MEETY_LIVEKIT_PROMETHEUS_PORT`). Log changes
that may affect alerts and filters are listed under Changed. The Grafana
stack is an extra overlay (`compose.observability.yaml`); existing Compose
files keep working without it.

### Added

- Observability ([observability.md](doc/observability.md)): optional
  OpenTelemetry export of logs, traces and metrics (set `MEETY_OTLP_ENDPOINT`
  in Compose or `OTEL_EXPORTER_OTLP_ENDPOINT`; nothing is sent without it).
  One log line per API request by route template, status, duration and trace
  id (event 1005). Traces named by route, with room creation and LiveKit calls
  (`meety.livekit.CreateRoom`, `ListRooms`) inside; health probes left out.
  Metrics for room creation, LiveKit calls, joins by meeting kind, planned
  meetings and the bound on conference requests. Telemetry carries no meeting
  keys, links, tokens, names or user agents, and ignores incoming trace
  headers.
- Development-time observability ([observability.md](doc/observability.md#profiles)):
  an observability profile (`Meety:Observability:Profile`, `Standard` by
  default). `Diagnostic` logs the server's decisions at Debug, takes reports
  from the browsers in a meeting (connecting, reconnections, why the meeting
  ended there, devices, connection quality, media round trip and loss, page
  errors; fixed words and numbers only), and records each participant's
  browser reports and LiveKit events in the trace of their join. Optional
  LiveKit webhooks (`Meety:Observability:LiveKitWebhooks`): participants
  arriving and leaving with LiveKit's reason, tracks, rooms opened and closed
  by LiveKit's timeouts. Every request ends with an outcome
  (`conference_full`, `rate_limited`, `cancelled`, ...) on its span, its log
  line and a metric; the wait for a creation turn is a span, readiness changes
  are logged once. The development stack runs the server with the Diagnostic
  profile and, with Docker buildx, wires LiveKit's webhooks and forwards its
  Prometheus metrics to the dashboard through an OpenTelemetry Collector.
- A Grafana observability stack for Docker Compose, without Aspire
  ([observability.md](doc/observability.md#grafana-stack-docker-compose)):
  the overlay `compose.observability.yaml` and the preset
  `local-observability` run Grafana with Loki, Tempo, Prometheus and Alloy
  next to the app and LiveKit, with a Meety dashboard, linked logs, traces and
  metrics, LiveKit's logs and metrics, and a readiness probe. New optional
  stack settings: `MEETY_OBSERVABILITY_PROFILE`, `MEETY_LIVEKIT_WEBHOOKS`,
  `MEETY_LIVEKIT_WEBHOOK_URLS`, `MEETY_LIVEKIT_PROMETHEUS_PORT` (all off by
  default). Alloy reads container logs through a Docker API proxy that allows
  only the reads it needs (never the socket itself) and masks IP addresses in
  LiveKit's and Traefik's logs; `ci/observability-check.sh` checks the stack
  end to end.
- Diagnostics you can trust: a browser report needs the capability its join
  answer gave (`diagnostics`, `null` in Standard), so reports describe only
  participations the server issued; media statistics are taken per path
  (sending and receiving connections apart) with loss per stream; report
  delivery keeps lifecycle events over routine samples, retries within a
  bound and stops when refused. LiveKit webhooks need an expiry, retries are
  recorded once, events are placed at LiveKit's time and an unknown duration
  stays unknown. Traefik does not route LiveKit's webhook path.
- A development stack with one command (`dotnet run --project src/Meety.AppHost`,
  Aspire): LiveKit, server and web client with matching settings, a dashboard,
  profiles for the integration API and for limits, launch configurations for
  VS Code ([developer guide](doc/developer-guide.md#a-development-stack-aspire)).
  The AppHost checks the Node.js version first, and the dashboard's server
  link opens a page that exists (the API reference, or the server's version).
- A developer guide (`doc/developer-guide.md`): tools for Windows, WSL 2,
  Linux and macOS, every way to run, debugging, running each kind of test,
  troubleshooting. Longer documents start with a contents list, and
  `doc/README.md` lists every document by reader.

### Changed

- ASP.NET Core's own request logs, which print raw paths and with them
  invitation keys, stay below Warning in every environment; the new request
  log replaces them.
- Upgrade notes ([in production](doc/observability.md#in-production)): the
  request log line (1005) ends in an outcome (`answered 401
  api_key_invalid`): filter on its fields, not its text. Failed health
  probes no longer log an error each; readiness changes are logged once
  (1404 lost, 1405 back): move alerts there or to `/health/ready`. Each
  request refused by a rate limit logs one Information line (1105). Keep the
  observability profile at `Standard` and LiveKit's webhook path off the
  public route.
- `ci/gates.sh` checks that every LiveKit image pin names the same version.
- The Vite dev server also forwards `/integration`, so the integration API and
  its reference page work on `http://127.0.0.1:5173` in development.

### Known limitations

- Anyone with a link can join while the meeting exists: no host, waiting room
  or removal of participants. A planned link cannot be withdrawn on its own
  (only all of them, by changing the signing secret); the test meeting's link
  does not expire while it is set.
- Integration API keys give full access to both operations; there are no
  per-application rights. Requests are not deduplicated: a repeated instant
  request may start a second meeting (it ends unused after the empty
  timeout).
- Launch options switch devices on without a click in Meety, after the
  calling application's own choice; the browser still asks for permission.
  Not yet tested on real phones beyond Android Chrome.
- No end-to-end encryption: the media server can read the media it forwards.
- One app instance per deployment: rate limits, the bound on requests in
  progress and the meeting cap are exact only within one instance.
- Readiness proves that LiveKit's room API accepts the credentials, not that
  media or TURN reach visitors; `verify.sh` and real calls check those.
- A meeting whose creation answer was lost and that LiveKit creates later
  stays empty and counts against the meeting cap until LiveKit removes it
  (empty timeout, 5 minutes by default).
- Standard TURN (the default) lets anyone in a meeting relay UDP from the
  server to any public address; hardened TURN needs the server's address
  (renewed by a schedule when it changes) and has no automation on Kubernetes
  ([security.md](doc/security.md#turn)). TURN is verified in isolated tests
  and on one real server, not yet across NAT types, mobile networks, Firefox
  and Safari.
- Floating view: the window with the participants needs Chrome or Edge on a
  computer; elsewhere the browser's video player shows the number of people
  and the state, no videos. The new look is checked in Chromium only, not yet
  on Android Chrome or Safari.
- Not yet checked on real devices: a device that stops by itself and the
  pre-join prompts on Safari and Firefox ([manual-testing.md](doc/manual-testing.md),
  M7, M9). Not yet tested: iOS Safari in the release checklist, and a network
  that blocks UDP.
- Observability ([observability.md](doc/observability.md#limitations)): no
  traces from inside LiveKit (its webhooks, metrics and log are what is
  seen); webhooks are lifecycle events to the second; browser reports are
  samples, best effort, and start only once a participant has joined. The map
  from participant to join trace lives in one instance's memory, so with
  several instances some telemetry is not joined to its trace. In the
  Diagnostic profile a participant can still send made-up reports about their
  own participation (bounded and rate-limited): use it for a limited time.
- The Aspire development stack's LiveKit view (webhooks, metrics) needs Docker
  buildx.

## [0.2.1] - 2026-12-08

Fixes from a source code review, bounded waits for the media server, and a
phone floating view that shows the number of people first.

Upgrading: set `MEETY_VERSION=0.2.1` (Kubernetes: `newTag` in the overlay);
also on Docker Hub as `docker.io/russlank/meety:0.2.1`. No new settings.
Kubernetes overlays copied from the example: rename the `images:` entry to
`docker.io/russlank/meety` (see Changed), or the tag set there no longer
applies. Test servers running `dev` or branch images set `MEETY_IMAGE` to the
build registry.

### Fixed

- Planning a meeting with times near the ends of the calendar (for example
  year 1) answers 400 naming the field instead of failing with 500.
- A LiveKit server error (5xx or 408) answering a room creation is treated
  like a lost answer: the room is looked up once, so a meeting that was
  created anyway is not reported as failed.
- The web app's 20 s request limit also covers reading the answer, so an
  answer that stalls after its headers no longer waits forever.
- A scheduled meeting running past its end is checked again every 5 minutes
  and on return to the page, so its page no longer offers joining after the
  room has closed.
- Dates that do not exist (30 February) are refused when planning instead of
  moving to the next month.
- A camera paused in the background that cannot resume is turned off with a
  message, instead of showing as on while the others see nothing.
- The Cyrillic-extended part of the page font is a file again instead of
  inlined data, which the Content-Security-Policy blocked (a console error;
  those characters fell back to another font).
- The video player's floating view now matches the browser whatever order
  its answers arrive in. A late answer to an earlier request no longer closes
  the player opened by a newer one. A late player is closed after a newer
  request failed. A player that stayed open (an older request opened it, or
  the browser refused to close it) is shown as open.
- Answers with a wrongly typed optional field or an empty join credential are
  reported as unexpected.

### Changed

- A conference request has 15 s in all for its LiveKit calls and its wait for
  a creation turn, and answers 503 `media-unavailable` when that runs out,
  before the web app's 20 s limit. At most 16 starts wait for a creation turn;
  more are refused as busy at once, so slow creations leave room for lookups
  and joins of running meetings.
- Room events that change nothing visible (for example repeated speaker
  updates) no longer re-render the meeting; a change re-renders only what
  changed.
- Compose and the Kubernetes example pull releases from Docker Hub by
  default (`MEETY_IMAGE`, the base Deployment and the overlay's `images:`
  name are `docker.io/russlank/meety`). Upgrading an existing Kubernetes
  overlay: rename its `images:` entry from the old image name to
  `docker.io/russlank/meety`, or the tag set there no longer applies. Test
  servers running `dev` or branch images set `MEETY_IMAGE` to the build
  registry.
- Obsolete lookups (identity, features, a meeting) are cancelled instead of
  left running.
- The phone floating view (the browser's video player) leads with the number
  of people in the meeting, in large type beside the Meety symbol, with the
  state in a word or two below (Waiting, In meeting, Reconnecting…). The
  sentences, the name and the stripe are gone.
- Code organization: the browser and integration APIs share their contracts,
  operations and error answers from one place each; the meeting view's
  controls, camera switch and end screen, the conference page's states and
  schedule rechecks, and the session's participant projection and end
  reasons are separate modules. Helpers are named for what they mean
  (for example `releaseTracks`, `endSession`, `NullIfBlank`).

### Documentation

- Security: what an integration's launch options trust (the integrated
  application asks the person, not Meety; earlier browser permissions mean no
  prompt; forwarded links), and why a read-only Docker socket mount is still
  privileged.
- Documentation index: where to start for common changes.
- Development guide: naming and comment conventions with the shared
  vocabulary, and the log event id ranges as they are.
- Architecture: the shared API modules, the LiveKit failure classes, request
  cancellation, schedule rechecks and a code map of the web client.
- Kubernetes example: the new secrets (signing secret, integration API keys)
  in the file list, the install steps and the settings table; a restart is
  needed after changing a secret when a secrets tool replaces the generators;
  how to see in LiveKit's log that hardened TURN is in use. The 0.2.0
  upgrade note names the Kubernetes variables.
- The deployment guides name Docker Hub (`docker.io/russlank/meety`) as the
  place to pull releases from; `dev` and branch images stay in the project's
  build registry.

### Known limitations

- Anyone with a link can join while the meeting exists: no host, waiting room
  or removal of participants. A planned link cannot be withdrawn on its own
  (only all of them, by changing the signing secret); the test meeting's link
  does not expire while it is set.
- Integration API keys give full access to both operations; there are no
  per-application rights. Requests are not deduplicated: a repeated instant
  request may start a second meeting (it ends unused after the empty
  timeout).
- Launch options switch devices on without a click in Meety, after the
  calling application's own choice; the browser still asks for permission.
  Not yet tested on real phones beyond Android Chrome.
- No end-to-end encryption: the media server can read the media it forwards.
- One app instance per deployment: rate limits, the bound on requests in
  progress and the meeting cap are exact only within one instance.
- Readiness proves that LiveKit's room API accepts the credentials, not that
  media or TURN reach visitors; `verify.sh` and real calls check those.
- A meeting whose creation answer was lost and that LiveKit creates later
  stays empty and counts against the meeting cap until LiveKit removes it
  (empty timeout, 5 minutes by default).
- Standard TURN (the default) lets anyone in a meeting relay UDP from the
  server to any public address; hardened TURN needs the server's address
  (renewed by a schedule when it changes) and has no automation on Kubernetes
  ([security.md](doc/security.md#turn)). TURN is verified in isolated tests
  and on one real server, not yet across NAT types, mobile networks, Firefox
  and Safari.
- Floating view: the window with the participants needs Chrome or Edge on a
  computer; elsewhere the browser's video player shows the number of people
  and the state, no videos. The new look is checked in Chromium only, not yet
  on Android Chrome or Safari.
- Not yet checked on real devices: a device that stops by itself and the
  pre-join prompts on Safari and Firefox ([manual-testing.md](doc/manual-testing.md),
  M7, M9). Not yet tested: iOS Safari in the release checklist, and a network
  that blocks UDP.

## [0.2.0] - 2026-12-07

Planned meetings with one signed link, and an optional integration API for
other applications (a booking system, a calling app).

Upgrading: set `MEETY_VERSION=0.2.0` (Kubernetes: `newTag` in the overlay);
also on Docker Hub as `docker.io/russlank/meety:0.2.0`. No new required
settings: everything new is off until you set it, and an upgrade without
new settings behaves as 0.1.7. To use the new features, take the new
`deploy/compose/compose.yaml` (it passes the new settings to the app) and
set in `.env`:

- `MEETY_SCHEDULING_SIGNING_SECRET` for **Plan for later** and scheduled
  links ([configuration.md](doc/configuration.md#scheduled-meetings)).
  Changing the secret makes every planned link invalid.
- `MEETY_INTEGRATION_API_KEY` (32–512 visible ASCII characters, for example
  `openssl rand -base64 32`) for the integration API; optionally
  `MEETY_INTEGRATION_REFERENCE_PAGE=true` and
  `MEETY_INTEGRATION_LAUNCH_MINUTES`. Consider limiting `/integration` to
  the calling servers' addresses at your proxy.

Kubernetes: `Meety__Scheduling__SigningSecret` and
`Meety__Integration__ApiKeys__0` in the overlay's `secrets.properties`,
`Meety__Integration__ReferencePage` and `Meety__Integration__LaunchMinutes`
in its `config.properties` (see the example overlay).

### Added

- **Plan for later** on the start page: choose a date, times and when the
  meeting can be opened (at the start, 15 minutes early, 1 hour early, any
  time before) and get one link to copy or share. Nothing is stored. The
  link starts the meeting when someone joins in the planned period, keeps
  working while the meeting runs, and says when it can be opened or that it
  has ended. Planning follows the creation code rule of starting. Times that
  a clock change skips or repeats are refused.
- Planned times use the visitor's time zone: the device's by default, or
  another one chosen with **Change** (kept in the browser only; **Forget
  me** removes it). Planning in another zone, and links opened in any zone,
  need no mental conversion. The API stays in UTC.
- Optional integration API for other applications (`/integration/v1`, keys
  in `MEETY_INTEGRATION_API_KEY`): get a scheduled meeting's link, or start
  an ordinary meeting now (for example after an answered call). Keys must be
  32 to 512 visible ASCII characters without spaces; the server refuses to
  start with others. See [integration-api.md](doc/integration-api.md).
- Instant meetings from the integration API can open with camera and
  microphone on and join without the pre-join screen
  (`{"camera":true,"microphone":true,"joinDirectly":true}`). The options are
  signed into the link for that meeting only, apply to its first opening
  and expire after `MEETY_INTEGRATION_LAUNCH_MINUTES` (default 15). After
  such a join a notice says which devices are on.
- The integration API is described by an OpenAPI 3.1 document at
  `/integration/openapi/v1.json`, also kept in the repository
  ([doc/api/integration-openapi-v1.json](doc/api/integration-openapi-v1.json),
  checked against the server by the tests). An optional reference page at
  `/integration/reference` (`MEETY_INTEGRATION_REFERENCE_PAGE=true`) shows
  it and lets developers try requests with a key. Both show the server's
  version and commit.
- A **Feedback** link at the bottom of every page opens a short page (in a new
  tab, so a meeting keeps running) with links to ask questions, share ideas,
  report bugs and report security problems privately on GitHub. Problems with
  a particular server go to whoever runs it. Only links: Meety sends nothing.
- GitHub issue forms for bug reports, feature requests and deployment
  problems; questions and ideas go to GitHub Discussions. CONTRIBUTING and
  SECURITY explain where to go, including private vulnerability reports.
- Funding links: GitHub Sponsors and Buy Me a Coffee (README badges and the
  repository's Sponsor button), and a badge for the latest GitHub release.

### Known limitations

- Anyone with a link can join while the meeting exists: no host, waiting room
  or removal of participants. A planned link cannot be withdrawn on its own
  (only all of them, by changing the signing secret); the test meeting's link
  does not expire while it is set.
- Integration API keys give full access to both operations; there are no
  per-application rights. Requests are not deduplicated: a repeated instant
  request may start a second meeting (it ends unused after the empty
  timeout).
- Launch options switch devices on without a click in Meety, after the
  calling application's own choice; the browser still asks for permission.
  Not yet tested on real phones beyond Android Chrome.
- No end-to-end encryption: the media server can read the media it forwards.
- One app instance per deployment: rate limits, the bound on requests in
  progress and the meeting cap are exact only within one instance.
- Readiness proves that LiveKit's room API accepts the credentials, not that
  media or TURN reach visitors; `verify.sh` and real calls check those.
- A meeting whose creation answer was lost and that LiveKit creates later
  stays empty and counts against the meeting cap until LiveKit removes it
  (empty timeout, 5 minutes by default).
- Standard TURN (the default) lets anyone in a meeting relay UDP from the
  server to any public address; hardened TURN needs the server's address
  (renewed by a schedule when it changes) and has no automation on Kubernetes
  ([security.md](doc/security.md#turn)). TURN is verified in isolated tests
  and on one real server, not yet across NAT types, mobile networks, Firefox
  and Safari.
- Floating view: the window with the participants needs Chrome or Edge on a
  computer; elsewhere the browser's video player shows only the Meety sign.
  Not yet tested on iOS Safari.
- Not yet checked on real devices: a device that stops by itself and the
  pre-join prompts on Safari and Firefox ([manual-testing.md](doc/manual-testing.md),
  M7, M9). Not yet tested: iOS Safari in the release checklist, and a network
  that blocks UDP.

## [0.1.7] - 2026-12-07

TURN security documented, with optional hardened TURN; a clean stop on
refused settings; a narrower network policy in the Kubernetes example.

Upgrading: set `MEETY_VERSION=0.1.7` (Kubernetes: `newTag` in the overlay);
also on Docker Hub as `docker.io/russlank/meety:0.1.7`. No new required
settings, and TURN behaves as before: the image does not change LiveKit's
configuration. Choose the TURN level once (standard, hardened or off,
[deployment.md](doc/deployment.md#turn-security)); copy the new
`set-turn-scope.sh` and `verify.sh` from `deploy/compose/` for hardened TURN
and its check. Kubernetes overlays must set the ingress controller's namespace
in the new `meety` network policy patch (see Changed).

### Security

- TURN security is documented and can be hardened. LiveKit's embedded TURN
  (standard, still the default) lets anyone in a meeting relay UDP from the
  server to any public address, also after the meeting
  ([security.md](doc/security.md#turn)). New optional hardened TURN relays
  only to LiveKit's media ports at the server's address:
  `deploy/compose/set-turn-scope.sh <address>` or `--discover` (a changing
  address: `--discover --apply` on a schedule) sets the media address and the
  TURN peer lists together; `--print` gives the lines for Kubernetes. No
  change for existing installations: without the script TURN behaves as
  before. Upgrading the Meety image does not change TURN; the level lives in
  LiveKit's configuration ([deployment.md](doc/deployment.md#turn-security)).
- `verify.sh` (Compose) reports the TURN level LiveKit runs with, and fails
  when hardened TURN does not match the advertised address.
- `ci/turn-check.sh` tests both levels in isolated networks (standard as the
  control that shows the exposure, a stale address, LAN-only servers,
  discovery) and audio and video over TURN/UDP and TURN/TLS in real browsers;
  its generator tests run in CI.

### Changed

- Kubernetes example: the app's port 8080 now accepts connections only from
  the ingress controller's namespace (any other pod could claim a client
  address). Existing overlays must set that namespace in the new `meety`
  network policy patch, as for the `livekit` policy; `ci/kubernetes-check.sh`
  fails on a left-over placeholder.
- `verify.sh` (Kubernetes) notes when the host names resolve to different
  addresses.
- CI publishes `fix/*` branches as `fix-<name>` images (project registry
  only), like `feature/*` branches.

### Fixed

- Refused settings now stop the server with exit code 2 and one log line
  naming the settings (event 1002), instead of an unhandled exception that
  crashed the runtime (exit code 139 in the container).

### Known limitations

- Anyone with a link can join while the meeting exists: no host, waiting room
  or removal of participants. The test meeting's link does not expire while
  it is set.
- No end-to-end encryption: the media server can read the media it forwards.
- One app instance per deployment: rate limits, the bound on requests in
  progress and the meeting cap are exact only within one instance.
- Readiness proves that LiveKit's room API accepts the credentials, not that
  media or TURN reach visitors; `verify.sh` and real calls check those.
- A meeting whose creation answer was lost and that LiveKit creates later
  stays empty and counts against the meeting cap until LiveKit removes it
  (empty timeout, 5 minutes by default).
- Standard TURN (the default) lets anyone in a meeting relay UDP from the
  server to any public address; hardened TURN needs the server's address
  (renewed by a schedule when it changes) and has no automation on Kubernetes
  ([security.md](doc/security.md#turn)). TURN is verified in isolated tests
  and on one real server, not yet across NAT types, mobile networks, Firefox
  and Safari.
- Floating view: the window with the participants needs Chrome or Edge on a
  computer; elsewhere the browser's video player shows only the Meety sign.
  On one Samsung phone the player showed black (a fix is included; not yet
  confirmed on that phone). Not yet tested on iOS Safari.
- Not yet checked on real devices: a device that stops by itself and the
  pre-join prompts on Safari and Firefox ([manual-testing.md](doc/manual-testing.md),
  M7, M9). Not yet tested: iOS Safari in the release checklist, and a network
  that blocks UDP.
- Bandwidth figures in the documentation are estimates; no load test yet.
- Two people joining the last free place within about 3 seconds can both
  pass the "meeting full" check; the second is then refused by LiveKit with a
  general message.

## [0.1.6] - 2026-12-05

Server hardening: bounded work, stricter checks of LiveKit's answers and of
the settings, and a readiness check that proves the LiveKit credentials. No
user-visible features.

Upgrading: set `MEETY_VERSION=0.1.6` (Kubernetes: `newTag` in the overlay);
also on Docker Hub as `docker.io/russlank/meety:0.1.6`. No new settings.
Before upgrading, check that the settings pass the stricter validation; the
app now refuses to start (naming the setting, never its value) when:

- the LiveKit secret is the development secret of the local presets
  (`meety-dev-secret-not-for-production-use-0001`) and `MEETY_PUBLIC_BASE_URL`
  is not on this computer (`localhost`, `*.localhost`, loopback);
- `Meety:LiveKit:ApiUrl` has a path, query, fragment, user name or password
  (use an origin such as `http://livekit:7880`);
- `MEETY_LIVEKIT_PUBLIC_URL` has a query, fragment, user name or password, or
  uses `ws://` while `MEETY_PUBLIC_BASE_URL` uses `https://`;
- `MEETY_PUBLIC_BASE_URL` has a user name or password.

`/health/ready` now answers 503 when LiveKit rejects the app's key or secret
(before, it only checked that LiveKit answered): monitoring that watches it
can turn red after the upgrade where the credentials were wrong all along.
The Kubernetes example routes on `/health/live` and is unaffected. The new
answers 503 `urn:meety:server-busy` and 413 need no client changes.

### Changed

- Readiness (`/health/ready`) now checks that LiveKit's room API accepts the
  app's key and secret, not only that LiveKit answers; a wrong secret shows as
  not ready. The result is reused for 5 seconds. Liveness is unchanged.
- The server answers 503 "The server is busy" when more than 64 meeting
  requests are in progress at once, or when a start waits more than 10 seconds
  for its turn, instead of letting requests pile up.
- API request bodies are limited to 16 KiB (413 above).
- LiveKit answers are checked: a broken or unexpected answer counts as the
  media server being unavailable, never as "no meetings" or "created". When
  the answer to creating a meeting is lost, the server looks for the meeting
  once before giving up. Redirects from LiveKit are not followed.
- A rejected LiveKit key or secret is logged as such.

### Fixed

- Simultaneous wrong creation codes from one address could get a few more
  tries than allowed.
- Request bodies sent without a declared length (HTTP/2) are read correctly.

### Known limitations

- Anyone with a link can join while the meeting exists: no host, waiting room
  or removal of participants. The test meeting's link does not expire while
  it is set.
- No end-to-end encryption: the media server can read the media it forwards.
- One app instance per deployment: rate limits, the bound on requests in
  progress and the meeting cap are exact only within one instance.
- Readiness proves that LiveKit's room API accepts the credentials, not that
  media or TURN reach visitors; `verify.sh` and real calls check those.
- A meeting whose creation answer was lost and that LiveKit creates later
  stays empty and counts against the meeting cap until LiveKit removes it
  (empty timeout, 5 minutes by default).
- Kubernetes example: the app's port accepts connections from every pod in
  the cluster, and the pod network is trusted for client addresses; on a
  shared cluster, narrow the `meety` network policy to the ingress namespace
  ([Kubernetes README](deploy/kubernetes/README.md)).
- Floating view: the window with the participants needs Chrome or Edge on a
  computer; elsewhere the browser's video player shows only the Meety sign.
  On one Samsung phone the player showed black (a fix is included; not yet
  confirmed on that phone). Not yet tested on iOS Safari.
- Not yet checked on real devices: a device that stops by itself and the
  pre-join prompts on Safari and Firefox ([manual-testing.md](doc/manual-testing.md),
  M7, M9). Not yet tested: iOS Safari in the release checklist, and a network
  that blocks UDP.
- Bandwidth figures in the documentation are estimates; no load test yet.
- Two people joining the last free place within about 3 seconds can both
  pass the "meeting full" check; the second is then refused by LiveKit with a
  general message.

## [0.1.5] - 2026-12-05

The floating view, a fixed-link test meeting for testing, and phone camera
fixes in the background.

Upgrading: no required setting changes. Set `MEETY_VERSION=0.1.5`
(Kubernetes: `newTag` in the overlay); also on Docker Hub as
`docker.io/russlank/meety:0.1.5`. New optional setting
`MEETY_TEST_MEETING_KEY` (testing only; leave it empty on servers people use).

### Added

- Floating view: the meeting in a small window on top of other windows. In
  Chrome and Edge on computers it shows the other participants one below the
  other (sharing its height when someone joins, or growing to fit where the
  browser allows), with Back to the meeting and Close on hover; Chrome also
  opens it by itself when you switch away during a call. In browsers with only a video
  player for this (Chrome on Android, Safari) it shows a small Meety sign of
  the meeting (in progress, waiting for others, reconnecting) instead of a
  video, also when you are alone or nobody has a camera on. Closing it does
  not leave the meeting; it never turns on a device; sound stays in the
  meeting page. The button appears only where the browser offers it.

- Test meeting (for testing only, off by default): with a generated key in
  `MEETY_TEST_MEETING_KEY`, one meeting keeps the same link, and joining
  starts it again after it ended, so test devices can keep one link. It is
  marked on the pre-join screen and in the meeting, the app logs a warning at
  startup while it is on, and an invalid key stops the app at startup.

- Releases on GitHub: each release tag gets a GitHub release with its
  changelog section as notes, made by the tag pipeline.
- README badges: release, Docker pulls, license, stars.

### Changed

- Shorter messages and button tips, for example "You are muted"; details
  stay where they help (errors, who can join with a link).
- Copy link: the check mark (and "Link copied." before joining) shows for
  2 seconds, then the button and the note about who can join are back.
- Phones: the meeting controls span the width of the screen, as larger
  buttons that stay within reach and on one row with large text settings.
- The pipeline also publishes images for `feature/<name>` branches, as
  `feature-<name>` in the project registry (not on Docker Hub), for trying a
  branch on a test server.

### Fixed

- Phones: after Meety had been in the background for a few seconds, your
  camera showed black to the others and could stay black on return while the
  switch still showed on (the media library pauses the picture in the
  background and does not resume cameras Meety opens itself). The others now
  see your initials while you are away, and the camera continues when you
  return, also when you come back or leave again quickly, switch cameras or
  turn the camera off at that moment.

### Known limitations

- Anyone with a link can join while the meeting exists: no host, waiting room
  or removal of participants. The test meeting's link does not expire while
  it is set.
- No end-to-end encryption: the media server can read the media it forwards.
- One app instance per deployment; rate limits are per instance.
- Floating view: the window with the participants needs Chrome or Edge on a
  computer; elsewhere the browser's video player shows only the Meety sign.
  On one Samsung phone the player showed black (a fix is included; not yet
  confirmed on that phone). Not yet tested on iOS Safari.
- Not yet checked on real devices: a device that stops by itself and the
  pre-join prompts on Safari and Firefox ([manual-testing.md](doc/manual-testing.md),
  M7, M9). Not yet tested: iOS Safari in the release checklist, and a network
  that blocks UDP.
- Bandwidth figures in the documentation are estimates; no load test yet.
- Two people joining the last free place within about 3 seconds can both
  pass the "meeting full" check; the second is then refused by LiveKit with a
  general message.

## [0.1.4] - 2026-12-05

Robustness fixes for the camera, joining and the end of a meeting, found in
a code review of the web client.

Upgrading: no setting changes. Set `MEETY_VERSION=0.1.4` (Kubernetes:
`newTag` in the overlay); also on Docker Hub as `docker.io/russlank/meety:0.1.4`.

### Fixed

- **Camera stayed on after a switch:** turning the camera off, or leaving,
  at the moment a camera switch handed over to the next camera could leave
  that camera running (its light on) without being shown or sent. A switch
  now checks after every step that it is still wanted and stops what it
  started otherwise; a switch interrupted this way no longer restarts the
  previous camera.
- **Join with the shown devices:** the Microphone and Camera switches and
  Change name are locked while joining, so the meeting starts exactly with
  the devices shown; leaving the page while joining creates no meeting
  session.
- **Starting a meeting:** opening an invitation while "Starting…" no longer
  jumps to the new meeting when it is ready.
- **Requests that never answer:** after 20 seconds the page says the server
  cannot be reached, instead of waiting forever ("Joining…", "Starting…").
  Answers the page cannot use (a proxy page, missing fields) are reported as
  an unexpected answer.
- **Leaving while connecting** shows "You left" instead of a connection
  error, and a connection that completes after leaving is closed again; the
  first reason a meeting ended is kept.
- **Devices chosen before joining:** after a dropped connection, a device is
  no longer requested on its own once requesting both failed.
- **Screen share again:** when someone stops sharing and shares again, the
  new share is enlarged again, also after "Show all" sent the first one back
  to the grid.
- Smaller fixes: the newest camera list wins when two listings overlap; a
  captured device is released if handing it to the media library fails;
  "Turn on sound" and the meeting sounds no longer raise unhandled errors
  when the browser refuses playback.

### Known limitations

- Anyone with a link can join while the meeting exists: no host, waiting room
  or removal of participants.
- No end-to-end encryption: the media server can read the media it forwards.
- One app instance per deployment; rate limits are per instance.
- Camera switching was checked on a computer and two phones. Not yet checked
  on real devices: a device that stops by itself and the pre-join prompts on
  Safari and Firefox ([manual-testing.md](doc/manual-testing.md), M7, M9).
  Not yet tested: iOS Safari in the release checklist, and a network that
  blocks UDP.
- Bandwidth figures in the documentation are estimates; no load test yet.
- Two people joining the last free place within about 3 seconds can both
  pass the "meeting full" check; the second is then refused by LiveKit with a
  general message.

## [0.1.3] - 2026-12-04

Device controls: choose the microphone and camera before joining, switch
cameras during the meeting, and a note when you are muted. Meetings open in
full view with a steadier layout. Releases are also on Docker Hub, published
by the release pipeline.

Upgrading: no setting changes. Set `MEETY_VERSION=0.1.3` (Kubernetes:
`newTag` in the overlay). The same image is on Docker Hub as
`docker.io/russlank/meety:0.1.3`.

### Added

- **Device switches before joining:** the "Ready to join?" page has
  Microphone and Camera switches, off every time it opens. The chosen devices
  start right after entering the meeting, with one permission request;
  nothing is captured on the page itself, and nothing is stored.
- **Switch cameras:** while the camera is on and another camera exists, a
  button on your own picture flips between front and back (phones) or moves
  to the other camera, with a list for three or more. The current camera
  stops first; the others see the new picture without a new tile. Your own
  picture is mirrored for the front camera only.
- **Muted note:** "You are muted. Others cannot hear you." appears above the
  controls for a few seconds when you enter with the microphone off and each
  time it goes off. It does not listen to the microphone. The muted badge on
  pictures is larger.

### Fixed

- **Screen share stopped while starting:** stopping a share while its audio
  was still being published left the screen audio running. A stop now ends
  everything a start still in flight acquires, for every device.
- **Development builds:** the meeting opened as "You left the meeting" under
  React StrictMode (development only; release builds were not affected).

### Changed

- **Full view first:** a meeting opens in full view (the whole window, the
  whole screen on phones). The Full view button or Esc shows the page again.
- **Waking the controls in full view:** moving the pointer near the camera
  switch brings it and the controls back, not only the bottom edge; they stay
  while the pointer rests on the switch or it has keyboard focus.
- **Steadier layout:** a caption keeps its height when the muted badge
  appears or goes, and the banners (connecting, reconnecting, sound blocked,
  device errors) float over the top of the meeting instead of pushing the
  videos down.
- **Lost devices:** a camera or microphone that stops by itself (unplugged,
  permission withdrawn) is turned off with a message. Before, the media
  library restarted capture on another device, or after the permission was
  granted again, without the visitor choosing it.
- **Deployment checks and rate limits:** both `verify.sh` scripts report a
  rate limit or creation-code lockout of the address they run from as a
  warning that names the limit, instead of failing. They spend a wrong-code
  attempt only when starting was not limited. The documentation explains
  that each run with a code uses one of the address's 5 wrong attempts per
  quarter hour.
- **Kubernetes README:** an edge proxy in Docker on a cluster node arrives
  as the pod gateway, not with its own address. The README says which
  address to trust, and the condition: the ingress controller must be
  reachable only through the edge.
- **Docker Hub:** releases are also published as `russlank/meety` (same
  images as the project registry, from 0.1.2). The repository holds its
  overview page (`deploy/dockerhub/README.md`). The tag pipeline copies
  each release there with the same tags and digest, never `dev` or
  pre-releases, and sets the page from that file; a manual run updates only
  the page. A release tag whose overview still names another version stops
  before anything is published. The server presets now name the
  current release, `0.1.2` (they still said `0.1.0`), and the Docker Hub
  image.

### Known limitations

- Anyone with a link can join while the meeting exists: no host, waiting room
  or removal of participants.
- No end-to-end encryption: the media server can read the media it forwards.
- One app instance per deployment; rate limits are per instance.
- The device controls were tested with simulated devices and on a desktop
  with two cameras. Not yet checked on real phones: camera flipping, a device
  that stops by itself, the pre-join prompts on Safari and Firefox
  ([manual-testing.md](doc/manual-testing.md), M7–M9). Not yet tested: iOS
  Safari, and a network that blocks UDP.
- Bandwidth figures in the documentation are estimates; no load test yet.
- Two people joining the last free place within about 3 seconds can both
  pass the "meeting full" check; the second is then refused by LiveKit with a
  general message.

## [0.1.2] - 2026-12-03

Correct visitor addresses behind several proxies, and a Kubernetes example
with the cluster requirements it depends on.

Upgrading: list **every** proxy between visitors and the app in
`Meety:Proxy:TrustedNetworks` (Compose: `MEETY_TRUSTED_PROXY_NETWORK`, one
proxy, unchanged). On Kubernetes, also make the ingress controller keep the
visitor's address (see "Client addresses" in `deploy/kubernetes/README.md`).

### Fixed

- **Visitors behind more than one proxy shared one address.** With an edge
  proxy in front of an ingress controller, Meety used the edge proxy's address
  for every visitor. All visitors then shared the rate limits, and one
  person's wrong creation codes locked everyone out of starting meetings.
  `X-Forwarded-For` is now read from the right for as long as each hop is a
  trusted proxy; entries a visitor adds are still ignored.
- **Release images reported the tag object instead of the commit** in
  `/system/component-identity`. The publishing pipeline now resolves the
  checked-out commit.

### Added

- **Kubernetes example** (`deploy/kubernetes/`): a Kustomize base with the app
  and LiveKit, an example overlay and optional TURN over TLS through Traefik.
  - The README lists the cluster requirements: `hostPort` support and
    admission, NetworkPolicy, the visitor's address through the ingress
    controller, and UDP buffers.
  - It covers two scenarios (the cluster facing the internet, or behind an
    edge proxy) and has a k3s Traefik settings file.
  - `ci/kubernetes-check.sh` validates the example in CI. It was checked on
    k3s with the end-to-end tests, and in production behind an edge proxy.
- **`deploy/kubernetes/verify.sh`** checks any deployment from outside by its
  public names: certificates, readiness, headers, signaling, the management
  API not exposed, an API flow up to a token LiveKit accepts, and TURN over
  TLS.
- Deployment guide: "Client addresses and proxies", and UDP buffer sizes for
  LiveKit hosts.

## [0.1.1] - 2026-12-03

Fixes for device handling and server limits, a tighter deployment surface and
the Meety branding.

Upgrading: HTTPS deployments need no change. Plain `http`/`ws` public addresses
are now refused unless they point to this computer. Behind Traefik, set
`MEETY_TRUSTED_PROXY_NETWORK` to the proxy network's subnet (`verify.sh`
prints it). The known limitations of 0.1.0 still apply.

### Changed

- **Branding:** Meety logo in the header, "Meet, simply." on the home page,
  new favicon and touch icon, brand colors for light and dark themes (checked
  for WCAG AA contrast) and the Manrope typeface, served by Meety itself. The
  logo, icons, banners and palette are in `doc/branding/`.

### Fixed

- **Devices are always released:** a camera or microphone that started but
  could not be published, or that finished starting after leaving the
  meeting, is now stopped instead of staying on.
- **Turning a device off works while reconnecting** and while another device
  is starting; the device is released at once, without waiting for the
  server, and a reconnect does not turn it back on.
- **Screen sharing** publishes video and audio together or not at all, and
  stops the shared audio when the browser's own "stop sharing" ends the video.
- **Active-meeting cap:** simultaneous starts can no longer pass the cap.
- **Unreadable answers from LiveKit** are reported as "media server
  unavailable" (503) instead of an unexpected error.

### Security

- Looking a meeting up is rate limited per address, like joining.
- The public signaling route no longer forwards LiveKit's management API
  (`/twirp`); `verify.sh` checks it.
- The server refuses to start with plain `http`/`ws` public addresses other
  than this computer.
- `verify.sh` warns when `MEETY_TRUSTED_PROXY_NETWORK` is broader than the
  proxy network and prints the subnet to set; the presets explain it.
  `verify.sh` also accepts `*.localhost` names, which the system resolver may
  not know.

### Tests

- End-to-end: three people see and hear each other and continue when the
  creator leaves; the meeting-full check runs with a three-person cap.

## [0.1.0] - 2026-12-02

First release: temporary voice and video meetings for small groups on one
server, deployed with Docker Compose.

### Added

- **Meetings:** pick a display name, start a meeting, share its link, join
  with microphone, camera and screen off. No camera, microphone or screen API
  is touched before the user turns a device on (tested, including device
  enumeration). Turning a device off releases it.
- **Meeting screen:** participant grid with names, speaking ring and muted
  badge; icon controls for microphone, camera, screen sharing, copy link, full
  view and leave, plus a sounds switch; reconnecting banner, "Turn on sound" when autoplay is
  blocked, device error messages with what to check, end-of-meeting reasons
  with rejoin. Long names end in an ellipsis inside tiles.
- **Meeting sounds:** quiet tones when you join or leave, when someone joins
  or leaves, and when the connection drops; synthesized in the browser (no
  sound files), with a button to turn them off. Screen readers announce the
  same events.
- **Focus view:** click a video to enlarge it; the others float as thumbnails;
  a remote screen share is focused automatically.
- **Full view:** the meeting fills the window, tiles share it in rows and
  columns chosen for its shape, controls float and fade after 3 seconds.
- **Lifecycle:** meetings end by themselves when nobody joins (5 minutes) or
  after the last person leaves (1 minute); an ended meeting can never be
  revived by its link or an old token.
- **Abuse controls:** optional code to start meetings (joining with a link
  never needs it; wrong codes lock an address out for 15 minutes), a cap on
  meetings running at the same time, per-address rate limits for starting,
  joining and changing the name (429 with `Retry-After`), and a clear "the
  meeting is full" answer.
- **Privacy and security:** privacy page; protected, HttpOnly, SameSite name
  cookie with strict name rules; same-origin and JSON-only state changes;
  strict Content-Security-Policy and HSTS; LiveKit sees only a hash of the
  invitation key; join tokens are room-scoped, short-lived and cannot create
  or administer rooms; logs contain no names, links, tokens or secrets.
- **Accessibility:** every control works with the keyboard and has a name for
  screen readers; automated WCAG 2.2 AA checks of every screen at desktop and
  phone size.
- **Server:** ASP.NET Core with the web client (React, TypeScript, Vite),
  `/health/live`, `/health/ready`, `/system/component-identity`, ProblemDetails
  errors with stable types, settings validated at startup. LiveKit is used
  without an SDK (RoomService over Twirp JSON, HS256 tokens).
- **Deployment:** chiseled, non-root, read-only container image; Docker
  Compose stack with LiveKit, optional bundled Traefik, Traefik labels for
  `meet.*`, `rtc.*` and `turn.*` (TURN over TLS on 443); presets for local
  debugging, local full stack, local Traefik, a server behind an existing
  Traefik and a standalone server; `verify.sh` checks a running deployment.
- **Documentation:** user guide with pictures, hosting requirements and
  bandwidth estimates, deployment, configuration, security (threat model),
  manual testing and test lab, architecture, development and testing guides.
- **Tests and CI:** unit, integration and LiveKit contract tests (xUnit v3,
  Testcontainers), frontend tests (Vitest), end-to-end and accessibility tests
  (Playwright), Woodpecker CI; images in the project's build registry tagged
  `X.Y.Z`, `X.Y`, `X`, `latest` from release tags and `dev` from `main`.

### Known limitations

- Anyone with a link can join while the meeting exists: no host, waiting room
  or removal of participants.
- No end-to-end encryption: the media server can read the media it forwards.
- One server only; rate limits are per server instance. Kubernetes is planned.
- Tested manually with a desktop browser and Android Chrome, with devices on
  different networks. Not yet tested: iOS Safari, and a network that blocks
  UDP (the TCP and TURN-over-TLS fallbacks, [manual-testing.md](doc/manual-testing.md)).
- Bandwidth figures in the documentation are estimates; no load test yet.
- Two people joining the last free place within about 3 seconds can both
  pass the "meeting full" check; the second is then refused by LiveKit with a
  general message.

[Unreleased]: https://github.com/russlank/meety/compare/v0.7.0...HEAD
[0.7.0]: https://github.com/russlank/meety/compare/v0.5.1...v0.7.0
[0.5.1]: https://github.com/russlank/meety/compare/v0.5.0...v0.5.1
[0.5.0]: https://github.com/russlank/meety/compare/v0.4.3...v0.5.0
[0.4.3]: https://github.com/russlank/meety/compare/v0.4.2...v0.4.3
[0.4.2]: https://github.com/russlank/meety/compare/v0.4.1...v0.4.2
[0.4.1]: https://github.com/russlank/meety/compare/v0.4.0...v0.4.1
[0.4.0]: https://github.com/russlank/meety/compare/v0.3.2...v0.4.0
[0.3.2]: https://github.com/russlank/meety/compare/v0.3.1...v0.3.2
[0.3.1]: https://github.com/russlank/meety/compare/v0.3.0...v0.3.1
[0.3.0]: https://github.com/russlank/meety/compare/v0.2.1...v0.3.0
[0.2.1]: https://github.com/russlank/meety/compare/v0.2.0...v0.2.1
[0.2.0]: https://github.com/russlank/meety/compare/v0.1.7...v0.2.0
[0.1.7]: https://github.com/russlank/meety/compare/v0.1.6...v0.1.7
[0.1.6]: https://github.com/russlank/meety/compare/v0.1.5...v0.1.6
[0.1.5]: https://github.com/russlank/meety/compare/v0.1.4...v0.1.5
[0.1.4]: https://github.com/russlank/meety/compare/v0.1.3...v0.1.4
[0.1.3]: https://github.com/russlank/meety/compare/v0.1.2...v0.1.3
[0.1.2]: https://github.com/russlank/meety/compare/v0.1.1...v0.1.2
[0.1.1]: https://github.com/russlank/meety/compare/v0.1.0...v0.1.1
[0.1.0]: https://github.com/russlank/meety/releases/tag/v0.1.0
