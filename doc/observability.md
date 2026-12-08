# Observability

What the server tells about itself: logs, traces, metrics, health and build
identity. What to look at while developing with the Aspire stack, and how to
send the same telemetry to an OpenTelemetry backend in a deployment. Settings:
[configuration.md](configuration.md#telemetry).

## Contents

- [Signals at a glance](#signals-at-a-glance)
- [While developing (Aspire dashboard)](#while-developing-aspire-dashboard)
- [Telemetry catalog](#telemetry-catalog)
- [Logs](#logs)
- [Traces](#traces)
- [Metrics](#metrics)
- [Turning export on in a deployment](#turning-export-on-in-a-deployment)
- [Privacy](#privacy)
- [Changing telemetry](#changing-telemetry)

## Signals at a glance

| Signal | Answers | Where |
| --- | --- | --- |
| Build identity | Which version and commit runs | startup log (event 1000), `/system/component-identity`, the web app's footer, telemetry resource (`service.version`, `vcs.ref.head.revision`, `service.instance.id`: as given in `OTEL_RESOURCE_ATTRIBUTES`, else the host name) |
| Health | Should it run, can it serve meetings | `/health/live` (the process), `/health/ready` (LiveKit accepts the credentials) |
| Logs | What happened | console always; OTLP when export is on |
| Traces | Where a request spent its time, which step failed | OTLP when export is on |
| Metrics | Trends: meetings, joins, refusals, LiveKit latency, HTTP, runtime | OTLP when export is on |
| Error answers | What the browser or caller saw | ProblemDetails with a `traceId` that finds the trace and the request's log line |

Export is **off** unless an OTLP endpoint is set; the deployment examples
leave it off. The Aspire development stack sets it, so the dashboard shows
everything below without any setting.

## While developing (Aspire dashboard)

Start the stack ([developer guide](developer-guide.md#a-development-stack-aspire))
and open `http://localhost:17300`:

| Page | Look for |
| --- | --- |
| Resources | State and health of `livekit`, `server`, `web`; links to Meety, the API reference or version |
| Console | Raw output; the server writes one line per request (`POST /api/conferences/{key}/join answered 200 in 6.6 ms (trace …)`) |
| Structured logs | Filter by `server` and level; every Meety event has an event id ([Logs](#logs)) and a trace link |
| Traces | One trace per request: `POST /api/conferences/{key}/join` → `meety.livekit.ListRooms` → `POST` to LiveKit; starting a meeting adds `meety.room.create` and `meety.livekit.CreateRoom` |
| Metrics | `server` → meter `Meety.Server` for meetings and joins; `Microsoft.AspNetCore.Hosting` for request durations by route |

From a terminal: `aspire otel traces server`, `aspire otel logs server`,
`aspire logs server`. A `traceId` from an error answer or a log line finds
the trace: search for it on the Traces page.

Things to try: stop `livekit` on the Resources page and start a meeting (the
trace shows a `meety.livekit.*` span failing with `unreachable`, the answer
is 503, `meety.room.creations` with `meety.outcome=media_unavailable` grows); use
the `meety-limits` profile and start three meetings (`capacity_reached`).

## Telemetry catalog

What each operation emits. Request spans and the request log are named by
route template; nothing below carries a key, link, token or name.

| Operation | Route | Spans inside the request | Log events | Metrics |
| --- | --- | --- | --- | --- |
| Start a meeting | `POST /api/conferences/`, `POST /integration/v1/meetings` | `meety.room.create` → `meety.livekit.ListRooms` (with a meeting cap), `meety.livekit.CreateRoom` | 1300; refusals 1302–1304, 1306; lost answer 1307 | `meety.room.creations`, `meety.room.creation.turn.wait`, `meety.livekit.call.duration` |
| Look up a meeting | `GET /api/conferences/{key}` | `meety.livekit.ListRooms` | — | `meety.livekit.call.duration` |
| Join | `POST /api/conferences/{key}/join` | `meety.livekit.ListRooms`; a scheduled or test meeting started by the join adds `meety.room.create` | 1301; 1305, 1309, 1310 | `meety.conference.joins` |
| Plan a meeting | `POST /api/scheduled-meetings`, `POST /integration/v1/scheduled-meetings` | — | 1308 | `meety.scheduled_meetings.planned` |
| Name | `PUT`, `DELETE /api/identity/` | — | 1200 (an unreadable name cookie, treated as no name) | HTTP metrics |
| Protections | any API route | — | 1100 cross-origin, 1101 busy, 1104 time budget, 1102 body too large, 1103 wrong integration key | `meety.conference.requests.refused`, `meety.conference.requests.active`, `aspnetcore.rate_limiting.*` |
| LiveKit trouble | any of the above, readiness | the `meety.livekit.*` span with error status | 1400 status, 1401 unreachable, 1402 unreadable, 1403 credentials refused | `meety.livekit.call.duration` by outcome |
| Start-up | — | — | 1000 identity, 1001 test meeting on, 1002 settings refused, 1003 planning on, 1004 integration API on | — |
| Health probes | `/health/live`, `/health/ready` | none (left out on purpose) | none | HTTP metrics |

## Logs

- **Catalog.** Every Meety message is a source-generated method in
  `src/Meety.Server/Hosting/HostingLog.cs` with a fixed event id: 1000 hosting,
  1100 API protections, 1200 identity, 1300 conferences and room creation,
  1400 LiveKit. Messages hold bounded facts (operation, status, counts), never
  names, keys, links, tokens or secrets.
- **Request log** (category `Meety.Server.Requests`, event 1005). One line per
  request to the API, the integration API and `/system`: method, route
  template, status, duration, trace id. Static files, the web app's pages and
  health probes are not logged. Set
  `Logging__LogLevel__Meety.Server.Requests=Warning` to turn it off.
- **ASP.NET Core's request logs** (`Microsoft.AspNetCore.Hosting.Diagnostics`
  and endpoint execution messages) are held at Warning in code, whatever the
  configured level: they print raw paths, which carry invitation keys.
- **Console format.** Plain text by default. For a log collector reading
  container output, JSON:
  `Logging__Console__FormatterName=json` (add
  `Logging__Console__FormatterOptions__IncludeScopes=true` for trace and span
  ids on every line).
- **Levels.** `Logging__LogLevel__Default` (Information),
  `Logging__LogLevel__Microsoft.AspNetCore` (Warning in production). OTLP
  export never sends `Microsoft.AspNetCore` below Warning.

## Traces

- One server span per request, named `METHOD route` (`POST /api/conferences/{key}/join`),
  with method, route, status, scheme, host, port, protocol version and error
  type only. Requests without a route (unknown paths) are named by method.
- Inside: `meety.room.create` (tag `meety.outcome`), `meety.livekit.CreateRoom`
  and `meety.livekit.ListRooms` (tags `meety.livekit.operation`,
  `meety.outcome`; error status on failure), and the HTTP call to LiveKit.
- Health probes create no spans, and neither does the LiveKit check they
  trigger.
- Incoming `traceparent` and `baggage` headers are ignored: browsers and
  callers cannot join or tag the server's traces.
- Sampling: everything by default. For high traffic:
  `OTEL_TRACES_SAMPLER=parentbased_traceidratio` and
  `OTEL_TRACES_SAMPLER_ARG=0.1` (10%).

## Metrics

Meety's own (meter `Meety.Server`); every tag has a fixed set of values:

| Metric | Type | Tags |
| --- | --- | --- |
| `meety.room.creations` | counter | `meety.outcome`: `created`, `already_exists`, `capacity_reached`, `busy`, `not_allowed`, `media_unavailable` |
| `meety.room.creation.lost_answers` | counter | `meety.room.found`: whether the room existed after LiveKit's answer was lost |
| `meety.room.creation.turn.wait` | histogram (s) | `meety.outcome`: `entered`, `busy` |
| `meety.livekit.call.duration` | histogram (s) | `meety.livekit.operation`: `CreateRoom`, `ListRooms`; `meety.outcome`: `ok`, `unreachable`, `refused`, `server_error`, `invalid_response` |
| `meety.conference.joins` | counter | `meety.meeting.kind`: `instant`, `scheduled`, `test` |
| `meety.scheduled_meetings.planned` | counter | `meety.source`: `browser`, `integration` |
| `meety.conference.requests.refused` | counter | `meety.reason`: `busy`, `budget_exceeded` |
| `meety.conference.requests.active` | up-down counter | — |

Built in: `Microsoft.AspNetCore.Hosting` (`http.server.request.duration` by
route and status), `Microsoft.AspNetCore.Server.Kestrel` (connections),
`Microsoft.AspNetCore.Diagnostics` (unhandled exceptions),
`Microsoft.AspNetCore.RateLimiting` (rejections), `System.Net.Http` (calls to
LiveKit), `System.Runtime` (memory, GC, thread pool, CPU).

Useful alerts once metrics reach a backend: readiness failing; growth of
`meety.livekit.call.duration` with an outcome other than `ok`;
`meety.room.creations` with `media_unavailable` or `busy`;
`meety.conference.requests.refused`; 5xx in `http.server.request.duration`.

## Turning export on in a deployment

Any OTLP receiver works: an OpenTelemetry Collector forwarding to Prometheus,
Tempo, Loki, Jaeger or a hosted service; or the Aspire dashboard. The server
sends logs, traces and metrics to one endpoint (per-signal endpoints work
too).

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

LiveKit has its own metrics (Prometheus, `prometheus_port` in its
configuration); see LiveKit's documentation.

## Privacy

Telemetry never carries invitation keys, scheduled links, join or launch
tokens, API keys, display names, cookies, query strings, paths of unknown
routes, visitor addresses or user agents:

- server spans keep an allow-list of attributes and drop exception messages;
- metric tags come from the fixed sets above;
- Meety's log messages hold none of these values, and ASP.NET Core's request
  logs (which print paths) stay below the level that writes them;
- incoming trace context and baggage are ignored.

Tests export every browser and integration flow to in-memory exporters and
fail if any of these values appears, or if a log line at Development levels
contains one (`TelemetryTests`). Treat `OTEL_EXPORTER_OTLP_HEADERS` as a
secret.

## Changing telemetry

- New metric, span or log message: name it in the catalog first
  (`MeetyMetrics.cs`, `HostingLog.cs`), use tag values from a fixed set, and
  add it to this document's tables.
- Never put a key, link, token, name or address into a tag, span name or log
  message; extend `TelemetryTests` when a flow carries a new kind of value.
- Keep probes out of traces and request logs.
