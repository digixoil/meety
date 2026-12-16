# Developer Guide

How to set up a machine, run Meety from source, debug it and run its tests:
on Windows, WSL 2, Linux and macOS, from the command line, Visual Studio,
VS Code or Rider. Reference material lives elsewhere: commands, conventions
and releases in [development.md](development.md), what each test layer covers
in [testing.md](testing.md), the design in [architecture.md](architecture.md),
every setting in [configuration.md](configuration.md).

## Contents

- [1. The pieces](#1-the-pieces)
- [2. Required tools](#2-required-tools)
  - [Every environment](#every-environment)
  - [Windows](#windows)
  - [WSL 2](#wsl-2)
  - [Linux](#linux)
  - [macOS](#macos)
  - [Editors and IDEs](#editors-and-ides)
  - [Node.js versions](#nodejs-versions)
- [3. First setup](#3-first-setup)
- [4. Ways to run](#4-ways-to-run)
  - [A. Development stack (Aspire)](#a-development-stack-aspire)
  - [B. By hand: LiveKit, server and Vite](#b-by-hand-livekit-server-and-vite)
  - [C. Full stack in Docker](#c-full-stack-in-docker)
  - [D. Behind Traefik with HTTPS](#d-behind-traefik-with-https)
- [5. The media address](#5-the-media-address)
- [6. Debugging](#6-debugging)
  - [Server](#server)
  - [Web client](#web-client)
  - [LiveKit and media](#livekit-and-media)
  - [Logs, traces and metrics](#logs-traces-and-metrics)
  - [Calling the API by hand](#calling-the-api-by-hand)
- [7. Testing](#7-testing)
  - [What to run when](#what-to-run-when)
  - [.NET tests](#net-tests)
  - [Web client tests](#web-client-tests)
  - [End-to-end tests](#end-to-end-tests)
  - [Stack, deployment and TURN checks](#stack-deployment-and-turn-checks)
- [8. Troubleshooting](#8-troubleshooting)
- [9. Before you push](#9-before-you-push)

## 1. The pieces

| Piece | Source | Runs as | Address in development |
| --- | --- | --- | --- |
| Server (API, identity, health; serves the built web client in production) | `src/Meety.Server` | .NET process or container | `http://127.0.0.1:8080` |
| Web client | `src/Meety.Web` | Vite dev server (hot reload) | `http://127.0.0.1:5173`, forwards `/api`, `/health`, `/system`, `/integration` to the server |
| LiveKit (media server) | pinned image `livekit/livekit-server` | container | signaling `ws://127.0.0.1:7880`; media 7881/tcp, 7882/udp |
| Development stack | `src/Meety.AppHost` | Aspire AppHost | dashboard `http://localhost:17300` |

In development the browser opens Vite at **`http://127.0.0.1:5173`**, exactly
that (not `localhost`): the server accepts state-changing calls only from
the origin in `Meety:PublicBaseUrl`. The server alone answers 404 on `/`
until the web client is built into its `wwwroot` (as in the image).

Four ways to run it, from the lightest:

| Way | Good for | Needs |
| --- | --- | --- |
| [A. Aspire stack](#a-development-stack-aspire) | Everyday work: one command, dashboard, debugger on the server | .NET, Node.js, Docker |
| [B. By hand](#b-by-hand-livekit-server-and-vite) | The same without Aspire; full control of each process | .NET, Node.js, Docker, a shell for `set-local-ip.sh` |
| [C. Full stack in Docker](#c-full-stack-in-docker) | The production image locally; what `ci/e2e.sh` runs | Docker |
| [D. Behind Traefik](#d-behind-traefik-with-https) | HTTPS, TURN over TLS, routing as on a server | Docker, port 443 free |

## 2. Required tools

Linux and WSL 2 are the supported development environments: the pipelines
run there, and the tests are checked there. Windows without WSL and macOS
mostly work, with the notes below, but are not checked.

### Every environment

| Tool | Version | Needed for |
| --- | --- | --- |
| Git | current | the source; line endings are fixed by `.gitattributes` (scripts stay LF on Windows too) |
| .NET SDK | 10.0.100 or a later 10.0 feature band (`src/global.json`) | server, AppHost, .NET tests |
| Node.js with npm | 24 or later (`engines` in `package.json`; npm refuses older) | web client, its tests, end-to-end tests |
| Docker with Compose v2 | current | LiveKit, the full stack, image builds, contract and end-to-end tests |
| Docker buildx | current (part of Docker Desktop, in WSL while it runs; on Linux `docker-buildx-plugin`) | LiveKit's webhooks and metrics in the Aspire stack ([observability](observability.md#while-developing-aspire-dashboard)); the stack runs without them otherwise |

Optional:

| Tool | Needed for |
| --- | --- |
| Aspire CLI (`dotnet tool install --global aspire.cli`) | `aspire run/start/stop/ps/logs` from the repository root; without it, `dotnet dnx aspire.cli@17.0.1 -- <command>` runs the same once |
| Playwright Chromium (`cd src/Meety.E2E && npx playwright install --with-deps chromium`) | end-to-end tests with a browser on your own machine (`ci/e2e.sh` brings its own in a container) |
| Python 3 | `deploy/compose/verify.sh`, `set-turn-scope.sh`, `ci/turn-check.sh`, `ci/observability-check.sh`, release scripts |
| `curl`, `openssl` | `verify.sh`, `ci/e2e.sh`, `ci/apphost-check.sh`, API calls by hand |
| `kubectl` and `kubeconform` (or the `alpine/k8s` image) | `ci/kubernetes-check.sh` |
| ShellCheck | `ci/turn-check.sh` checks its scripts with it when present |

The first build of `src/Meety.AppHost` downloads the Aspire orchestrator and
dashboard (about 380 MB, into `~/.aspire`) unless the Aspire CLI is installed.
CI builds skip the download.

### Windows

- .NET SDK 10, Node.js 24 (see [Node.js versions](#nodejs-versions)), Git for
  Windows, Docker Desktop (WSL 2 back end).
- The Aspire stack, the server, the web client and the .NET and web tests run
  natively in PowerShell or the IDE.
- The scripts under `ci/` and `deploy/` are Bash: run them in WSL 2 (with
  Docker Desktop's WSL integration on). Git Bash may work but is not tested.
- Windows Firewall may ask to allow Docker Desktop on private networks; allow
  it, or media from other devices cannot reach LiveKit.
- Port 80 is often taken by Windows itself (HTTP.sys, process "System"): the
  Traefik preset uses 8088 for its HTTP redirect.

### WSL 2

- Inside the distribution: .NET SDK 10, Node.js 24, Git; Docker from Docker
  Desktop's WSL integration or Docker Engine installed in WSL.
- Keep the checkout in the Linux file system (for example `~/src/meety`), not
  under `/mnt/c`: builds, `npm ci` and file watching are many times faster.
- Everything runs here, including all scripts. Browsers can run on Windows:
  `127.0.0.1:5173` is forwarded from WSL to Windows.
- The media address must be one the browser can reach: see
  [The media address](#5-the-media-address).

### Linux

- .NET SDK 10 (Microsoft packages or the install script), Node.js 24, Git,
  Docker Engine with the Compose plugin; add your user to the `docker` group.
- A firewall (ufw, firewalld) must allow 7881/tcp and 7882/udp for devices
  other than this machine.

### macOS

- .NET SDK 10, Node.js 24 (Homebrew or a version manager), Git, Docker
  Desktop.
- Not tested regularly; the scripts and the Aspire stack are written for it
  (`set-local-ip.sh` and the AppHost find the default interface's address).

### Editors and IDEs

| IDE | Install | Run and debug |
| --- | --- | --- |
| Visual Studio 2026 (Windows) | workload "ASP.NET and web development" | startup project `Meety.AppHost`, a profile from the drop-down, F5 |
| VS Code (all platforms) | the recommended extensions (`.vscode/extensions.json`): C# Dev Kit, Aspire, ESLint, Prettier | Run and Debug: "Meety", "Meety: integration API", "Meety: limits", "Web client (Chrome)" |
| JetBrains Rider | a version with .NET 10 support and the Aspire plugin | run configuration of `Meety.AppHost` with a launch profile |
| Command line | — | [Ways to run](#4-ways-to-run) |

Open `src/Meety.slnx` in Visual Studio and Rider; open the repository root in
VS Code. Formatting follows `.editorconfig` (C#) and Prettier (web client).

### Node.js versions

Meety needs Node.js 24 or later; the AppHost checks it before starting
anything. To see and switch the version:

| Tool | Check | Switch to 24 |
| --- | --- | --- |
| none | `node --version` | install Node.js 24 LTS from nodejs.org |
| nvm-windows | `nvm list` | `nvm install 24` and `nvm use 24` (administrator terminal) |
| nvm (Linux, macOS, WSL) | `nvm ls` | `nvm install 24` and `nvm alias default 24` |
| fnm | `fnm list` | `fnm install 24` and `fnm default 24` |
| Volta | `volta list` | `volta install node@24` |

`where.exe node` (Windows) or `command -v node` shows which installation is
used. Open a new terminal, and restart the IDE, after switching.

## 3. First setup

```sh
git clone https://github.com/russlank/meety.git
cd meety
cd src && dotnet restore Meety.slnx && cd ..
cd src/Meety.Web && npm ci && cd ../..
cd src/Meety.E2E && npm ci && cd ../..        # only for end-to-end tests
```

Development settings need nothing else: `src/Meety.Server/appsettings.Development.json`
holds a LiveKit key pair for this machine only (the server refuses it outside
Development). Never commit a `.env` file or real secrets.

## 4. Ways to run

### A. Development stack (Aspire)

`src/Meety.AppHost` starts LiveKit in a container and the server and Vite as
native processes, in order, with matching settings and a dashboard for state,
logs, traces and metrics. It is optional: nothing else depends on it.

```sh
dotnet run --project src/Meety.AppHost            # from the repository root
# or with the Aspire CLI (aspire.config.json points at the AppHost):
aspire run                                         # foreground; Ctrl+C stops everything
aspire start                                       # in the background
aspire stop
```

Then open `http://127.0.0.1:5173` (Meety) and `http://localhost:17300`
(dashboard). In the dashboard, the `web` link opens Meety; the `server` link
opens the API reference with the `meety-integration` profile, otherwise the
server's version (the server's root has no page in development). The AppHost installs the web client's packages itself (the
`web-installer` resource) before Vite starts.

| Resource | Runs as | Address |
| --- | --- | --- |
| `livekit` | container, pinned image | `ws://127.0.0.1:7880`; media 7881/tcp and 7882/udp on all interfaces |
| `server` | `Meety.Server` (Development) | `http://127.0.0.1:8080` |
| `web-installer`, `web` | `npm install`, then `npm run dev` (Vite) | `http://127.0.0.1:5173` |

Ports are fixed: the origin check needs exactly `http://127.0.0.1:5173`, and
LiveKit advertises its media ports to browsers. Each resource starts once the
one before it is healthy. The server's readiness follows LiveKit: stopping
LiveKit in the dashboard turns the server not-ready, starting it again
recovers without a server restart.

**Profiles** (`aspire run --launch-profile <name>`, or the IDE's drop-down):

| Profile | Adds |
| --- | --- |
| `meety` (default) | Instant meetings, Development settings |
| `meety-integration` | Planning, the integration API and its reference page (`/integration/reference`), with a signing secret and an API key generated once per machine; `aspire secret list` shows them |
| `meety-limits` | A creation code (`dev-creation-code`), at most 2 active meetings and 2 participants, short room timeouts |

**Settings** live in `src/Meety.AppHost/appsettings.json`. Override them per
machine with user secrets (`dotnet user-secrets --project src/Meety.AppHost set <key> <value>`)
or environment variables (`LiveKit__LogLevel=debug`):

| Key | Purpose |
| --- | --- |
| `LiveKit:MediaAddress` | LAN IPv4 address LiveKit advertises for media (default: detected) |
| `LiveKit:LogLevel` | LiveKit log level (default `info`) |
| `LiveKit:Room:MaxParticipants`, `EmptyTimeoutSeconds`, `DepartureTimeoutSeconds` | Room limits (defaults 10, 300, 60) |
| `Server:<setting>` | Passed to the server: `Server:Meety:Abuse:MaxActiveRooms` becomes `Meety__Abuse__MaxActiveRooms` |

The LiveKit key pair comes from the server's Development settings, so the
two always agree.

**Code changes.** Vite reloads the web client on save. For server changes,
run **Rebuild** on `server` in the dashboard (or
`aspire resource server rebuild`); **Restart** does not recompile. Under an
IDE debugger, hot reload applies small changes in place.

**Without the dashboard:** `aspire ps` (state), `aspire logs server`,
`aspire otel traces server`, `aspire resource livekit stop|start`.

Stopping the AppHost (Ctrl+C, `aspire stop`, ending the IDE session) removes
the container and stops the processes. The launch profiles turn off Aspire's
usage telemetry and version check.

### B. By hand: LiveKit, server and Vite

The same three pieces, each in its own terminal opened at the repository root
(Bash; on Windows, step 1 in WSL):

```sh
# 1. LiveKit with this machine's media address
cd deploy/compose && cp presets/local-debug.env.example .env && ./set-local-ip.sh
docker compose up -d livekit

# 2. Server, Development settings (http://127.0.0.1:8080)
cd src && dotnet run --project Meety.Server        # or: dotnet watch --project Meety.Server

# 3. Web client with hot reload (http://127.0.0.1:5173)
cd src/Meety.Web && npm run dev
```

The preset's LiveKit key pair matches `appsettings.Development.json`. Steps 2
and 3 run natively on Windows; `Meety.Server`'s launch profile does the same
from an IDE. Stop LiveKit with `docker compose down` in `deploy/compose`.

### C. Full stack in Docker

The production image built from your checkout, with LiveKit:

```sh
cd deploy/compose
cp presets/local-full.env.example .env && ./set-local-ip.sh
docker compose up -d --build --wait
./verify.sh                                         # health, headers, media, API flow
```

Open `http://127.0.0.1:8080`. Settings come from `.env`
([configuration.md](configuration.md#stack-settings-docker-compose)).
`docker compose down` stops it; `down -v` also removes the key ring volume.

With Grafana, Loki, Tempo and Prometheus next to it (no Aspire): the preset
`local-observability` instead of `local-full`, then Grafana on
`http://127.0.0.1:3000` ([observability.md](observability.md#grafana-stack-docker-compose)).

### D. Behind Traefik with HTTPS

`presets/local-traefik.env.example` routes `meet.localhost`,
`rtc.localhost` and `turn.localhost` through the bundled Traefik with a
self-signed certificate (port 443 must be free). Steps and caveats:
[deployment.md](deployment.md#local-full-stack-behind-traefik).

Phones and other devices need HTTPS with a certificate they trust for camera
access, and a host name they can resolve; test them against a server
scenario ([deployment.md](deployment.md#server-scenarios)).

## 5. The media address

Browsers never send WebRTC media to `127.0.0.1`, so LiveKit advertises a LAN
address of this machine. The AppHost and `set-local-ip.sh` detect it:

| Platform | Detected address |
| --- | --- |
| Windows, macOS, Linux with Docker Engine | The interface with a default gateway |
| WSL 2 with Docker Desktop (NAT networking) | Windows' LAN address, asked from `powershell.exe` |
| WSL 2 in mirrored networking, Docker Engine inside WSL, VPNs, several adapters | May pick the wrong one: set it |

Set it for the AppHost with
`dotnet user-secrets --project src/Meety.AppHost set LiveKit:MediaAddress <address>`,
for Compose with `./set-local-ip.sh <address>`. A loopback or invalid address
stops the AppHost with a one-line message. When the network changes (another
Wi-Fi, a VPN), restart the stack. The symptom of a wrong address: joining
works, then the meeting drops after a few seconds without media.

## 6. Debugging

### Server

| Setup | How |
| --- | --- |
| Aspire stack from Visual Studio, Rider or VS Code | Start the AppHost with debugging (F5): the server runs under the debugger; breakpoints in `Meety.Server` hit |
| Aspire stack from the command line | Attach to the `Meety.Server` process: Visual Studio "Debug > Attach to Process", Rider "Run > Attach to Process", VS Code ".NET: Attach to a .NET process" |
| By hand | Start `Meety.Server` from the IDE (launch profile `Meety.Server`), or `dotnet watch` for hot reload without a debugger |

Useful places: `Program.cs` (the pipeline), `Conferences/RoomCreationCoordinator.cs`
(every room creation), `Media/LiveKitRooms.cs` (every LiveKit call),
`Hosting/HostingLog.cs` (all log messages with event ids). Settings errors
stop the server at start with a message naming each key. Every API request
writes one line with its route template, status, duration and trace id
(`Meety.Server.Requests`); raw paths are never logged, since they carry
invitation keys ([observability.md](observability.md#logs)).

### Web client

- Browser developer tools: Vite serves source maps, so `src/Meety.Web/src/**`
  appears under Sources with breakpoints; the React Developer Tools extension
  shows components and state.
- VS Code: start the stack, then the launch configuration
  "Web client (Chrome)": breakpoints in `.ts`/`.tsx` files hit in the editor.
- Media: `chrome://webrtc-internals` (Edge: `edge://webrtc-internals`) shows
  ICE candidates, selected pairs and bitrates of a running meeting.
- Devices without a camera: Chromium's
  `--use-fake-device-for-media-stream` gives a test pattern and tone.

`livekitSession.ts` owns every track and device; the meeting screen only
renders its snapshot ([architecture.md](architecture.md#web-client-and-media)).

### LiveKit and media

- Logs: the dashboard (`livekit`), `aspire logs livekit`, or
  `docker compose logs -f livekit`. More detail: `LiveKit:LogLevel` `debug`
  (AppHost) or `MEETY_LIVEKIT_LOG_LEVEL=debug` (Compose).
- `removing participant without connection` with `requestsReceived: 0`:
  media never arrived; see [The media address](#5-the-media-address).
- Simulate an outage: stop `livekit` (dashboard, `aspire resource livekit stop`,
  `docker compose stop livekit`); `/health/ready` turns 503, starting
  LiveKit again recovers.

### Logs, traces and metrics

- Aspire stack: the dashboard shows console logs, structured logs, traces
  and metrics of the server, the browsers and LiveKit. The server runs with
  the Diagnostic profile: open a join's trace to follow one person's whole
  participation (connecting, devices, reconnections, LiveKit's events,
  leaving and why), and filter the structured logs at Debug for the server's
  decisions. What each operation emits, workflows to try and the limits:
  [observability.md](observability.md).
- Grafana stack (stack C with the `local-observability` preset): the same
  telemetry in Grafana with Loki, Tempo and Prometheus, kept across
  restarts, plus LiveKit's logs and metrics and a Meety dashboard
  ([observability.md](observability.md#grafana-stack-docker-compose)).
- Stack B: set `Meety__Observability__Profile=Diagnostic` for the server and
  point `OTEL_EXPORTER_OTLP_ENDPOINT` at any OTLP receiver, for example the
  standalone dashboard
  (`docker run --rm -p 18888:18888 -p 4317:18889 -e ASPIRE_DASHBOARD_UNSECURED_ALLOW_ANONYMOUS=true mcr.microsoft.com/dotnet/aspire-dashboard`,
  endpoint `http://127.0.0.1:4317`, UI on port 18888).
- Any other setup: set `OTEL_EXPORTER_OTLP_ENDPOINT` to a collector
  ([configuration.md](configuration.md#telemetry)); without it nothing is
  exported.
- Error answers (ProblemDetails) carry a `traceId`; search for it in the
  dashboard or the logs.

### Calling the API by hand

State-changing calls need the development origin and the identity cookie:

```sh
o=http://127.0.0.1:5173; jar=$(mktemp)
curl -s -c "$jar" -b "$jar" -H "Origin: $o" -H 'Content-Type: application/json' \
  -X PUT -d '{"displayName":"Dev"}' "$o/api/identity"
curl -s -c "$jar" -b "$jar" -H "Origin: $o" -X POST "$o/api/conferences"   # {"key": ...}
curl -s "$o/health/ready"; curl -s "$o/system/component-identity"
```

The integration API (profile `meety-integration`): the reference page at
`http://127.0.0.1:5173/integration/reference` sends test requests with a key
you type; get the key with `aspire secret list`
([integration-api.md](integration-api.md)).

## 7. Testing

### What to run when

| You changed | Run |
| --- | --- |
| Server code | `ci/gates.sh dotnet` (or the affected test class while working) |
| Web client code | `ci/gates.sh web` (or `npm test -- <file>` while working) |
| Anything user-visible, media, devices, routing | also `ci/e2e.sh` |
| `deploy/compose/` | `sh ci/compose-check.sh`; for media or TURN also `ci/turn-check.sh` |
| `deploy/kubernetes/` | `sh ci/kubernetes-check.sh` |
| `src/Meety.AppHost/` | `ci/apphost-check.sh` |
| Telemetry, or the Grafana stack (`compose.observability.yaml`, `deploy/compose/observability/`) | `ci/observability-check.sh` |
| Before a release | everything above, then [manual-testing.md](manual-testing.md) |

`ci/gates.sh` with no argument runs all gates as CI does. What each layer
covers: [testing.md](testing.md#layers).

### .NET tests

```sh
cd src
dotnet test --solution Meety.slnx                                   # everything
dotnet test --project Meety.UnitTests                               # one project
dotnet test --project Meety.UnitTests --filter-class "*RoomCreationCoordinatorTests"
dotnet test --project Meety.IntegrationTests --filter-method "*Telemetry*"
```

- Test runner: Microsoft.Testing.Platform with xUnit v3 (`src/global.json`);
  a run in which no test ran fails. In Visual Studio and Rider use the Test
  Explorer; in VS Code the C# Dev Kit's Testing view.
- The LiveKit contract tests start the pinned LiveKit with Testcontainers
  when Docker runs, and are skipped without it (they fail in CI instead). To
  use a running LiveKit, see [testing.md](testing.md#running).
- The OpenAPI contract snapshot: after an intended change,
  `MEETY_UPDATE_SNAPSHOTS=1 dotnet test --project Meety.IntegrationTests --filter-class "*IntegrationReferenceTests"`,
  then review the diff of `doc/api/integration-openapi-v1.json`.
  `ApiCompatibilityTests` compares it with the last release and fails on a
  change that could break an application. Before 1.0.0 such a change is allowed
  if it is wanted: name it in the `Announced` list of this test and at the top
  of the release in the changelog.
- Formatting: `dotnet format Meety.slnx` fixes, `--verify-no-changes` checks.

### Web client tests

```sh
cd src/Meety.Web
npm test                                   # all (Vitest, jsdom)
npm test -- src/meeting/livekitSession.test.ts
npm test -- -t "camera switch"             # by test name
npm run test:watch                         # rerun on save
npm run gates                              # format, lint, typecheck, tests, build
npm run format                             # fix formatting
```

The LiveKit SDK is replaced by a stand-in in these tests; real media is
covered by the end-to-end tests.

### End-to-end tests

**Against the production stack in Docker** (as before a release; needs only
Docker and Node.js; on Windows in WSL):

```sh
ci/e2e.sh                       # builds the image, starts the stack, runs everything, removes it
ci/e2e.sh -g S07                # tests whose name contains S07
ci/e2e.sh tests/scheduled.spec.ts
MEETY_E2E_KEEP_STACK=1 ci/e2e.sh -g S07   # keep the stack for a look afterwards
```

It sets short room timeouts, a 3-person cap, a test meeting key and an
integration key, and after a full run stops and starts LiveKit to check
recovery.

**Against the Aspire stack** (faster while working; a browser on your
machine):

```sh
cd src/Meety.E2E && npx playwright install --with-deps chromium     # once
# raise the per-address rate limits (all test browsers share one address), once:
dotnet user-secrets --project src/Meety.AppHost set Server:Meety:Abuse:CreatePerMinute 1000
dotnet user-secrets --project src/Meety.AppHost set Server:Meety:Abuse:JoinPerMinute 1000
dotnet user-secrets --project src/Meety.AppHost set Server:Meety:Abuse:IdentityPerMinute 1000
aspire start --launch-profile meety-integration
MEETY_E2E_BASE_URL=http://127.0.0.1:5173 \
MEETY_E2E_INTEGRATION_KEY="$(aspire secret get Parameters:integration-api-key)" \
  npx playwright test                         # in src/Meety.E2E; -g, --headed, --ui, --debug work
```

PowerShell: `$env:MEETY_E2E_BASE_URL = "http://127.0.0.1:5173"` and so on.
Tests that need the short timeouts or the test meeting key of `ci/e2e.sh`
skip themselves. Afterwards remove the three keys with
`dotnet user-secrets --project src/Meety.AppHost remove <key>` (`clear`
removes every override).

Failures keep a trace: `npx playwright show-trace <test-results/…/trace.zip>`.

### Stack, deployment and TURN checks

| Command | Checks | Needs |
| --- | --- | --- |
| `ci/apphost-check.sh` | The Aspire stack end to end: meeting, origin check, LiveKit stop and recovery, server restart, traces without keys, cleanup. `MEETY_APPHOST_CHECK_BROWSER=1` adds audio and video between two browsers | Docker, .NET, Node.js |
| `sh ci/compose-check.sh` | Compose files and every preset render; required secrets enforced | Docker |
| `sh ci/kubernetes-check.sh` | The Kubernetes example renders and validates | kubectl and kubeconform, or `docker run --rm -v "$PWD":/w -w /w alpine/k8s:1.35.0 sh ci/kubernetes-check.sh` |
| `ci/turn-check.sh` | TURN levels and media over TURN | Docker, port 443 free; `generator` part without Docker |
| `deploy/compose/verify.sh` | A running Compose stack from its host | `curl`, `openssl`, Python 3 |

Documentation pictures, the test lab and the manual release checks:
[testing.md](testing.md#running), [manual-testing.md](manual-testing.md).

## 8. Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| "Node.js … is too old", or `web-installer` exits with code 1 | Node.js older than 24: [switch](#nodejs-versions), open a new terminal |
| "LiveKit's webhooks and metrics are not wired: Docker buildx is not installed" | In WSL with Docker Desktop: start Docker Desktop (its integration links buildx and Compose into WSL only while it runs). Native Linux engine: install `docker-buildx-plugin`. Then start again; the stack works without it, minus LiveKit's events and metrics |
| `docker: unknown command: docker compose` in WSL | Docker Desktop is not running: its Compose plugin in WSL is a link into it. Start Docker Desktop, or install `docker-compose-plugin` for a native engine |
| `livekit` FailedToStart, "port is already allocated" | Another LiveKit (often the Compose one) holds 7880–7882: `docker compose down` in `deploy/compose` |
| Resources wait for ever, "Ensure that Docker is running" | Start Docker Desktop or the Docker service |
| `ci/e2e.sh`: "ports are not available" for 8080 or 7880–7882 | Another stack holds them, for example the Aspire stack (also one started from Windows while you work in WSL). Stop it, or move the test stack: `MEETY_APP_PORT=18080 MEETY_PUBLIC_BASE_URL=http://127.0.0.1:18080 MEETY_LIVEKIT_HTTP_PORT=17880 MEETY_LIVEKIT_PUBLIC_URL=ws://127.0.0.1:17880 MEETY_RTC_TCP_PORT=17881 MEETY_RTC_UDP_PORT=17882 ci/e2e.sh` |
| `http://127.0.0.1:8080/` answers 404 in development | Expected: the web client is on `http://127.0.0.1:5173` |
| 403 on starting a meeting | The page is not on the configured origin: use `http://127.0.0.1:5173` (stack A, B) or `http://127.0.0.1:8080` (C), not `localhost` |
| 429 in tests | Per-address rate limits: raise them as in [End-to-end tests](#end-to-end-tests) |
| Joining works, then the meeting drops after a few seconds | Wrong media address or a firewall: [The media address](#5-the-media-address) |
| Server change has no effect | Restart does not rebuild: use **Rebuild** on `server` |
| "Could not find this machine's LAN IPv4 address" | Set `LiveKit:MediaAddress` |
| Contract tests skipped | Docker is not running |
| `ci/*.sh` fails on Windows with `\r` errors | Run the scripts in WSL; a checkout made with `core.autocrlf=true` before `.gitattributes` may need `git add --renormalize .` |
| Camera works on this computer but not on a phone | Phones need HTTPS: use a server scenario |

More problems and their causes: [journal.md](journal.md); deployment
problems: [deployment.md](deployment.md#troubleshooting).

## 9. Before you push

1. `ci/gates.sh` passes (and the checks in [What to run when](#what-to-run-when)).
2. Tests for new behaviour, including failure paths ([testing.md](testing.md#conventions)).
3. Documentation and the *Unreleased* section of `CHANGELOG.md` updated in the
   same change; new settings in every place listed in
   [development.md](development.md#conventions).
4. No secrets, `.env` files, meeting links or names in commits.

See also [CONTRIBUTING.md](../CONTRIBUTING.md).
