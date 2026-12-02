# Meety

> Just share a link and meet.

Meety is a small, self-hosted web application for temporary voice and video
meetings. A visitor picks a display name, starts a meeting, shares the link, and
talks with whoever opens it. No accounts, no installation, no database, no
external communication service. Media runs through a LiveKit server that is part
of the Meety stack.

> **Status: early development (0.1.0-dev).** The project skeleton, container
> image, deployment stack and pipelines are in place; starting and joining
> meetings is being built. See [CHANGELOG.md](CHANGELOG.md).

## What it is and is not

| Meety does | Meety does not |
| --- | --- |
| Anonymous meetings behind unguessable links | Accounts, contacts, chat history, scheduling |
| Camera and microphone only after you switch them on | Start capture automatically, record, or track you |
| Run on one host with Docker Compose (Kubernetes planned) | Need a database, Redis or a SaaS media provider |
| Encrypt media in transit (WebRTC, TLS) | End-to-end encryption through the media server (not yet) |

## Quick start (local, no proxy)

Requirements: Docker with Compose v2.

```sh
cd deploy/compose
cp presets/local-full.env.example .env
./set-local-ip.sh            # media address = this machine's LAN IP (browsers skip loopback)
docker compose up -d --build --wait
# open http://127.0.0.1:8080 (exactly this address)
```

Stop with `docker compose down`. Other scenarios (debugging from an IDE, local
Traefik, a server behind an existing Traefik, a standalone server with Let's
Encrypt) are in [doc/deployment.md](doc/deployment.md).

## Repository layout

| Path | Contents |
| --- | --- |
| `src/` | .NET solution (`Meety.slnx`), shared build files, server, tests, web client |
| `src/Meety.Server/` | ASP.NET Core host: API, health, identity, serves the web client |
| `src/Meety.Web/` | React + TypeScript + Vite client (built into the server's `wwwroot`) |
| `src/Meety.UnitTests/`, `src/Meety.IntegrationTests/` | xUnit tests |
| `deploy/compose/` | Docker Compose stack, `.env.example` and presets |
| `deploy/kubernetes/` | Placeholder for the planned Kubernetes deployment |
| `ci/` | Gate and release scripts used locally and by CI |
| `.woodpecker/` | Woodpecker CI workflows |
| `doc/` | Architecture, configuration, deployment, development, testing, security |

## Documentation

- [Architecture](doc/architecture.md)
- [Configuration](doc/configuration.md)
- [Deployment and operations](doc/deployment.md)
- [Development (getting started)](doc/development.md)
- [Testing](doc/testing.md)
- [Security and privacy](doc/security.md)
- [Journal of what broke](doc/journal.md)

## Contributing and security

See [CONTRIBUTING.md](CONTRIBUTING.md) and [SECURITY.md](SECURITY.md).

## License

MIT for Meety's own code ([LICENSE](LICENSE)). Container images also contain
third-party software (for example LiveKit, Traefik, .NET) under their own
licenses.
