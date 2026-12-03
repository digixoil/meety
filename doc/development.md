# Development

## Prerequisites

| Tool | Version | Used for |
| --- | --- | --- |
| .NET SDK | 10.0.1xx or later 10.0 (see `src/global.json`) | server and tests |
| Node.js | 24 LTS or later (`engines` in `package.json`) | web client |
| Docker with Compose v2 | current | LiveKit locally, image builds, full stack |

## First run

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
| Build the image | `docker build -t meety:local .` |
| Full stack from source | see [deployment.md](deployment.md#local-full-stack) |

## Conventions

- Settings: strongly typed options bound from `Meety:*`, validated at startup.
  Add new keys to `MeetyOptions`, the validator, `appsettings.json`,
  `deploy/compose/compose.yaml`, `.env.example` and
  [configuration.md](configuration.md) in the same change.
- Logging: `[LoggerMessage]` methods in per-area catalogs (`Hosting/HostingLog.cs`,
  event ids 1000-1099); never log display names, invitation keys, tokens or
  secrets.
- Errors: ProblemDetails with `traceId`; never return exception messages.
- Versions: the product version lives only in `src/Directory.Build.props`;
  package versions only in `src/Directory.Packages.props`; lock files
  (`packages.lock.json`, `package-lock.json`) are committed and CI restores in
  locked mode. After changing a package, run `dotnet restore` and commit the
  updated lock files.
- Frontend: exact dependency versions (`save-exact`), TypeScript strict mode,
  no runtime requests to third-party origins.
- C#: nullable enabled, analyzers with warnings as errors, `Async` suffix and
  `CancellationToken` last.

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
   and `latest` to `registry.digixoil.se/meety` (a pre-release such
   as `v0.2.0-rc.1` publishes only its exact tag). No commit-SHA tags are
   published, so the registry keeps one image per release plus `dev`.
4. Copy the release to Docker Hub (`russlank/meety`, manual for now) without
   rebuilding, so both registries serve the same digest:
   ```sh
   hub=docker.io/russlank/meety
   docker buildx imagetools create -t $hub:X.Y.Z -t $hub:X.Y -t $hub:X -t $hub:latest \
     registry.digixoil.se/meety:X.Y.Z
   ```
   A pre-release gets only its exact tag. Check that the digests match with
   `docker buildx imagetools inspect`. Then update the overview in
   [deploy/dockerhub/README.md](../deploy/dockerhub/README.md): every link
   and the clone command are pinned to the release tag, plus the version,
   tag table and digest. Paste it into the repository's overview on Docker Hub.
5. Deploy the release image to a test server, run `deploy/compose/verify.sh`
   and the release checklist in [manual-testing.md](manual-testing.md).
6. Set `VersionSuffix` back to `dev` (and bump `VersionPrefix`) for the next cycle.

## CI

Woodpecker runs `.woodpecker/ci.yaml` (gates for .NET and web, Compose
validation, image dry-run build) on every push, pull request and tag, and
`.woodpecker/publish.yaml` after it on `main` (tag `dev`) and `v*` tags
(release tags). The repository
needs the secrets `digixoil_registry_username` and `digixoil_registry_password`.
The scripts in `ci/` contain all logic, so another CI provider only needs to
call them.
