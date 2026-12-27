# Observability

What Meety tells about itself: logs, traces, metrics, health and build
identity, from the server, from the browsers in a meeting and from LiveKit.
What to look at while developing with the Aspire stack, how much is recorded
where (profiles), and how to send the same telemetry to an OpenTelemetry
backend in a deployment. Settings: [configuration.md](configuration.md#telemetry).

## Contents

- [Signals at a glance](#signals-at-a-glance)
- [Profiles](#profiles)
- [While developing (Aspire dashboard)](#while-developing-aspire-dashboard)
- [Grafana stack (Docker Compose)](#grafana-stack-docker-compose)
- [Following one participation](#following-one-participation)
- [Workflows to try](#workflows-to-try)
- [Telemetry catalog](#telemetry-catalog)
- [Request outcomes](#request-outcomes)
- [Logs](#logs)
- [Traces](#traces)
- [Metrics](#metrics)
- [Browser reports](#browser-reports)
- [LiveKit's view](#livekits-view)
- [Turning export on in a deployment](#turning-export-on-in-a-deployment)
- [In production](#in-production)
- [Privacy](#privacy)
- [Limitations](#limitations)
- [Changing telemetry](#changing-telemetry)

## Signals at a glance

| Signal | Answers | Where |
| --- | --- | --- |
| Build identity | Which version and commit runs | startup log (event 1000), `/system/component-identity`, the web app's footer, telemetry resource (`service.version`, `vcs.ref.head.revision`, `service.instance.id`: as given in `OTEL_RESOURCE_ATTRIBUTES`, else the host name) |
| Health | Should it run, can it serve meetings | `/health/live` (the process), `/health/ready` (LiveKit accepts the credentials); changes logged once (1404, 1405), metric `meety.livekit.ready` |
| Logs | What happened, and why | console always; OTLP when export is on |
| Traces | Which components took part, how long each step took, where it failed | OTLP when export is on |
| Metrics | Trends: meetings, joins, outcomes, contention, LiveKit latency, media quality, HTTP, runtime | OTLP when export is on |
| Error answers | What the browser or caller saw | ProblemDetails with a `traceId` that finds the trace and the request's log line |
| Browser reports | What only the browser sees: connecting, reconnections, why the meeting ended there, devices, connection quality, media round trip and loss | Diagnostic profile ([Browser reports](#browser-reports)) |
| LiveKit events | Participants arriving and leaving (and why), tracks, rooms opened and cleaned up | `Meety:Observability:LiveKitWebhooks` ([LiveKit's view](#livekits-view)) |
| LiveKit metrics | LiveKit's own counters: rooms, participants, packets, loss, jitter, RTT, NACKs | LiveKit's Prometheus endpoint; the Aspire stack forwards it to the dashboard |

Export is **off** unless an OTLP endpoint is set; the deployment examples
leave it off. The Aspire development stack sets it, so the dashboard shows
everything below without any setting.

## Profiles

How much the server records is one setting, `Meety:Observability:Profile`;
where telemetry goes is set apart, with the standard `OTEL_*` variables.

| | Standard (default) | Diagnostic |
| --- | --- | --- |
| For | Production | Development, testing, troubleshooting |
| Server logs | Information and up | adds Debug: the decisions behind starts and joins (turn waits, active meetings against the cap, room occupancy) |
| Browser reports | not accepted (`/api/diagnostics/browser` is 404), browsers send nothing | accepted; browsers in a meeting report every 5 s |
| One trace per participation | no | yes: a participant's browser reports and LiveKit events join the trace of the join request |
| Cost | negligible | one small request per participant every 5 s; a bounded in-memory map per server instance |

The server logs a warning at start when the Diagnostic profile is on. The
Aspire stack runs the server with it. Everything else is the same in both
profiles: request outcomes, readiness changes, LiveKit spans, the metrics, and
the LiveKit events when the webhooks are on.

To observe more in a deployment for a while, set the profile to Diagnostic
and back (not permanently: [in production](#in-production)); a single log category can be raised on its own too
(`Logging__LogLevel__Meety.Server.Conferences=Debug`).

## While developing (Aspire dashboard)

Start the stack ([developer guide](developer-guide.md#a-development-stack-aspire))
and open `http://localhost:17300`:

| Page | Look for |
| --- | --- |
| Resources | State and health of `livekit`, `server`, `web` (and `livekit-metrics`, see below); links to Meety, the API reference or version |
| Console | Raw output; the server writes one line per request (`POST /api/conferences/{key}/join answered 409 conference_full in 6.6 ms (trace …)`) and LiveKit its own log |
| Structured logs | Filter by `server` and level (Debug for decisions); every Meety event has an event id ([Logs](#logs)) and a trace link |
| Traces | One trace per request, and one per participation ([Following one participation](#following-one-participation)) |
| Metrics | `server` → meter `Meety.Server`; `livekit-metrics` → LiveKit's own metrics (the collector that scrapes them) |

From a terminal: `aspire otel traces server`, `aspire otel spans server
--trace-id <id>`, `aspire otel logs server --search "Browser"`,
`aspire logs livekit`. A `traceId` from an error answer or a log line finds
the trace.

**LiveKit's webhooks and metrics in the stack** need Aspire's container
tunnel (LiveKit in its container reaches the server and the dashboard on the
host through it), which Aspire builds with Docker buildx. Docker Desktop has
buildx; on Linux install the `docker-buildx-plugin` package. In WSL, Docker
Desktop's integration provides buildx (and Compose) only while Docker Desktop
runs: its plugins are links into it. Without buildx the stack still starts,
prints `LiveKit's webhooks and metrics are not wired: ...`, and runs without
them; the [Grafana stack](#grafana-stack-docker-compose) needs no tunnel.

## Grafana stack (Docker Compose)

The same telemetry in Grafana, with Loki, Tempo and Prometheus behind it, and
no Aspire: the overlay `deploy/compose/compose.observability.yaml` adds the
backends to the Compose stack and turns the app's and LiveKit's telemetry on.
The data stays across restarts, and the dashboards, LogQL, TraceQL and PromQL
are the same as against any Grafana backend.

```text
app      --OTLP: logs, traces, metrics-->  Alloy  -->  Loki, Tempo, Prometheus
LiveKit  --webhooks-->  app                Alloy  --scrape :6789-->  LiveKit's metrics
LiveKit, Traefik  --JSON stdout-->  Docker  --API proxy (reads only)-->  Alloy  --IPs masked-->  Loki
Alloy    --probe /health/ready every 15 s-->  app      Tempo  --span metrics, service graph-->  Prometheus
                                   Grafana queries Prometheus, Loki and Tempo
```

Start it from `deploy/compose` (Docker with Compose, no .NET or Node.js
needed; the app is built from the checkout):

```bash
cp presets/local-observability.env.example .env
./set-local-ip.sh                       # media address: browsers never use loopback for WebRTC
docker compose up -d --build --wait
```

| Open | What |
| --- | --- |
| `http://127.0.0.1:8080` | Meety |
| `http://127.0.0.1:3000` | Grafana (`admin` / `admin`, from the preset): dashboard **Meety overview**, Explore |
| `http://127.0.0.1:12345` | Alloy: pipeline components and their health |
| `http://127.0.0.1:9090`, `:3100`, `:3200` | Prometheus, Loki and Tempo APIs |
| `127.0.0.1:4317`, `:4318` | OTLP into Alloy, for a server run from an IDE |

Every port binds to loopback; change one in `.env` when it is taken
(`MEETY_GRAFANA_PORT` and the others in the preset).

**Check it** end to end: `ci/observability-check.sh` starts the stack under
its own project and ports, drives a meeting through the API, checks that the
trace, logs and metrics arrive in Tempo, Loki and Prometheus (correlated, and
without keys, ids or addresses), that Grafana's data sources answer and that
the Docker API proxy refuses what Alloy does not need; then it removes what it
created.

**In Grafana:**

- **Meety overview** (home dashboard): LiveKit readiness, rooms and
  participants now; requests by outcome and route, request and LiveKit call
  durations, meeting starts and turn waits; joins, LiveKit events,
  participation and meeting durations, disconnect reasons; browser events,
  connect and reconnect times, round trip by candidate type, loss and jitter;
  warnings and errors of Meety and LiveKit.
- **A participation:** Explore → Tempo →
  `{name="POST /api/conferences/{key}/join"}`; the trace holds the browser's
  and LiveKit's events as described in
  [Following one participation](#following-one-participation). A span's
  **Logs** button opens its log lines (media statistics included); a log
  line's **TraceID** opens its trace.
- **Logs:** Explore → Loki → `{service_name="meety"}` (OTLP, with
  `severity_text` and trace ids) or `{service_name="livekit"} | json`
  (LiveKit's own log, `level` as a label).
- **Service graph:** Explore → Tempo → Service Graph (the app, LiveKit's room
  API and the webhook calls).

**From an IDE:** a server started with `dotnet run` can send to the same
stack: `OTEL_EXPORTER_OTLP_ENDPOINT=http://127.0.0.1:4317` and
`Meety__Observability__Profile=Diagnostic`. LiveKit's webhooks still go to the
container app.

**Data:** named volumes keep it; Loki and Tempo hold 72 hours, Prometheus
7 days (`MEETY_METRICS_RETENTION`). `docker compose down` keeps the data;
`docker compose down -v` removes it, and the app's key ring with it (saved
display names reset).

**Mind:**

- The app sends metrics every 15 s in this stack (`OTEL_METRIC_EXPORT_INTERVAL`;
  the SDK's default is 60 s, too coarse for one-minute rates). The first
  numbers appear within about 15 s.
- The readiness gauge updates only when `/health/ready` is called; Alloy
  probes it every 15 s (`probe_success{job=~".*meety-ready"}`). Neither the
  image's health check nor the Kubernetes probes call it.
- Alloy never gets the Docker socket. The socket gives full control of the
  host (a read-only mount does not limit the API), so a proxy (`docker-api`)
  holds it and answers Alloy alone: GET only, and only listing and inspecting
  containers and networks and reading container logs; creating, executing,
  copying files out and everything else is refused. Alloy then reads the logs
  of LiveKit and Traefik of this Compose project only. Container metadata
  still includes each container's environment (LiveKit's API secret too):
  Alloy is as trusted as the deployment's operators.
- LiveKit's and Traefik's log lines are kept as they are written, except for
  IP addresses (Alloy masks IPv4 as `0.0.0.0` and IPv6 as `::`, participants'
  ICE candidates and client addresses among them). They still name rooms and
  participant identities, and Traefik's hold the paths it saw (invitation
  keys); they are kept for 72 hours. Only the app's own telemetry follows
  [Privacy](#privacy).
- Trust: one developer's machine, or a test server whose operators may see
  the meetings themselves. Diagnostic profile, a default Grafana password, no
  TLS, and OTLP receivers that take telemetry from anyone who reaches them:
  every port binds to loopback for that reason ([In production](#in-production)).
  On a test server keep it so, set `MEETY_GRAFANA_ADMIN_PASSWORD`, and reach
  Grafana through an SSH tunnel (`ssh -L 3000:127.0.0.1:3000 <server>`).

## Following one participation

With the Diagnostic profile, open a `POST /api/conferences/{key}/join` trace.
It holds the whole participation of one person, from the server, the browser
and LiveKit:

```text
POST /api/conferences/{key}/join            1.5 ms   server: the join request
  meety.livekit.ListRooms                   0.8 ms   server: room occupancy
    POST                                    0.6 ms   HTTP call to LiveKit
  browser session.connect                  140 ms    browser: connecting to LiveKit
  livekit participant_joined                         LiveKit: the participant arrived
  browser participants.changed                       browser: 2 in the meeting
  browser device.start                      56 ms    browser: camera ok
  livekit track_published                            LiveKit: camera track
  browser connection.quality                         browser: excellent
  browser session.reconnecting                       browser: signal connection lost
  browser session.reconnected              2.02 s    browser: restored (scope signal)
  livekit track_unpublished                          LiveKit: camera gone
  livekit participant_left                           LiveKit: after 43 s, client_initiated
  browser session.disconnected                       browser: reason left
```

Media samples (every 10 s, one per path: what this browser sends and what it
receives) are in the trace's logs, not as spans. The trace that started a
meeting (`POST /api/conferences/`) also gets LiveKit's `room_started` and
`room_finished` (with how long the room existed). Each browser or LiveKit span
links to the request that delivered it.

How to read it:

- `browser` and `livekit` spans are **reconstructions**, not the browser's or
  LiveKit's own tracing: the server makes them from a report or an event.
  They carry `meety.telemetry.origin` (`browser`, `livekit_webhook`) and
  `meety.correlated` (`true` when the join's or creation's trace was found;
  `false` places the span in the trace of the request that delivered it).
- A browser span is placed by the age the browser sent, so its clock does not
  matter. A LiveKit span is placed at the time LiveKit gives (whole seconds,
  so it may show up to a second early), unless that time is in the future or
  older than 10 minutes; then at its arrival.
- LiveKit retries a delivery it got no answer for: an event with an id seen
  in the last 15 minutes is recorded once (Debug 1413). A duration LiveKit
  gives no start time for is unknown, not zero: logged as such (1414, 1415)
  and left out of the duration metrics.

## Workflows to try

| Do | See |
| --- | --- |
| Two browsers join, turn devices on, leave | the participation traces above; `meety.conference.joins`, `meety.participant.duration`, `meety.browser.connect.duration` |
| Take one browser offline for a few seconds (DevTools → Network → Offline) | `session.reconnecting` (signal, then full if media broke too) and `session.reconnected` with its duration; `meety.browser.reconnect.duration` |
| Stop `livekit` on the Resources page during a meeting | browser: reconnecting, then `session.disconnected` with `connection_lost` (warning, error span); server: `LiveKit not ready: LiveKit unreachable` (once), lookups and joins answering `503 media_unavailable` with `meety.livekit.ListRooms` failing as `unreachable`; start it again: `LiveKit ready` |
| Start many meetings at once (`seq 24 \| xargs -P 24 -I{} curl ...`) | `meety.room.creation.turn` spans (waits), Debug `Creation turn entered after 38 ms`, `429 rate_limited` outcomes and `Request refused by the create rate limit` |
| `meety-limits` profile: start three meetings; join a full one | `capacity_reached` and `conference_full` outcomes; `Join (instant meeting): 2 in the room, limit 2` |
| Start a meeting and do not join it | after LiveKit's empty timeout (20 s in `meety-limits`): `LiveKit closed a room after 20 s (instant meeting)`, `meety.meeting.duration` |
| Everyone leaves | the room closes after the departure timeout: `room_finished` in the trace that started it |
| Turn the camera on with the browser's permission blocked | `browser device.start` `denied` (error span, warning) |

## Telemetry catalog

What each operation emits. Request spans and the request log are named by
route template; nothing below carries a key, link, token or name.

| Operation | Route | Spans inside the request | Log events | Metrics |
| --- | --- | --- | --- | --- |
| Start a meeting | `POST /api/conferences/` | `meety.room.create` → `meety.room.creation.turn` (with a cap or for the test meeting), `meety.livekit.ListRooms` (with a cap), `meety.livekit.CreateRoom` | 1300; refusals 1302–1304, 1306; lost answer 1307; Debug 1311, 1312 | `meety.room.creations`, `meety.room.creation.turn.wait`, `meety.room.creation.waiting`, `meety.livekit.call.duration` |
| Look up a meeting | `GET /api/conferences/{key}` | `meety.livekit.ListRooms` | — | `meety.livekit.call.duration` |
| Join | `POST /api/conferences/{key}/join` | `meety.livekit.ListRooms`; a scheduled or test meeting started by the join adds `meety.room.create` | 1301; 1305, 1309, 1310; Debug 1313, 1314 | `meety.conference.joins` |
| Admissions | `POST /integration/v1/meetings/{id}/admissions`, `POST /api/admissions/join` | `meety.livekit.ListRooms`; with a participant `meety.livekit.ListParticipants` | 1301; Debug 1313 | `meety.conference.joins` with kind `integration` (credentials and redemptions) |
| Notifications | `POST /system/livekit/webhook` (LiveKit) → the integration's `NotificationUrl` | the outgoing `POST` | Debug 1603 delivered; 1604 dropped after its attempts, 1605 too many waiting | — |
| Latest end of integration meetings | none: at start and every minute while the API is on | `meety.livekit.ListRooms`; `meety.livekit.DeleteRoom` for each meeting past `endsBy` (unreadable ones: creation plus the server's maximum) | 1600; 1601 LiveKit unavailable (nothing ended), 1602 a defect, 1606 one meeting not ended (tried again next time), 1607 stopped after 3 failures in a row, 1608 a summary when meetings were overdue (found, ended, failed, the most overdue in seconds) | `meety.livekit.call.duration` |
| Integration meetings | `POST`, `GET /integration/v1/meetings`; `GET`, `DELETE /integration/v1/meetings/{id}`, `DELETE …/connections/{connection}` | `meety.livekit.ListRooms`; creating adds `meety.livekit.CreateRoom`, a status `meety.livekit.ListParticipants`, ending `meety.livekit.DeleteRoom` | — | `meety.livekit.call.duration` |
| Plan a meeting | `POST /api/scheduled-meetings`, `POST /integration/v1/scheduled-meetings` | — | 1308 | `meety.scheduled_meetings.planned` |
| Name | `PUT`, `DELETE /api/identity/` | — | 1200 (an unreadable name cookie, treated as no name) | HTTP metrics |
| Protections | any API route | — | 1100 cross-origin, 1101 busy, 1104 time budget, 1105 rate limit, 1102 body too large, 1103 wrong integration key | `meety.conference.requests.refused`, `meety.conference.requests.active`, `aspnetcore.rate_limiting.*` |
| Any API request | all of the above | the request span has `meety.outcome` (and `meety.meeting.kind` for meetings) | 1005 with the outcome | `meety.api.request.outcomes` |
| LiveKit trouble | any of the above, readiness | the `meety.livekit.*` span with error status | 1400 status, 1401 unreachable, 1402 unreadable, 1403 credentials refused; readiness 1404 lost, 1405 back | `meety.livekit.call.duration` by outcome, `meety.livekit.ready` |
| Browser reports | `POST /api/diagnostics/browser` (Diagnostic profile) | `browser <event>` in the join's trace | 1500; refused (no valid capability) Debug 1501 | `meety.browser.*` |
| LiveKit events | `POST /system/livekit/webhook` (webhooks on) | `livekit <event>` in the join's or the creation's trace | 1406–1411; unknown duration 1414, 1415; retry dropped Debug 1413; refused 1412 | `meety.livekit.events`, `meety.meeting.duration`, `meety.participant.duration` |
| Start-up | — | — | 1000 identity, 1001 test meeting on, 1002 settings refused, 1003 planning on, 1004 integration API on, 1006 Diagnostic profile, 1007 webhooks on | — |
| Health probes | `/health/live`, `/health/ready` | none (left out on purpose) | none (readiness changes: 1404, 1405) | HTTP metrics |

## Request outcomes

Every request to the API, the integration API and `/system` ends with one
outcome, in one word from a fixed vocabulary: `ok`; the answer's problem type
(`conference_full`, `conference_not_found`, `capacity_reached`,
`media_unavailable`, `server_busy`, `meeting_not_open`, `meeting_ended`,
`display_name_required`, `creation_code_invalid`, `api_key_invalid`, ...);
or what stopped it before or around the endpoint: `rate_limited`,
`budget_exceeded` (LiveKit too slow for the 15 s budget), `wrong_origin`
(as `forbidden`), `cancelled` (the browser gave up), `body_too_large`. The
status code alone does not tell a full meeting from an ended one; the
outcome does. It is on the request span (`meety.outcome`), in the request log
line and in `meety.api.request.outcomes` by route.

## Logs

- **Catalog.** Every Meety message is a source-generated method in
  `src/Meety.Server/Hosting/HostingLog.cs` with a fixed event id: 1000 hosting,
  1100 API protections, 1200 identity, 1300 conferences and room creation,
  1400 LiveKit (calls, readiness, webhooks), 1500 browser reports, 1600
  integration meetings. Messages
  hold bounded facts (operation, status, counts, durations, outcomes), never
  names, keys, links, tokens or secrets.
- **Request log** (category `Meety.Server.Requests`, event 1005). One line per
  request to the API, the integration API and `/system`: method, route
  template, status, outcome, duration, trace id. Static files, the web app's
  pages and health probes are not logged. Set
  `Logging__LogLevel__Meety.Server.Requests=Warning` to turn it off.
- **Decisions** (Debug; on with the Diagnostic profile): the wait for a
  creation turn, active meetings against the cap, a join's room occupancy.
- **Readiness** is logged when it changes, once; the framework's health check
  service, which would log every failing probe as an error, is held back
  (`Logging__LogLevel__Microsoft.Extensions.Diagnostics.HealthChecks.DefaultHealthCheckService`
  brings it back).
- **ASP.NET Core's request logs** (`Microsoft.AspNetCore.Hosting.Diagnostics`
  and endpoint execution messages) are held at Warning in code, whatever the
  configured level: they print raw paths, which carry invitation keys.
- **Console format.** Plain text by default. For a log collector reading
  container output, JSON:
  `Logging__Console__FormatterName=json` (add
  `Logging__Console__FormatterOptions__IncludeScopes=true` for trace and span
  ids on every line).
- **Levels.** `Logging__LogLevel__Default` (Information),
  `Logging__LogLevel__Microsoft.AspNetCore` (Warning in production),
  `Logging__LogLevel__Meety` (set it to keep Meety's level fixed whatever the
  profile). OTLP export never sends `Microsoft.AspNetCore` below Warning.

## Traces

- One server span per request, named `METHOD route` (`POST /api/conferences/{key}/join`),
  with method, route, status, scheme, host, port, protocol version, error
  type, `meety.outcome` and `meety.meeting.kind` only. Requests without a
  route (unknown paths) are named by method.
- Inside: `meety.room.create` (tags `meety.outcome`, and with a cap
  `meety.rooms.active` and `meety.rooms.cap`; event
  `meety.room.creation.answer_lost`), `meety.room.creation.turn` (the wait for
  the one creation turn; tags `meety.room.creation.waiting`, `meety.outcome`),
  `meety.livekit.CreateRoom`, `meety.livekit.ListRooms` and `meety.livekit.ListParticipants` (tags
  `meety.livekit.operation`, `meety.outcome`; error status on failure), and
  the HTTP call to LiveKit.
- Participations (Diagnostic profile): `browser <event>` and
  `livekit <event>` spans are children of the join request's span, placed at
  the time they happened (the browser sends each event's age, so its clock
  does not matter), with a link to the request that delivered them.
- Health probes create no spans, and neither does the LiveKit check they
  trigger.
- Incoming `traceparent` and `baggage` headers are ignored: browsers and
  callers cannot join or tag the server's traces; the participation trace is
  the server's own, found by the participant id it generated. Outgoing calls
  (to LiveKit's API) still carry the server's own `traceparent`, never the
  visitor's, and no baggage (`OutgoingCalls_CarryMeetysTrace_NotTheVisitors`
  checks it on real sockets); LiveKit does not read it.
- Sampling: everything by default. For high traffic:
  `OTEL_TRACES_SAMPLER=parentbased_traceidratio` and
  `OTEL_TRACES_SAMPLER_ARG=0.1` (10%); a participation then gets its own
  trace only when its join was sampled (the reports of the others are in the
  traces of the requests that delivered them, when those are sampled).

## Metrics

Meety's own (meter `Meety.Server`); every tag has a fixed set of values:

| Metric | Type | Tags |
| --- | --- | --- |
| `meety.api.request.outcomes` | counter | `http.route`; `meety.outcome` ([Request outcomes](#request-outcomes)) |
| `meety.room.creations` | counter | `meety.outcome`: `created`, `already_exists`, `capacity_reached`, `busy`, `not_allowed`, `media_unavailable` |
| `meety.room.creation.lost_answers` | counter | `meety.room.found`: whether the room existed after LiveKit's answer was lost |
| `meety.room.creation.turn.wait` | histogram (s) | `meety.outcome`: `entered`, `busy` |
| `meety.room.creation.waiting` | up-down counter | — (starts waiting for their turn now) |
| `meety.livekit.call.duration` | histogram (s) | `meety.livekit.operation`: `CreateRoom`, `ListRooms`, `ListParticipants`; `meety.outcome`: `ok`, `unreachable`, `refused`, `server_error`, `invalid_response` |
| `meety.livekit.ready` | gauge | — (1 ready, 0 not, at the last readiness check) |
| `meety.conference.joins` | counter | `meety.meeting.kind`: `instant`, `scheduled`, `test` |
| `meety.scheduled_meetings.planned` | counter | `meety.source`: `browser`, `integration` |
| `meety.conference.requests.refused` | counter | `meety.reason`: `busy`, `budget_exceeded` |
| `meety.conference.requests.active` | up-down counter | — |
| `meety.livekit.events` | counter | `meety.livekit.event`: `room_started`, `room_finished`, `participant_joined`, `participant_left`, `participant_connection_aborted`, `track_published`, `track_unpublished`, `other`; `meety.meeting.kind` (also `other`, `unknown`) |
| `meety.meeting.duration` | histogram (s) | `meety.meeting.kind` |
| `meety.participant.duration` | histogram (s) | `meety.meeting.kind`; `meety.disconnect.reason` (LiveKit's reasons in lower case: `client_initiated`, `signal_close`, `connection_timeout`, `room_deleted`, ..., `unknown`) |
| `meety.browser.events` | counter | `meety.browser.event`; `meety.outcome` ([Browser reports](#browser-reports)) |
| `meety.browser.connect.duration` | histogram (s) | `meety.outcome`: `ok`, `failed`, `cancelled` |
| `meety.browser.reconnect.duration` | histogram (s) | `meety.reconnect.scope`: `signal`, `full` |
| `meety.browser.media.round_trip` | histogram (s) | `meety.ice.candidate`: `host`, `srflx`, `prflx`, `relay`, `unknown`; `network.transport`: `udp`, `tcp`, `unknown`; `meety.media.path`: `publish`, `subscribe`, `unknown` |
| `meety.browser.media.jitter` | histogram (s) | — (the highest jitter of the received streams) |
| `meety.browser.media.packet_loss` | histogram (%) | `meety.direction`: `send`, `receive` |

Built in: `Microsoft.AspNetCore.Hosting` (`http.server.request.duration` by
route and status), `Microsoft.AspNetCore.Server.Kestrel` (connections),
`Microsoft.AspNetCore.Diagnostics` (unhandled exceptions),
`Microsoft.AspNetCore.RateLimiting` (rejections), `System.Net.Http` (calls to
LiveKit), `System.Runtime` (memory, GC, thread pool, CPU).

Useful alerts once metrics reach a backend: `meety.livekit.ready` at 0;
growth of `meety.livekit.call.duration` with an outcome other than `ok`;
`meety.room.creations` with `media_unavailable` or `busy`;
`meety.conference.requests.refused`; 5xx in `http.server.request.duration`;
`meety.participant.duration` with `connection_timeout` or `signal_close`.

## Browser reports

With the Diagnostic profile the join answer carries `diagnostics`: an opaque
capability for this participation (protected with the app's Data Protection
keys, valid 26 hours), `null` in Standard. The browser reports its side of the
meeting to `/api/diagnostics/browser` with it, every 5 s and once more when
the meeting ends (`src/Meety.Web/src/meeting/diagnostics.ts`). A report
without a valid capability (missing, forged, expired, or from another
deployment's keys) is refused with 403 (`urn:meety:diagnostics-refused`,
Debug 1501) and recorded nowhere, so a report can only describe a
participation the server issued, and only to the trace of that participation.

Delivery is best effort, in bounded memory, and never disturbs the meeting:

- at most 50 events wait; when full, routine samples (`media.stats`,
  `connection.quality`, `participants.changed`) give way first, so what
  happened (a reconnection, why the meeting ended, a device failure) stays;
- a report gets 5 s; one that did not arrive (no answer, 408, 429, 5xx) is
  sent again with the next one, each event at most three times; a report in
  flight when the meeting ends is sent again once it fails;
- 401, 403 or 404 (the server does not take reports, or the capability is no
  longer valid) stop the reports for this meeting; any other 4xx drops that
  report;
- nothing is stored beyond the page; a lost answer can make the server
  record a report twice.

The server accepts only its catalog
(`src/Meety.Server/Diagnostics/BrowserDiagnostics.cs`); anything else is
dropped:

| Event | Outcome | Attributes |
| --- | --- | --- |
| `session.connect` | `ok`, `failed`, `cancelled` (with duration) | `failure`: `full`, `ended`, `failed` |
| `session.reconnecting` | — | `scope`: `signal`, `full` |
| `session.reconnected` | — (with duration) | `scope` |
| `session.disconnected` | — | `reason`: `left`, `ended`, `full`, `removed`, `duplicate`, `connection_lost`, `failed` |
| `connection.quality` | — | `quality`: `excellent`, `good`, `poor`, `lost`, `unknown` (LiveKit's rating of this participant) |
| `media.stats` (every 10 s, one per path) | — | `path`: `publish` (what this browser sends: `sendLossPercent`, `limitation` of the sent video: `none`, `cpu`, `bandwidth`, `other`) or `subscribe` (what it receives: `receiveLossPercent`, `jitterMs`, the highest of the received streams); both: `rttMs` and the connection's `candidate`: `host`, `srflx`, `prflx`, `relay`; `transport`: `udp`, `tcp`; `relay`: `udp`, `tcp`, `tls`, `none` |
| `device.start` | `ok`, `denied`, `not_found`, `in_use`, `failed`, `stale` (turned off or left meanwhile), `cancelled` (share picker closed) (with duration) | `device`: `microphone`, `camera`, `screen` |
| `device.stop`, `device.lost` | — | `device` |
| `camera.switch` | `ok`, `restored` (back to the previous camera), `failed`, `stale` (with duration) | — |
| `microphone.switch` | `ok`, `restored` (back to the previous microphone), `failed`, `stale` (with duration) | — |
| `camera.background` | `paused`, `resumed`, `failed` (phones: the camera paused while the page is hidden) | — |
| `audio.playback` | `blocked`, `started` (the browser's autoplay rule) | — |
| `participants.changed` | — | `participants` |
| `page.error` | — | `errorType`: `error`, `type_error`, `range_error`, `reference_error`, `syntax_error`, `dom_exception`, `rejection`, `other` |

Media statistics come from each path's own connection (LiveKit uses one to
send and one to receive; their statistics ids repeat, so they are never
mixed). Loss is per stream since the previous sample: a stream that is new or
restarted (after a reconnection) counts from zero, one that left is
forgotten, and loss never goes negative. A value the statistics do not give
(no round trip yet, a sent stream the far end has not reported on) is left
out, not sent as 0.

Reports are rate-limited per address (60 a minute), hold at most 50 events,
and are within the API's body limit. Failures (`failed`, `denied`,
`not_found`, `in_use`, a lost device, a page error, a connection lost) are
warnings and error spans.

## LiveKit's view

LiveKit alone sees what happens after Meety hands out a join token. Two of
its standard mechanisms bring that in; both need no change to LiveKit itself.

**Webhooks** (`Meety:Observability:LiveKitWebhooks=true`): LiveKit posts its
room and participant events to `/system/livekit/webhook`, signed with an API
key and secret Meety knows (a token over the body's SHA-256; unsigned,
altered or foreign posts are refused with 401 and logged once each as 1412).
The server records each as a log line, a metric and a span: participants
joining and leaving (how long they stayed, and LiveKit's disconnect reason),
tracks published and unpublished (by source), rooms opened and closed (how
long they existed: a room nobody joined closes after LiveKit's empty timeout,
an abandoned one after the departure timeout). In Docker Compose, set in
`.env`:

```bash
MEETY_LIVEKIT_WEBHOOKS=true
MEETY_LIVEKIT_WEBHOOK_URLS=["http://${COMPOSE_PROJECT_NAME}-app:8080/system/livekit/webhook"]
```

Elsewhere, add to LiveKit's configuration (the LiveKit config map in
Kubernetes):

```yaml
webhook:
  api_key: "<Meety:LiveKit:ApiKey>"
  urls:
    - "http://meety:8080/system/livekit/webhook"
```

and set `Meety__Observability__LiveKitWebhooks=true` for the app. The address
is the app as LiveKit reaches it inside the deployment; the path needs no
public route.

**Metrics:** LiveKit serves Prometheus metrics when `prometheus_port` is set
in its configuration (rooms, participants, tracks, packets, bytes, loss,
jitter, RTT, NACKs, PLIs, quality scores, join latency, its API calls). The
Aspire stack sets `prometheus_port: 6789` (inside the container network only)
and runs an OpenTelemetry Collector (`livekit-metrics`) that scrapes it every
10 s and sends it to the dashboard under its own resource (`livekit-metrics`: the dashboard links telemetry to a resource by name and instance id, which the collector has and LiveKit's scrape does not). In Docker Compose,
`MEETY_LIVEKIT_PROMETHEUS_PORT=6789` sets it (the
[Grafana stack](#grafana-stack-docker-compose) scrapes it with Alloy); never
publish the port. Elsewhere, scrape it with Prometheus or the collector
configuration of the Aspire stack (`LiveKitDevelopment.CollectorConfig` in
`src/Meety.AppHost`).

**Traces: none to be had.** LiveKit v1.13 has a `trace.jaeger_url` setting
(OTLP/HTTP despite the name), but its spans come only from the internal RPC
clients for egress, ingress, SIP and agent dispatch, which Meety does not use;
room creation, signalling, participants and media have no spans, and LiveKit
reads no incoming trace context. Checked against the pinned version: with the
setting on, starting rooms and a two-person meeting sent nothing. So the
setting is not wired; webhooks, metrics and logs are LiveKit's view.

## Turning export on in a deployment

Any OTLP receiver works: an OpenTelemetry Collector forwarding to Prometheus,
Tempo, Loki, Jaeger or a hosted service; or the Aspire dashboard (also its
standalone container, `mcr.microsoft.com/dotnet/aspire-dashboard`). The
server sends logs, traces and metrics to one endpoint (per-signal endpoints
work too).

- **Docker Compose:** in `.env`, set `MEETY_OTLP_ENDPOINT` (for example
  `http://otel-collector:4317`) and, if needed, `MEETY_OTLP_PROTOCOL`,
  `MEETY_OTLP_HEADERS`, `MEETY_OTLP_SERVICE_NAME`; then
  `docker compose up -d`. The collector must be reachable from the app
  container (same Docker network, or a host name).
- **Kubernetes:** add `OTEL_EXPORTER_OTLP_ENDPOINT` (and optionally
  `OTEL_SERVICE_NAME`, `OTEL_RESOURCE_ATTRIBUTES=k8s.namespace.name=meety`) to
  the overlay's `config.properties`, headers with credentials to
  `secrets.properties` ([Kubernetes example](../deploy/kubernetes/README.md)).
- **Anything else:** the standard `OTEL_*` variables
  ([configuration.md](configuration.md#telemetry)).

Check it: restart the app, start a meeting, and look for a trace named
`POST /api/conferences/` and the metric `meety.room.creations` in the
backend. Requests never wait for the collector; an unreachable one only loses
telemetry, and shutdown waits at most the export timeout (3 s by default).

## In production

Keep the defaults: profile `Standard`, webhooks off, export only where a
collector is ready for it. Then the additions cost almost nothing: without an
OTLP endpoint no listener records spans or metrics, and Debug decision logs
are skipped by a level check.

**Upgrading from a version without the profiles** changes a few things you
may rely on:

- The request log line (1005) now ends in an outcome: `answered 401
  api_key_invalid in 2.1 ms` instead of `answered 401 in 2.1 ms`. Same event
  id and level; filter on the structured fields (`StatusCode`, `Outcome`,
  `Route`), not on the message text.
- The framework's health check service no longer logs an error for every
  failed probe (every few seconds while LiveKit is down). The server logs
  `LiveKit not ready: <reason>` (1404, Warning) once when readiness is lost
  and `LiveKit ready` (1405) once when it is back, and the gauge
  `meety.livekit.ready` holds the current state. All three update only
  when `/health/ready` is called (the image's health check and the
  Kubernetes probes use `/health/live`): keep a monitor on `/health/ready`
  and move alerts from the old error lines to it, 1404 or the gauge. Setting
  `Logging__LogLevel__Microsoft.Extensions.Diagnostics.HealthChecks.DefaultHealthCheckService`
  brings the old lines back.
- Every request refused by a rate limit logs one line (1105, Information,
  category `Meety.Server.Api.RateLimitPolicies`). Under a flood that is one
  line per refused request; if log volume matters more than the line, set
  `Logging__LogLevel__Meety.Server.Api.RateLimitPolicies=Warning`, the
  metric `meety.api.request.outcomes` (`rate_limited`) still counts them.
- The browser's join answer has a new field, `diagnostics` (`null` in
  Standard; the reports' capability in Diagnostic). The integration API is
  unchanged.
- An unknown `Meety:Observability:Profile` value stops the app at start with
  a message; an absent one means `Standard`.

**Avoid in production:**

- **Leaving the Diagnostic profile on.** Every participant then posts a
  report every 5 s, each instance keeps up to 4096 join and room contexts per
  map for 24 h, and Debug lines multiply the log volume. Turn it on for a
  limited investigation and back off; the app logs a warning (1006) at start
  while it is on. To look closer at one area, raise one category instead
  (`Logging__LogLevel__Meety.Server.Conferences=Debug`).
- **Raising whole namespaces to Debug or Trace** (`Microsoft`, `System`,
  `Default`) for long: high volume, and third-party libraries do not follow
  Meety's privacy rules. ASP.NET Core's own request logs stay below Warning
  whatever is set, because they print raw paths with invitation keys; do not
  work around that.
- **Routing the webhook path publicly.** `/system/livekit/webhook` needs no
  public route: LiveKit should call the app inside the deployment (Compose
  network, cluster service). Requests are verified (signature, API key, body
  hash, 64 KiB at most), but an unused public route is only attack surface.
  In the Kubernetes example the app's network policy admits only the ingress
  namespace, so LiveKit's calls are refused until the policy also admits
  LiveKit's pods.
- **Turning the webhooks on with a different API key** in LiveKit's
  `webhook.api_key`: every event is then refused and logged (1412).
- **Publishing LiveKit's `prometheus_port`** (`MEETY_LIVEKIT_PROMETHEUS_PORT`
  in Compose). Scrape it inside the network; it describes every room's
  traffic.
- **Running the Grafana stack overlay (`compose.observability.yaml`) as it
  is:** it turns on the Diagnostic profile, has a default Grafana password,
  open OTLP receivers, and keeps LiveKit's and Traefik's log lines (room
  names, identities, request paths) for people who can open Grafana
  ([Grafana stack](#grafana-stack-docker-compose)).
- **Giving a log collector the Docker socket**, even mounted read-only: that
  is control of the host. Put a proxy in between that allows only the reads
  it needs, as the Grafana stack does.
- **Exporting without sampling under high traffic.** Everything is traced by
  default; set `OTEL_TRACES_SAMPLER=parentbased_traceidratio` and
  `OTEL_TRACES_SAMPLER_ARG` (see [Traces](#traces)).
- **Sending telemetry unencrypted across untrusted networks, or putting
  collector credentials in plain configuration.** Use `https` endpoints
  outside a private network; put `OTEL_EXPORTER_OTLP_HEADERS` with keys in
  secrets (`secrets.properties` in Kubernetes, `.env` in Compose).
- **Running the standalone Aspire dashboard as a production backend.** It
  keeps telemetry in memory only, and the development command in the
  developer guide turns its authentication off
  (`ASPIRE_DASHBOARD_UNSECURED_ALLOW_ANONYMOUS`). Use a real backend with
  access control and retention.

## Privacy

Each origin of telemetry has its own boundary:

| Origin | What it may hold | Kept from it |
| --- | --- | --- |
| The app's own logs, spans and metrics | route templates, outcomes, fixed words, bounded numbers, trace ids | everything listed below; checked by tests |
| Browser reports (Diagnostic) | catalog words and bounded numbers, made into the app's telemetry | anything outside the catalog; reports without the participation's capability |
| LiveKit's webhooks | event name, times, track source, disconnect reason, made into the app's telemetry | names, identities, room names, TURN password (read, never recorded) |
| LiveKit's and Traefik's own logs (Grafana stack) | what they write: room names, participant identities, request paths, SDP details | IP addresses (masked by Alloy); nothing else is filtered |
| LiveKit's metrics | per-node aggregates | — |
| Resource attributes | service name, version, instance (host or container name), environment | — |

The app's telemetry never carries invitation keys, scheduled links, room names, join
tokens, admission links, references, API keys, display names, participant ids, cookies, query
strings, paths of unknown routes, visitor addresses, user agents, device
labels or error messages:

- server spans keep an allow-list of attributes and drop exception messages;
- metric tags come from the fixed sets above;
- Meety's log messages hold none of these values, and ASP.NET Core's request
  logs (which print paths) stay below the level that writes them;
- browser reports are accepted only as catalog words and bounded numbers;
  the browser sends no names, labels, addresses or messages in the first
  place;
- LiveKit's webhook bodies (which hold names, identities and a room's TURN
  password) are read for the event, the room name's form, times, the track
  source and the disconnect reason, and never logged; the participant id and
  room name serve only to find the join's trace, in memory;
- incoming trace context and baggage are ignored; outgoing calls carry the
  server's own trace context only;
- exceptions are not recorded on spans, and Meety's log events take no
  exception messages; a framework warning about an unhandled exception can
  hold a request path, which is why ASP.NET Core's categories are exported
  only from Warning up and should stay rare: a recurring one is a bug.

Tests export every browser and integration flow, browser reports and LiveKit
events to in-memory exporters and fail if any of these values appears, or if
a log line at Development levels contains one (`TelemetryTests`,
`DiagnosticsTests`). Treat `OTEL_EXPORTER_OTLP_HEADERS` as a secret.

## Limitations

- **No traces from inside LiveKit.** Its trace setting instruments only
  egress, ingress, SIP and agent RPCs ([LiveKit's view](#livekits-view)), and
  it does not propagate trace context: signalling, SFU forwarding and TURN
  have no spans. What it does is seen through its webhooks (lifecycle events,
  not timings), its Prometheus metrics (aggregates per node, not per
  participant) and its log (JSON, not linked to traces; `aspire logs
  livekit`, level `LiveKit:LogLevel` in the AppHost settings).
- **Webhooks are lifecycle only, at-least-once and to the second.** LiveKit
  retries a delivery it got no answer for (duplicates are dropped by event
  id) and gives up after a few tries; there is no event for media quality or
  reconnections (those come from the browser). Event times are whole
  seconds. The room count in participant events lags, so it is not recorded.
- **Browser reports are samples, best effort.** Media statistics every 10 s,
  from the browser's WebRTC statistics; no per-packet detail by design. Send
  loss depends on the far end's receiver reports, so it lags by about a
  second and is absent until the first one. A tab that is killed or crashes
  loses its last 5 s; a tab the browser freezes reports late
  (events keep their time). Reports start once the join answer arrives:
  pages before the meeting (start page, pre-join) report nothing, and there
  are no browser spans for page loads or API calls (the server's request
  spans cover those).
- **Participations live in one server's memory.** The map from participant
  to join trace is per instance, bounded (4096 participants and rooms, 24 h)
  and lost on restart; with several instances, a report or webhook that
  reaches another instance becomes its own trace. Such telemetry is not lost,
  only not joined. Browser report capabilities hold across restarts and
  instances as long as the key ring does (the name cookie needs the same):
  with keys that are not shared, a report reaching another instance is
  refused and that browser stops reporting.
- **The Aspire stack's LiveKit view needs Docker buildx** (Aspire's container
  tunnel). Without it, use LiveKit's console log, or run LiveKit with the
  webhook and `prometheus_port` settings yourself.
- **Diagnostic profile in production.** It works, but a participant can still
  send made-up reports about their own participation (bounded,
  rate-limited, catalog only), and Debug logs cost volume: use it for a
  limited time.
- **Container logs appear within 15 s of a container's (re)start** in the
  Grafana stack (Alloy's discovery interval); they are then read from the
  container's start, so nothing is lost.

## Changing telemetry

- New metric, span, log message or browser event: name it in the catalog
  first (`MeetyMetrics.cs`, `HostingLog.cs`, `BrowserDiagnostics.Catalog` and
  `diagnostics.ts`), use tag values from a fixed set, and add it to this
  document's tables.
- Never put a key, link, token, name, id or address into a tag, span name or
  log message; extend `TelemetryTests` or `DiagnosticsTests` when a flow
  carries a new kind of value.
- Keep probes out of traces and request logs; keep frequent samples out of
  spans.
