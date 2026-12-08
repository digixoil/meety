# Development

## Prerequisites

| Tool | Version | Used for |
| --- | --- | --- |
| .NET SDK | 10.0.1xx or later 10.0 (see `src/global.json`) | server and tests |
| Node.js | 24 LTS or later (`engines` in `package.json`) | web client |
| Docker with Compose v2 | current | LiveKit locally, image builds, full stack |

The development stack below also needs the Aspire bundle (orchestrator and
dashboard, about 380 MB in `~/.aspire`). The first build of `Meety.AppHost`
fetches it when no `aspire` CLI is installed; CI builds skip it.

## Development stack (Aspire)

`src/Meety.AppHost` starts the whole development stack with one command:
LiveKit in a container, the server and the Vite dev server as native processes,
in the right order, with matching settings and a dashboard for logs, traces and
metrics. It is optional: the [manual workflow](#manual-first-run) still works,
and nothing else in the solution depends on the AppHost.

```sh
dotnet run --project src/Meety.AppHost            # from the repository root
# or, with the Aspire CLI (aspire.config.json points at the AppHost):
aspire run                                         # foreground
aspire start / aspire stop                         # detached
```

Then open `http://127.0.0.1:5173` (Meety) and `http://localhost:17300`
(dashboard). Run `npm ci` in `src/Meety.Web` once before the first start.

| Resource | Runs as | Address |
| --- | --- | --- |
| `livekit` | container, pinned image | `ws://127.0.0.1:7880`; media 7881/tcp and 7882/udp on all interfaces |
| `server` | `dotnet run` of `Meety.Server` (Development) | `http://127.0.0.1:8080` |
| `web` | `npm run dev` (Vite) | `http://127.0.0.1:5173` |

Ports are fixed: the origin check needs exactly `http://127.0.0.1:5173`, and
LiveKit advertises its media ports to browsers. Each resource starts once the
one before it is healthy; the server's readiness follows LiveKit, so stopping
LiveKit in the dashboard turns the server not-ready and starting it again
recovers without a server restart.

**Profiles** (`--launch-profile <name>`, or the drop-down in the IDE):

| Profile | Adds |
| --- | --- |
| `meety` (default) | Instant meetings, Development settings |
| `meety-integration` | Planning, the integration API and its reference page (`/integration/reference`), with a generated signing secret and API key; read them with `aspire secret list` |
| `meety-limits` | A creation code (`dev-creation-code`), at most 2 active meetings and 2 participants, short room timeouts |

**Settings** live in `src/Meety.AppHost/appsettings.json`; override them per
machine with `dotnet user-secrets --project src/Meety.AppHost set <key> <value>`
or environment variables:

| Key | Purpose |
| --- | --- |
| `LiveKit:MediaAddress` | LAN IPv4 address LiveKit advertises for media (default: detected) |
| `LiveKit:LogLevel` | LiveKit log level (default `info`) |
| `LiveKit:Room:MaxParticipants`, `EmptyTimeoutSeconds`, `DepartureTimeoutSeconds` | Room limits (defaults 10, 300, 60) |
| `Server:<setting>` | Passed to the server, for example `Server:Meety:Abuse:MaxActiveRooms` |

The LiveKit key pair comes from `src/Meety.Server/appsettings.Development.json`,
so the server and LiveKit always agree. `ci/gates.sh` checks that the LiveKit
image tag matches the one in the deployment files.

**Media address.** Browsers never send WebRTC media to `127.0.0.1`, so LiveKit
advertises a LAN address:

| Platform | Detected address |
| --- | --- |
| Windows, macOS, Linux with Docker Engine | The interface with a default gateway |
| WSL 2 with Docker Desktop (NAT networking) | Windows' LAN address, asked from `powershell.exe` |
| WSL 2 in mirrored networking, Docker Engine inside WSL, VPNs, several adapters | May pick the wrong one: set `LiveKit:MediaAddress` |

A loopback or invalid address stops the AppHost with a one-line message.

**Code changes.** Vite reloads the web client on save. For server changes, use
the dashboard's **Rebuild** command on `server` (or
`aspire resource server rebuild`); **Restart** does not recompile. With an IDE
debugger attached, hot reload applies too.

**IDEs.**

- Visual Studio and Rider: set `Meety.AppHost` as the startup project and pick a
  profile.
- VS Code: install the recommended Aspire extension and use the launch
  configurations in `.vscode/launch.json`.
- CLI: as above; `aspire ps`, `aspire logs server`, `aspire otel traces server`
  show state, logs and traces without the dashboard.

**Troubleshooting.**

| Symptom | Cause |
| --- | --- |
| `livekit` FailedToStart, "port is already allocated" | Another LiveKit (for example the Compose one) uses 7880–7882: stop it |
| Resources stay waiting, "Ensure that Docker is running" | Start Docker |
| "Node.js … is too old" or `web-installer` exits with code 1 | Node.js older than the web client's `engines` (24): install or switch to Node.js 24, check with `node --version` in the same terminal |
| Video connects but no media arrives | Wrong media address: set `LiveKit:MediaAddress`; check the firewall allows 7881/tcp and 7882/udp |
| Phones on the LAN cannot join | The stack serves plain HTTP on loopback; use the `local-traefik` or `server` Compose presets ([deployment.md](deployment.md)) |

Stopping the AppHost (Ctrl+C, `aspire stop`, or ending the IDE session)
removes the container and stops the processes. The launch profiles turn off
Aspire's own usage telemetry and version check.

## Manual first run

```sh
# LiveKit for local development
cd deploy/compose && cp presets/local-debug.env.example .env && ./set-local-ip.sh && docker compose up -d livekit

# Server (http://127.0.0.1:8080), Development settings from appsettings.Development.json
cd ../../src && dotnet run --project Meety.Server

# Web client with hot reload (http://127.0.0.1:5173, proxies /api, /health, /system)
cd Meety.Web && npm ci && npm run dev
```

Open `http://127.0.0.1:5173` exactly (not `localhost`): state-changing API
calls must come from the origin in `Meety:PublicBaseUrl`, which is
`http://127.0.0.1:5173` in Development. The footer shows the server version once
the server is reachable.

## Everyday commands

| Task | Command |
| --- | --- |
| All gates (as CI) | `ci/gates.sh` |
| .NET only | `ci/gates.sh dotnet` or `cd src && dotnet test --solution Meety.slnx` |
| Web only | `ci/gates.sh web` or `cd src/Meety.Web && npm run gates` |
| Fix formatting | `cd src && dotnet format Meety.slnx`; `cd src/Meety.Web && npm run format` |
| Validate Compose files | `sh ci/compose-check.sh` |
| Validate the Kubernetes example | `sh ci/kubernetes-check.sh` (needs kubectl and kubeconform, or the `alpine/k8s` image) |
| TURN levels and media over TURN | `ci/turn-check.sh` (Docker; the browser part needs host port 443 free); `ci/turn-check.sh generator` without Docker |
| Development stack end to end | `ci/apphost-check.sh` (Docker; starts the stack, checks meetings, LiveKit recovery and traces, stops it). `MEETY_APPHOST_CHECK_BROWSER=1` adds a two-person media test |
| Build the image | `docker build -t meety:local .` |
| Full stack from source | see [deployment.md](deployment.md#local-full-stack) |

## Conventions

- Settings: strongly typed options bound from `Meety:*`, validated at startup.
  Add new keys to `MeetyOptions`, the validator, `appsettings.json`,
  `deploy/compose/compose.yaml`, `.env.example` and
  [configuration.md](configuration.md) in the same change.
- Logging: `[LoggerMessage]` methods in one catalog (`Hosting/HostingLog.cs`),
  event ids by area: 1000 hosting, 1100 API protections, 1200 identity, 1300
  conferences and room creation, 1400 LiveKit. Never log display names,
  invitation keys, tokens or secrets.
- Errors: ProblemDetails with `traceId`; never return exception messages.
- Versions: the product version lives only in `src/Directory.Build.props`;
  package versions only in `src/Directory.Packages.props`; lock files
  (`packages.lock.json`, `package-lock.json`) are committed and CI restores in
  locked mode. After changing a package, run `dotnet restore` and commit the
  updated lock files.
- Frontend: exact dependency versions (`save-exact`), TypeScript strict mode,
  no runtime requests to third-party origins.
- UI texts: the shortest wording that still says what to know or do. Labels
  name the thing, buttons the action, choices the option. No explaining what
  the screen shows, no reassurances. More detail only for errors (cause and
  what to do), privacy and access (who can join, what is kept or switched
  on) and non-obvious effects (a short hint under the field). Screen reader
  texts may be fuller; the user guide explains the rest.
- C#: nullable enabled, analyzers with warnings as errors, `Async` suffix and
  `CancellationToken` last.
- Names and comments: a name says what a thing means in the domain
  (`PlanScheduledMeeting`, `handleDeviceLost`, `NullIfBlank`), not only what
  kind of thing it is (`Sign`, `lost`, `Blank`); short names are fine in a
  small local scope. Comments explain what the code cannot: why (browser and
  SDK constraints, races after an `await`, privacy rules), ownership,
  preconditions and what a step must not do; not what the next line does. A
  long workflow gets one summary at its entry point, and the parts point to
  it. The terms used across code and docs: an *invitation key* (instant
  meeting) and a *scheduled link*; the *creation turn* (one start at a time
  counts and creates rooms); a *stop always wins* (a newer stop makes a start
  in flight stale); the session's *snapshot* (what the UI renders).

## Releasing

1. Set `VersionPrefix` in `src/Directory.Build.props` and clear `VersionSuffix`;
   move the *Unreleased* changelog entries under the new version, with known
   limitations. Check that the documentation matches the release (settings,
   screenshots: [testing.md](testing.md#running)). Set `MEETY_VERSION` in
   the server presets (`deploy/compose/.env.example`, `presets/server-*.env.example`)
   to the new version.
2. Merge to `main`; CI publishes the moving `dev` image.
3. Tag `v<version>` on that commit and push the tag. The tag pipeline checks
   that the tag equals the build version and publishes `X.Y.Z`, `X.Y`, `X`
   and `latest` to the project's build registry (a pre-release such
   as `v0.2.0-rc.1` publishes only its exact tag). No commit-SHA tags are
   published, so the registry keeps one image per release plus `dev`.
   Before the tag, pin the Docker Hub overview
   [deploy/dockerhub/README.md](../deploy/dockerhub/README.md) to the release:
   every link and the clone command, the version, tag table and
   `MEETY_VERSION`. `ci/dockerhub-readme-check.sh v<version>` checks it; the
   tag pipeline runs it before publishing anything and stops on a stale page.
4. The tag pipeline then copies the release to Docker Hub (`russlank/meety`)
   with the same tags, without rebuilding (`ci/dockerhub-copy.sh`), checks
   that both registries serve the same digest, and sets the Docker Hub
   overview from the README (`ci/dockerhub-overview.py`). Docker Hub gets no
   `dev` and no pre-releases. Edit the overview only in the repository: each
   release overwrites the page. To correct the page between releases, start
   a manual pipeline run on `main` (it changes only the overview, no image).
5. Last, the tag pipeline creates the GitHub release of the tag
   (`ci/github-release.py`), named `Meety X.Y.Z`, with the version's
   changelog section as its notes, relative links pointing at the tag, and
   the Docker Hub pull command when the image is there. Only the highest
   released version is marked latest; pre-releases are marked as such. Edit
   the notes only in `CHANGELOG.md`: a run updates an existing release. The
   step needs the CI secret `meety_github_release_token` (fine-grained token for the
   repository, "Contents: read and write"); to set a release by hand, or for
   tags from before this step:
   `GITHUB_TOKEN=... ci/github-release.py v0.1.0 v0.1.1` (`--dry-run` prints
   the notes and changes nothing).
6. Deploy the release image to a test server, run `deploy/compose/verify.sh`
   and the release checklist in [manual-testing.md](manual-testing.md).
7. Set `VersionSuffix` back to `dev` (and bump `VersionPrefix`) for the next cycle.

## CI

Woodpecker runs `.woodpecker/ci.yaml` (gates for .NET and web, Compose and
Kubernetes validation, the hardened TURN generator tests, image dry-run build) on every push, pull request and tag, and
`.woodpecker/publish.yaml` after it on `main` (tag `dev`), on `feature/*`
branches (tag `feature-<name>`: the branch name after `feature/`, lowercased,
other characters than letters, digits, `.`, `_` and `-` replaced by `-`; for
example `feature/pip` publishes `feature-pip`), on `fix/*` branches the same
way (`fix/turn-relay-scope` publishes `fix-turn-relay-scope`) and on `v*` tags (release
tags). Branch images go to the project registry only, never to Docker Hub;
each push moves its branch's tag. Delete a branch's tag from the registry
when the branch is merged or dropped. Other branches get the gates but no
image. The repository
needs the secrets `digixoil_registry_username` and `digixoil_registry_password`,
and for Docker Hub `dockerhub_username` and `dockerhub_token` (an access token
with the "Read, Write, Delete" scope, which changing the overview needs), and
for GitHub releases `meety_github_release_token`. A manual run publishes only
the Docker Hub overview. A failed overview update or GitHub release does not
fail the release; the image copy does.
The scripts in `ci/` contain all logic, so another CI provider only needs to
call them.
