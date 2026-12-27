![Meety — Meet, simply.](https://raw.githubusercontent.com/russlank/meety/v0.5.1/doc/branding/banner/meety-banner-light.png)

**Meet, simply.**

Meety is a lightweight, self-hosted web application for temporary voice and video meetings. Pick a display name, start a meeting, share its link and connect. No accounts, no client installation, no database and no external communication service required.

Designed for small groups, friends and families who want to run their own communication infrastructure.

[Source code](https://github.com/russlank/meety) · [User guide](https://github.com/russlank/meety/blob/v0.5.1/doc/user-guide.md) · [Deployment guide](https://github.com/russlank/meety/blob/v0.5.1/doc/deployment.md) · [Changelog](https://github.com/russlank/meety/blob/v0.5.1/CHANGELOG.md)

![Meety meeting with two participants](https://raw.githubusercontent.com/russlank/meety/v0.5.1/doc/images/meeting.png)

*Screenshot from automated browser tests using simulated cameras with illustrated avatars.*

## Features

- Temporary meetings with randomly generated invitation links.
- Voice, video and screen sharing, with responsive grid, focus and full-screen views.
- Camera, microphone and screen capture require an explicit user action; participants can join with devices off.
- Automatic meeting expiration when everyone leaves, with a configurable grace period.
- Optional meeting-creation code, participant and meeting limits, and rate limiting.
- Self-hosted WebRTC media through LiveKit, with TCP and TURN fallback options.
- Light and dark themes; application assets and fonts served locally.
- Docker Compose deployment with an existing or bundled Traefik; a single-node Kubernetes/Kustomize example is also included.

## Image and version

This repository distributes the **Meety application container** (ASP.NET Core/.NET 10 and a React/TypeScript web client). LiveKit is a separate required container. A reverse proxy provides HTTPS, signaling and optional TURN/TLS routing for remote deployments.

```sh
docker pull russlank/meety:0.5.1
```

Version `0.5.1` is built for `linux/amd64` and `linux/arm64`; Docker picks the image for your host. The arm64 image has the same application files as the tested amd64 image, on .NET's arm64 base image, but has not been run on ARM hardware yet: reports are welcome in [GitHub Discussions](https://github.com/russlank/meety/discussions) or as an [issue](https://github.com/russlank/meety/issues). Since 0.5 the [integration API](https://github.com/russlank/meety/blob/v0.5.1/doc/integration-api.md) gives each application meetings of its own: it lets people in one connection at a time, with a personal link to Meety's page or with a client of its own built with a LiveKit SDK, and hears through signed notifications when someone comes or goes. Until Meety 1.0.0 a release may change this API; the changelog says so. Since 0.3 Meety has optional observability: OpenTelemetry export of logs, traces and metrics (off unless an endpoint is set), a request log with an outcome per request, a Diagnostic profile that takes reports from the browsers in a meeting and LiveKit's webhooks, and a Grafana stack for Docker Compose (see [observability](https://github.com/russlank/meety/blob/v0.5.1/doc/observability.md) and the [changelog](https://github.com/russlank/meety/blob/v0.5.1/CHANGELOG.md)). It keeps planned meetings, the integration API, the TURN security levels, server hardening, floating view, test meeting, device controls, full view and the Kubernetes example of earlier releases.

| Tag | Meaning |
| --- | --- |
| `0.5.1` | This exact release (recommended for deployments) |
| `0.5`, `0` | The newest release of that minor or major version |
| `latest` | The newest stable release |

Only releases are published here; there are no development or pre-release tags. Each release is copied from the project's build registry without rebuilding, so both serve the same digest. For reproducible deployments pin a release tag, or its digest, which `docker buildx imagetools inspect russlank/meety:0.5.1` prints:

```sh
docker pull russlank/meety@sha256:<digest>
```

The image carries OCI labels (version, source commit) and a build provenance attestation; the same command shows them. A running server reports its version and commit at `/system/component-identity`.

## Getting started

Use the Compose stack from the matching source tag. The application image alone is not a complete meeting server.

Requirements for a public installation: Linux x86-64, Docker Engine 28.1+ with Compose 2.36+, reachable media ports, suitable upload bandwidth and DNS names for the application, signaling and TURN. The deployment guide explains local testing, NAT, TLS and existing reverse proxies.

```sh
git clone --branch v0.5.1 --depth 1 https://github.com/russlank/meety.git
cd meety/deploy/compose
cp presets/server-standalone.env.example .env
chmod 600 .env
```

If you already operate Traefik, use `presets/server-edge.env.example` instead.

Generate unique LiveKit credentials:

```sh
docker run --rm livekit/livekit-server:v1.13.11 generate-keys
```

Edit `.env`. The presets name the project's own registry, so set the Docker Hub image explicitly:

```dotenv
MEETY_IMAGE=docker.io/russlank/meety
MEETY_VERSION=0.5.1
```

Set your actual domains and public URLs, LiveKit API key and secret, a strong meeting-creation code, and the trusted reverse-proxy subnet. For standalone Traefik, configure the ACME email. Follow the [configuration reference](https://github.com/russlank/meety/blob/v0.5.1/doc/configuration.md) before exposing the service.

Point the three DNS names at the host and open these ports in the firewall (and forward them through NAT):

| Port | Purpose | Standalone | Behind your Traefik |
| --- | --- | --- | --- |
| TCP 80, 443 | HTTPS, signaling, TURN over TLS, certificates | bundled Traefik | your Traefik |
| UDP 7882 | WebRTC media | yes | yes |
| TCP 7881 | Media when UDP is blocked | yes | yes |
| UDP 3478 | TURN for strict NATs | yes | yes |

The media ports go straight to LiveKit; they are not HTTP routes of the reverse proxy.

```sh
docker compose config --quiet
docker compose pull
docker compose up -d --wait
./verify.sh
```

Open your configured HTTPS meeting URL and test with another browser on a different network. Deployment checks alone do not prove that all media fallback paths work.

To upgrade, set the new `MEETY_VERSION` in `.env`, then `docker compose pull`, `docker compose up -d --wait` and `./verify.sh`. Read the changelog first: some releases add settings. Restarting only the application does not end active meetings; restarting LiveKit does.

For cluster deployments, see the [Kubernetes example](https://github.com/russlank/meety/tree/v0.5.1/deploy/kubernetes). It is an initial single-node media deployment example, not a high-availability solution.

## Privacy and limitations

Meety does not implement meeting recording, persistent meeting history or analytics. Media is encrypted in transit with WebRTC; **end-to-end media encryption is not implemented in v0.5.1**. The media server and web origin must be trusted. Network infrastructure may retain operational metadata.

Anyone who has a valid invitation link can join an active meeting. Display names are not verified identities. There are no accounts, waiting rooms, moderators, persistent chat or participant removal in this release. The optional creation code protects starting meetings, not joining them.

TURN: the Compose presets enable LiveKit's embedded TURN with its built-in rules, under which anyone in a meeting can relay UDP from the server to any public address. Optional hardened TURN (`deploy/compose/set-turn-scope.sh`) relays only to LiveKit itself; TURN can also be turned off. The level lives in LiveKit's configuration, so upgrading this image does not change it. See [TURN security](https://github.com/russlank/meety/blob/v0.5.1/doc/deployment.md#turn-security).

Meety is an early release for small groups. It is not a claim of unlimited capacity or verified compatibility with every browser and firewall. Review the [security documentation](https://github.com/russlank/meety/blob/v0.5.1/doc/security.md) before exposing your installation.

## Documentation and support

- [GitHub repository](https://github.com/russlank/meety)
- [Architecture](https://github.com/russlank/meety/blob/v0.5.1/doc/architecture.md)
- [Deployment and operations](https://github.com/russlank/meety/blob/v0.5.1/doc/deployment.md)
- [Configuration](https://github.com/russlank/meety/blob/v0.5.1/doc/configuration.md)
- [Observability](https://github.com/russlank/meety/blob/v0.5.1/doc/observability.md)
- [Manual testing](https://github.com/russlank/meety/blob/v0.5.1/doc/manual-testing.md)
- [Changelog](https://github.com/russlank/meety/blob/v0.5.1/CHANGELOG.md)
- [Issues and feedback](https://github.com/russlank/meety/issues)
- [Security reporting](https://github.com/russlank/meety/blob/v0.5.1/SECURITY.md) — report vulnerabilities privately.

## License

Meety's own code is distributed under the [MIT license](https://github.com/russlank/meety/blob/v0.5.1/LICENSE). The container and the deployment stack include third-party software subject to its respective licenses. The bundled Manrope typeface is licensed under the SIL Open Font License 1.1.
