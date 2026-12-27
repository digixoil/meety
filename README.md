<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="doc/branding/banner/meety-banner-dark.svg">
    <source media="(prefers-color-scheme: light)" srcset="doc/branding/banner/meety-banner-light.svg">
    <img src="doc/branding/banner/meety-banner-light.svg" alt="Meety — Meet, simply." width="100%">
  </picture>
</p>

# Meety

[![Docker Hub](https://img.shields.io/docker/v/russlank/meety?sort=semver&style=flat-square&logo=docker&label=Docker%20Hub&color=0d9488)](https://hub.docker.com/r/russlank/meety/tags)
[![GitHub Release](https://img.shields.io/github/v/release/russlank/meety?sort=semver&style=flat-square&logo=github&label=GitHub%20release&color=0d9488)](https://github.com/russlank/meety/releases/latest)
[![Docker Pulls](https://img.shields.io/docker/pulls/russlank/meety?style=flat-square&logo=docker&label=Pulls&color=2496ED)](https://hub.docker.com/r/russlank/meety)
[![License](https://img.shields.io/github/license/russlank/meety?style=flat-square&color=0d9488)](LICENSE)
[![GitHub Stars](https://img.shields.io/github/stars/russlank/meety?style=flat-square&logo=github&color=0d9488)](https://github.com/russlank/meety/stargazers)
[![GitHub Sponsors](https://img.shields.io/badge/Sponsor-%E2%9D%A4-db61a2?style=flat-square&logo=githubsponsors&logoColor=white)](https://github.com/sponsors/russlank)
[![Buy Me A Coffee](https://img.shields.io/badge/Buy%20Me%20A%20Coffee-%23FFDD00.svg?style=flat-square&logo=buy-me-a-coffee&logoColor=black)](https://buymeacoffee.com/russlank)

> Meet, simply. Just share a link and meet.

Meety is a small, self-hosted web application for temporary voice and video
meetings. A visitor picks a display name, starts a meeting, shares the link, and
talks with whoever opens it. No accounts, no installation, no database, no
external communication service: media runs through a LiveKit server that is
part of the Meety stack.

![A Meety meeting with two participants](doc/images/meeting.png)

<sub>Picture from the automated tests: simulated cameras show illustrated avatars. More views in the [user guide](doc/user-guide.md).</sub>

## What it is and is not

| Meety does | Meety does not |
| --- | --- |
| Anonymous meetings behind unguessable links, now or planned for later | Accounts, contacts, chat history, calendars |
| Camera, microphone and screen only after you switch them on (or a signed link from an app the host integrated) | Record or track you |
| Optional API for other applications, described by OpenAPI | Store anything for a planned meeting |
| Grid, focus and full view on desktop and phone | Need an app or a browser extension |
| End meetings by itself when everyone has left | Keep anything about a meeting after it ends |
| Run with Docker Compose or on Kubernetes (example included) | Need a database, Redis or a SaaS media provider |
| Encrypt media in transit (WebRTC, TLS) | End-to-end encryption through the media server (not yet) |
| Optional code to start meetings, rate limits, meeting caps | Waiting rooms, hosts or removing participants |

How to use it: [user guide](doc/user-guide.md).

## How it works

```mermaid
flowchart LR
    B[Browser] -- "HTTPS meet.domain: page, name, start, join" --> T[Traefik]
    B -- "WSS rtc.domain: meeting signaling" --> T
    T --> A[Meety app]
    T --> L[LiveKit media server]
    A -- "creates rooms, signs short-lived join tokens" --> L
    B == "audio and video: UDP / TCP / TURN" ==> L
```

The Meety app handles names, meetings and admission; LiveKit carries the
meeting itself. Details: [architecture](doc/architecture.md).

## Hosting requirements

| Need | Details |
| --- | --- |
| A Linux host with Docker | Docker Engine 28.1+ with Compose 2.36+; 2 vCPU and 2 GB RAM for a few small meetings |
| Three DNS names | `meet.<domain>`, `rtc.<domain>`, `turn.<domain>` pointing to the host |
| Open ports | TCP 443 (and 80), UDP 7882, TCP 7881, UDP 3478 |
| Upload bandwidth | up to 1.7 Mbit/s per video stream the server sends out (less for small tiles) |
| A reverse proxy | an existing Traefik, or the bundled one with Let's Encrypt |

Full list, bandwidth table and network diagram:
[deployment.md](doc/deployment.md#requirements).

## Quick start

On your own computer (Docker with Compose v2):

```sh
cd deploy/compose
cp presets/local-full.env.example .env
./set-local-ip.sh            # media address = this machine's LAN IP (browsers skip loopback)
docker compose up -d --build --wait
./verify.sh                  # checks the running stack
# open http://127.0.0.1:8080 (exactly this address)
```

On a server behind an existing Traefik:

```sh
cd deploy/compose
cp presets/server-edge.env.example .env && chmod 600 .env
# edit .env: domains, MEETY_VERSION, LiveKit key and secret, MEETY_CREATION_CODE
docker compose pull && docker compose up -d --wait
./verify.sh
```

Stop with `docker compose down`. All scenarios (debugging from an IDE, local
Traefik, standalone server with Let's Encrypt) are in
[deployment.md](doc/deployment.md).

## Documentation

All documents by reader and task: [doc/README.md](doc/README.md).

| For | Read |
| --- | --- |
| People in meetings | [User guide](doc/user-guide.md) |
| Operators | [Deployment and operations](doc/deployment.md), [Configuration](doc/configuration.md), [Security and privacy](doc/security.md) |
| Testers | [Manual testing and test lab](doc/manual-testing.md) |
| Developers | [Developer guide](doc/developer-guide.md) (setup, running, debugging, tests), [Architecture](doc/architecture.md), [Development reference](doc/development.md), [Testing](doc/testing.md), [Journal of what broke](doc/journal.md) |
| Integrators | [Integration API](doc/integration-api.md) |

## Repository layout

| Path | Contents |
| --- | --- |
| `src/` | .NET solution (`Meety.slnx`), shared build files, server, tests, web client |
| `src/Meety.Server/` | ASP.NET Core host: API, health, identity, serves the web client |
| `src/Meety.Web/` | React + TypeScript + Vite client (built into the server's `wwwroot`) |
| `src/Meety.UnitTests/`, `src/Meety.IntegrationTests/` | xUnit tests (integration tests include LiveKit contract tests) |
| `src/Meety.E2E/` | Playwright end-to-end and accessibility tests |
| `src/Meety.AppHost/` | Optional development stack (Aspire): LiveKit, server and web client with one command |
| `deploy/compose/` | Docker Compose stack, presets, `set-local-ip.sh`, `verify.sh` |
| `deploy/kubernetes/` | Kustomize example: app and LiveKit on Kubernetes |
| `deploy/dockerhub/` | Overview page of the Docker Hub repository `russlank/meety` |
| `ci/` | Gate, end-to-end and release scripts used locally and by CI |
| `.woodpecker/` | Woodpecker CI workflows |
| `.github/` | Issue forms, links to Discussions and private security reports, funding links |
| `doc/` | User guide, deployment, configuration, observability, security, developer guide, testing, architecture ([index](doc/README.md)) |
| `doc/branding/` | Logo, symbol, icons, banners and palette (SVG masters with PNG exports) |

## Status

Version 0.5.1 is the current release: meetings for small groups on one server
(Docker Compose, or the Kubernetes example), planned meetings, and an
optional integration API with which other applications keep meetings of their
own, let people in one connection at a time (on Meety's page or with a client
of their own), learn who is connected, and hear about it in signed notifications.
Changes are listed in [CHANGELOG.md](CHANGELOG.md), with known limitations.
Release images are on Docker Hub as
[`russlank/meety`](https://hub.docker.com/r/russlank/meety).

## Feedback and contributing

Questions, ideas and experiences are welcome in
[Discussions](https://github.com/russlank/meety/discussions); bugs, feature
requests and deployment problems go to
[issues](https://github.com/russlank/meety/issues/new/choose). Every Meety
page links here (*Feedback* at the bottom); nothing is sent automatically.
Report security problems privately ([SECURITY.md](SECURITY.md)). To contribute
code or documentation, see [CONTRIBUTING.md](CONTRIBUTING.md). If Meety is
useful to you, you can also
[sponsor](https://github.com/sponsors/russlank) its development.

## License

MIT for Meety's own code ([LICENSE](LICENSE)). Container images also contain
third-party software (for example LiveKit, Traefik, .NET) under their own
licenses. The web client bundles the Manrope typeface (SIL Open Font License
1.1, served from Meety itself at `/licenses/manrope-OFL.txt`).
