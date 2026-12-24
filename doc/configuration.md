# Configuration

## Contents

- [Server settings](#server-settings)
- [Test meeting](#test-meeting)
- [Scheduled meetings](#scheduled-meetings)
- [Stack settings (Docker Compose)](#stack-settings-docker-compose)
- [Telemetry](#telemetry)
- [Generating LiveKit credentials](#generating-livekit-credentials)

## Server settings

The server reads the `Meety` section of its configuration: `appsettings.json`,
`appsettings.{Environment}.json`, then environment variables, where `__`
separates levels (`Meety__LiveKit__ApiKey`). All settings are validated at
startup; a missing or invalid value stops the server with exit code 2 and one
log line (event 1002, "Settings refused") that names the keys, never their
values.

| Key | Required | Example | Meaning |
| --- | --- | --- | --- |
| `Meety:PublicBaseUrl` | yes | `https://meet.example.com` | Public origin of the application (http/https, no path). Invitation links are built from it, never from the request Host header. State-changing API requests must come from exactly this origin, so users must open the application under it (not, for example, `localhost` when it says `127.0.0.1`). An `https` origin also makes the name cookie `Secure`. Plain `http` is accepted only for this computer (`localhost`, `*.localhost`, loopback addresses): browsers allow camera and microphone only on secure origins. |
| `Meety:LiveKit:PublicUrl` | yes | `wss://rtc.example.com` | Signaling URL browsers connect to (ws/wss; `wss` when `PublicBaseUrl` is `https`). No query or fragment. Also added to the Content-Security-Policy. |
| `Meety:LiveKit:ApiUrl` | yes | `http://livekit:7880` | Private origin (no path) for the room API and the readiness check. Redirects are not followed. |
| `Meety:LiveKit:ApiKey` | yes | `APIxxxxxxxx` | LiveKit API key. |
| `Meety:LiveKit:ApiSecret` | yes | (32+ characters) | LiveKit API secret. Never logged or returned. The development secret of the local presets is refused unless `PublicBaseUrl` points to this computer. |
| `Meety:Proxy:TrustedNetworks:N` | no | `172.16.0.0/12` | CIDR ranges of the proxies whose `X-Forwarded-For`/`-Proto` are trusted (loopback always). `X-Forwarded-For` is read from the right while each hop is in these ranges, so list **every** proxy between visitors and the app (an edge proxy in front of an ingress controller is two) and nothing visitors can reach directly. Empty: no proxy trusted. Use the subnet of the proxy network rather than the broad default ([deployment.md](deployment.md#client-addresses-and-proxies)). |
| `Meety:Abuse:CreationCode` | no | (8+ characters) | Code needed to start a meeting; empty = anyone may start meetings. Joining with a link never needs it. Compared in constant time, never logged |
| `Meety:Abuse:MaxActiveRooms` | no (100) | `100` | Most meetings at the same time; 0 = no cap. Above it, starting answers 503 `urn:meety:capacity-reached` |
| `Meety:Abuse:CreatePerMinute`, `JoinPerMinute`, `IdentityPerMinute` | no (10, 60, 30) | | Requests per client address per minute for starting, joining and changing the name; looking a meeting up uses `JoinPerMinute`, counted separately; above them 429 `urn:meety:rate-limited` with `Retry-After` |
| `Meety:Abuse:FailedCodesPerQuarterHour` | no (5) | | Wrong codes per client address per 15 minutes; then starting is refused for the rest of the window |
| `Meety:TestMeeting:Key` | no | (generated, 22 characters) | Testing only: the invitation key of a meeting whose link keeps working ([Test meeting](#test-meeting)). Empty = off. Never logged |
| `Meety:Scheduling:SigningSecret` | no | (base64 of 32+ random bytes) | Signs scheduled-meeting links ([Scheduled meetings](#scheduled-meetings)). Empty = off. Used for nothing else; must differ from the LiveKit secret. Never logged |
| `Meety:Scheduling:MaxDaysAhead`, `MaxHours` | no (90, 12) | | Latest planned end in days from now, and the longest planned meeting. Checked when a link is made only |
| `Meety:Integrations:N:Id` | no | `booking` | An application that uses the [integration API](integration-api.md): 1–32 letters, digits or `-`, unique. It scopes the application's meetings, so keep it when replacing keys. No integration = API off; an entry with nothing set is ignored |
| `Meety:Integrations:N:Keys:N` | with an `Id` | (32–512 random characters) | The application's keys, at least one; blank entries are ignored. Visible ASCII without spaces (they travel in the `Authorization` header), unique across integrations. Never logged |
| `Meety:Integrations:N:NotificationUrl` | no | `https://app.example.com/meety` | Where [notifications](integration-api.md#notifications) about this application's meetings go. Needs `Meety:Observability:LiveKitWebhooks` and LiveKit's webhooks sent to Meety |
| `Meety:Integrations:N:NotificationSecret`, `NotificationKeyId` | with a `NotificationUrl` | (32+ random characters), `1` | Signs the notifications; the key id (1–32 letters or digits) travels in the signature, so a secret can be replaced. Different from the keys. Never logged |
| `Meety:Integrations:N:ReturnOrigins:N` | no | `https://app.example.com` | Origins (no path) to which Meety's page may return after leaving, as an admission's `returnUrl` asks |
| `Meety:Integrations:N:MaxConnections`, `MaxDurationMinutes` | no (0) | | Lower limits for this application's meetings; 0 = the server's below |
| `Meety:Integration:MaxDurationMinutes` | no (1440) | | Longest integration meeting, 1–10080 minutes; a meeting may ask for less |
| `Meety:Integration:MaxConnections` | no (0) | | Most connections per integration meeting, 0–1000; 0 = LiveKit's room limit |
| `Meety:Integration:MaxConnectionsPerParticipant` | no (4) | | Most connections of one participant in one meeting, 1–100, counted when an admission is made (best effort) |
| `Meety:Integration:RoomSecrets:N` | no | (32+ random characters) | Names integration meetings in LiveKit. Empty = derived from the LiveKit secret. The first names new meetings; keep a replaced one as the second until its meetings have ended. Never logged |
| `Meety:Integration:ReferencePage` | no (`false`) | `true` | The API's reference page at `/integration/reference` (needs a key). The OpenAPI document at `/integration/openapi/v1.json` is served whenever the API is on |
| `Meety:DataProtection:KeysPath` | no (image: `/data/keys`) | `/data/keys` | Directory of the key ring that protects the display-name cookie. Must be persistent. |

No URL may contain a user name or password. All settings are read once at
startup; changes need a restart.

Standard ASP.NET Core variables also apply, for example
`ASPNETCORE_ENVIRONMENT` (`Production` in the image), `ASPNETCORE_HTTP_PORTS`
(`8080`) and `Logging__Console__FormatterName` (`json` in the image, `simple`
otherwise).

`appsettings.Development.json` holds local development values (LiveKit on
`127.0.0.1:7880` with a development key and secret) that match the
`local-debug` Compose preset. They are not secrets and must never be used on a
reachable server.

## Test meeting

For repeated tests on several devices, a server can have one meeting whose
link stays the same: open it once on each device and keep it (a bookmark or
the browser's history), instead of sending a new link for every round.

1. Generate a key once (16 random bytes, base64url without padding):

   ```sh
   openssl rand 16 | basenc --base64url | tr -d =
   ```

2. Set it as `Meety:TestMeeting:Key` (Compose: `MEETY_TEST_MEETING_KEY` in
   `.env`; Kubernetes: `Meety__TestMeeting__Key` in `secrets.properties`;
   `dotnet run`: the environment variable `Meety__TestMeeting__Key`) and
   restart the app.
3. The link is `{Meety:PublicBaseUrl}/conference/{key}`, for example
   `https://meet.example.com/conference/<key>`.

How it behaves:

- The link always opens the pre-join screen. Joining starts the meeting when
  it is not running, also after it ended because everyone left; while it
  runs, everyone joins the same meeting.
- Joining needs a display name but no creation code. The active-meeting cap,
  the participant limit and the rate limits still apply.
- Opening the link starts nothing by itself (link previews, reloads); only
  Join does.
- The pre-join screen says **Test meeting: this link stays valid.** and the
  meeting shows a small **Test meeting** mark in its corner.
- At startup the app logs a warning (event 1001) while the key is set, and
  each start of the test meeting is logged (event 1305). Neither shows the
  key or the link. `deploy/compose/verify.sh` warns while it is set.
- Anyone with the link can join, as with any meeting, but this link does not
  expire. Treat it like a password, keep it among the testers, and clear the
  setting when testing is done. To change it, set a new key and restart: the
  old link then works only until its meeting ends.
- The key must be generated: a value that is not 22 base64url characters
  encoding 16 bytes, or that looks typed (fewer than 8 different
  characters), stops the server at startup with a message naming the
  setting.

## Scheduled meetings

A scheduled meeting is an ordinary meeting whose link may also start it
during a planned period. Meety signs the link with
`Meety:Scheduling:SigningSecret` and stores nothing about it.

1. Generate the secret once and keep it with the other secrets:

   ```sh
   openssl rand -base64 32
   ```

2. Set it as `Meety:Scheduling:SigningSecret` (Compose:
   `MEETY_SCHEDULING_SIGNING_SECRET`; Kubernetes:
   `Meety__Scheduling__SigningSecret` in `secrets.properties`) and restart.
   The start page then offers **Plan for later**, under the same creation
   code rule as **Start a meeting**: without a code, anyone who can open the
   start page can plan, as they can start. A plan creates nothing; its link
   can start one meeting only within its period, through the same cap.

What changing the secret means:

| Event | Effect |
| --- | --- |
| Changed on purpose | Every scheduled link sent before stops working ("not available"), also for meetings still ahead. Running meetings continue. Plan again and send the new links |
| Lost (for example a new `.env` without it) | The same: set a new secret; old links are gone |
| Leaked | Anyone with it can make links that start meetings on this server (within the active-meeting cap). Replace it at once |
| Several replicas | All need the same secret |

There is no way to cancel a single link: links work until their planned
end, and a running meeting continues past it. To make every scheduled link
stop working, replace the secret.

What turns what on:

| Signing secret | Integration | Result |
| --- | --- | --- |
| empty | empty | As before: no planning, no integration API |
| set | empty | **Plan for later** (with the creation code when one is set) |
| empty | set | The API without planning: creating, asking about and ending meetings |
| set | set | Planning, and all API operations. The API never needs the creation code |

## Stack settings (Docker Compose)

`deploy/compose/.env.example` documents every variable; the presets in
`deploy/compose/presets/` are complete `.env` files for each scenario
([deployment.md](deployment.md)). The most important ones:

| Variable | Purpose |
| --- | --- |
| `COMPOSE_FILE` | `compose.yaml` (pull image) or `compose.yaml:compose.build.yaml` (build from checkout); add `:compose.observability.yaml` for the Grafana stack ([observability.md](observability.md#grafana-stack-docker-compose)) |
| `MEETY_LOCAL_IMAGE`, `MEETY_SOURCE_REVISION_ID`, `MEETY_SOURCE_BRANCH` | With `compose.build.yaml`: the name of the image built from the checkout (default `meety:local`), and the commit and branch it reports (default none) |
| `COMPOSE_PATH_SEPARATOR` | `:` so `COMPOSE_FILE` works on every OS |
| `COMPOSE_PROFILES` | `traefik` to run the bundled Traefik; empty otherwise |
| `COMPOSE_PROJECT_NAME` | Prefix for containers, volumes and Traefik router names, and for the names by which the containers call each other (`<project>-app`, `<project>-livekit`); unique per host |
| `MEETY_IMAGE`, `MEETY_VERSION` | Application image and tag (required): a release such as `0.5.1` in production, `dev` for test servers (or `feature-<name>` / `fix-<name>` to try a branch). `MEETY_IMAGE` defaults to Docker Hub, `docker.io/russlank/meety` (releases only; `dev` and branch tags are in the project's build registry, so test servers set `MEETY_IMAGE` to it) |
| `MEETY_LIVEKIT_IMAGE`, `MEETY_TRAEFIK_IMAGE` | Pinned LiveKit and bundled Traefik images (defaults `livekit/livekit-server:v1.13.11`, `traefik:v3.7.20`); change together with the stack after testing |
| `MEETY_MEET_HOST`, `MEETY_RTC_HOST`, `MEETY_TURN_HOST` | Public host names routed by Traefik |
| `MEETY_PUBLIC_BASE_URL`, `MEETY_LIVEKIT_PUBLIC_URL` | Public URLs passed to the server (required) |
| `MEETY_LIVEKIT_API_KEY`, `MEETY_LIVEKIT_API_SECRET` | Shared by the server and LiveKit (required; secret 32+ characters) |
| `MEETY_RTC_USE_EXTERNAL_IP`, `MEETY_RTC_NODE_IP` | How LiveKit advertises its media address (public server: STUN; local: fixed IP) |
| `MEETY_RTC_BIND` | Interface for the media ports |
| `MEETY_RTC_TCP_PORT`, `MEETY_RTC_UDP_PORT`, `MEETY_TURN_UDP_PORT` | Media port numbers (default 7881, 7882, 3478). Host and container use the same number because LiveKit advertises it to browsers; change one when it is taken and forward the new number |
| `MEETY_TURN_ENABLED` | Embedded TURN (UDP `MEETY_TURN_UDP_PORT`, TLS via `turn.*:443`); `true` on servers so browsers behind strict NAT or firewalls can connect |
| `MEETY_TURN_DENY_PEER_CIDRS`, `MEETY_TURN_ALLOW_PEER_CIDRS` | Hardened TURN: the networks TURN may not relay to, and the exceptions (LiveKit's `deny_peer_cidrs` and `allow_restricted_peer_cidrs`, JSON lists). Unset: standard TURN. Written by `set-turn-scope.sh` ([TURN security](deployment.md#turn-security)) |
| `MEETY_TURN_STUN_SERVERS` | STUN servers (`host:port`, comma-separated) that `set-turn-scope.sh --discover` asks for the public address; default LiveKit's own |
| `MEETY_ROOM_MAX_PARTICIPANTS`, `MEETY_ROOM_EMPTY_TIMEOUT`, `MEETY_ROOM_DEPARTURE_TIMEOUT` | Room limits and expiry (seconds) |
| `MEETY_TRAEFIK_ENABLE` | Whether Traefik routes this stack |
| `MEETY_EDGE_NETWORK`, `MEETY_EDGE_NETWORK_EXTERNAL` | Docker network shared with Traefik; external for an existing proxy |
| `MEETY_TRAEFIK_ENTRYPOINT`, `MEETY_TRAEFIK_CERTRESOLVER` | Entry point and certificate resolver names used in labels |
| `MEETY_TRUSTED_PROXY_NETWORK` | Passed to `Meety:Proxy:TrustedNetworks:0` (client addresses for rate limits come from the trusted proxy's `X-Forwarded-For`). Set it to the subnet of `MEETY_EDGE_NETWORK`; `./verify.sh` prints it and warns while it differs |
| `MEETY_SCHEDULING_SIGNING_SECRET`, `MEETY_SCHEDULING_MAX_DAYS_AHEAD`, `MEETY_SCHEDULING_MAX_HOURS` | `Meety:Scheduling:*` ([Scheduled meetings](#scheduled-meetings)); empty secret = off |
| `MEETY_INTEGRATION_ID`, `MEETY_INTEGRATION_API_KEY`, `MEETY_INTEGRATION_API_KEY_2` | `Meety:Integrations:0:Id` and `:Keys:0`, `:1` ([integration-api.md](integration-api.md)); the second key allows replacing one without a gap; empty = off |
| `MEETY_INTEGRATION_ROOM_SECRET`, `MEETY_INTEGRATION_ROOM_SECRET_2` | `Meety:Integration:RoomSecrets:0` and `:1`; empty = derived from the LiveKit secret |
| `MEETY_INTEGRATION_NOTIFICATION_URL`, `MEETY_INTEGRATION_NOTIFICATION_SECRET`, `MEETY_INTEGRATION_NOTIFICATION_KEY_ID` | `Meety:Integrations:0:NotificationUrl`, `NotificationSecret` and `NotificationKeyId` (default `1`); empty URL = no notifications |
| `MEETY_INTEGRATION_RETURN_ORIGIN` | `Meety:Integrations:0:ReturnOrigins:0`; empty = no return after leaving |
| `MEETY_INTEGRATION_MAX_DURATION_MINUTES`, `MEETY_INTEGRATION_MAX_CONNECTIONS`, `MEETY_INTEGRATION_MAX_CONNECTIONS_PER_PARTICIPANT` | `Meety:Integration:MaxDurationMinutes` (default 1440), `MaxConnections` (default 0) and `MaxConnectionsPerParticipant` (default 4) |
| `MEETY_INTEGRATION_REFERENCE_PAGE` | `Meety:Integration:ReferencePage` (default `false`) |
| `MEETY_TEST_MEETING_KEY` | Testing only: `Meety:TestMeeting:Key` ([Test meeting](#test-meeting)); empty = off |
| `MEETY_CREATION_CODE`, `MEETY_MAX_ACTIVE_ROOMS`, `MEETY_RATE_CREATE_PER_MINUTE`, `MEETY_RATE_JOIN_PER_MINUTE`, `MEETY_RATE_IDENTITY_PER_MINUTE`, `MEETY_CREATION_CODE_ATTEMPTS` | Abuse controls (`Meety:Abuse:*` above) |
| `MEETY_TRAEFIK_HTTP_PORT`, `MEETY_TRAEFIK_HTTPS_PORT` | Bundled Traefik only: host ports (default 80/443; keep them on servers). With another HTTPS port, the public URLs must include it |
| `MEETY_TRAEFIK_BIND` | Bundled Traefik only: host interface for 80/443 (default all, `0.0.0.0`) |
| `MEETY_APP_BIND`, `MEETY_APP_PORT` | Direct host port of the app without Traefik (default `127.0.0.1:8080`, local scenarios) |
| `MEETY_LIVEKIT_HTTP_BIND`, `MEETY_LIVEKIT_HTTP_PORT` | Direct host port of LiveKit signaling without Traefik (default `127.0.0.1:7880`, local scenarios) |
| `MEETY_ASPNETCORE_ENVIRONMENT` | ASP.NET Core environment of the app container (default `Production`) |
| `MEETY_TRAEFIK_LOG_LEVEL`, `MEETY_LIVEKIT_LOG_LEVEL` | Log levels (defaults `INFO`, `info`); raise to `DEBUG`/`debug` only while troubleshooting |
| `MEETY_ACME_EMAIL`, `MEETY_ACME_CA_SERVER` | Bundled Traefik only: Let's Encrypt account and directory |
| `MEETY_OTLP_ENDPOINT`, `MEETY_OTLP_PROTOCOL`, `MEETY_OTLP_HEADERS`, `MEETY_OTLP_SERVICE_NAME` | Telemetry export ([Telemetry](#telemetry)); empty endpoint = off |
| `MEETY_OBSERVABILITY_PROFILE` | `Meety:Observability:Profile` (default `Standard`; `Diagnostic` for development and test servers only) |
| `MEETY_LIVEKIT_WEBHOOKS`, `MEETY_LIVEKIT_WEBHOOK_URLS` | LiveKit's events to the app: `true` and `["http://${COMPOSE_PROJECT_NAME}-app:8080/system/livekit/webhook"]` (defaults `false`, `[]`) |
| `MEETY_LIVEKIT_PROMETHEUS_PORT` | LiveKit's Prometheus metrics port inside the container networks (default `0`, off; never publish it) |
| `MEETY_OBSERVABILITY_BIND`, `MEETY_GRAFANA_PORT`, `MEETY_PROMETHEUS_PORT`, `MEETY_LOKI_PORT`, `MEETY_TEMPO_PORT`, `MEETY_ALLOY_PORT`, `MEETY_OTLP_GRPC_PORT`, `MEETY_OTLP_HTTP_PORT` | Grafana stack only: host interface (default `127.0.0.1`) and ports (defaults 3000, 9090, 3100, 3200, 12345, 4317, 4318) |
| `MEETY_GRAFANA_ADMIN_USER`, `MEETY_GRAFANA_ADMIN_PASSWORD`, `MEETY_GRAFANA_ROOT_URL` | Grafana stack only: Grafana's administrator (default `admin` / `admin`: change it anywhere but your own computer) and its address |
| `MEETY_OBSERVABILITY_ENVIRONMENT`, `MEETY_METRICS_RETENTION` | Grafana stack only: `deployment.environment.name` on the telemetry (default `development`) and how long Prometheus keeps metrics (default `7d`) |
| `MEETY_ALLOY_IMAGE`, `MEETY_LOKI_IMAGE`, `MEETY_TEMPO_IMAGE`, `MEETY_PROMETHEUS_IMAGE`, `MEETY_GRAFANA_IMAGE`, `MEETY_SOCKET_PROXY_IMAGE` | Grafana stack only: pinned images (Alloy v1.19.2, Loki 3.7.8, Tempo 3.0.3, Prometheus v3.14.0, Grafana 13.2.1, and the Docker API proxy Alloy reads container logs through, wollomatic/socket-proxy 1.14.0) |

Required variables use `${NAME:?message}`: Compose stops with a clear error
when one is missing. Compose resolves every variable in the file, also for
services it does not start.

## Telemetry

The server exports logs, traces and metrics over OpenTelemetry (OTLP) when an
endpoint is set, and nothing otherwise; the deployment examples leave it off.
It uses the standard OpenTelemetry variables (the last two rows are console
logging, which works without export):

| Variable | Compose variable | Purpose |
| --- | --- | --- |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | `MEETY_OTLP_ENDPOINT` | Collector endpoint; empty = no export, no telemetry pipeline |
| `OTEL_EXPORTER_OTLP_PROTOCOL` | `MEETY_OTLP_PROTOCOL` | `grpc` (default, port 4317) or `http/protobuf` (port 4318) |
| `OTEL_EXPORTER_OTLP_HEADERS` | `MEETY_OTLP_HEADERS` | Headers for the collector, such as an authorization header (a secret) |
| `OTEL_SERVICE_NAME` | `MEETY_OTLP_SERVICE_NAME` | Service name (default `meety`); the version is added |
| `OTEL_SDK_DISABLED` | — | `true` turns export off even with an endpoint |
| `OTEL_EXPORTER_OTLP_TIMEOUT` | — | Export timeout in milliseconds (default here 3000, so an unreachable collector cannot delay shutdown long) |
| `OTEL_TRACES_SAMPLER`, `OTEL_TRACES_SAMPLER_ARG` | — | Trace sampling; default all. For example `parentbased_traceidratio` and `0.1` |
| `OTEL_RESOURCE_ATTRIBUTES` | — | Extra resource attributes, for example `k8s.namespace.name=meety` |
| `Logging__Console__FormatterName` | — | `json` for JSON console logs (log collectors); default plain text |
| `Logging__LogLevel__Meety.Server.Requests` | — | The one-line request log (default Information); `Warning` turns it off |

How much the server observes is set apart from where telemetry goes:

| Setting | Default | Purpose |
| --- | --- | --- |
| `Meety:Observability:Profile` | `Standard` | `Standard` for production (keep it there: [in production](observability.md#in-production)); `Diagnostic` adds Debug decision logs and browser reports, and joins each participant's browser reports and LiveKit events into the trace of their join ([profiles](observability.md#profiles)) |
| `Meety:Observability:LiveKitWebhooks` | `false` | Accept LiveKit's room and participant events at `/system/livekit/webhook`; LiveKit must be configured to send them, from inside the deployment, not through a public route ([LiveKit's view](observability.md#livekits-view)) |

Per-signal endpoints (`OTEL_EXPORTER_OTLP_TRACES_ENDPOINT` and so on) work too.
In Kubernetes, add the variables to the app container in an overlay.
Requests never wait for the collector: an unreachable one only loses telemetry.

What is exported, the metrics and the privacy rules:
[observability.md](observability.md).

## Generating LiveKit credentials

```sh
docker run --rm livekit/livekit-server:v1.13.11 generate-keys
```

Put the key and secret into `.env` (`chmod 600 .env`). Changing them requires
restarting both `app` and `livekit`, and ends active meetings.
