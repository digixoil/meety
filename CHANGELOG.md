# Changelog

All notable changes are recorded here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and versions follow
[Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added

- Solution skeleton: ASP.NET Core server (`Meety.Server`) serving the React
  client, `/health/live`, `/health/ready` (LiveKit reachability),
  `/system/component-identity`, ProblemDetails for unknown server paths,
  strict security headers, startup validation of settings, persistent
  Data Protection key ring, container health probe (`--probe`).
- Web client skeleton (React, TypeScript, Vite) with route parsing and the
  server version in the footer.
- Unit and integration tests (xUnit v3, WebApplicationFactory) and frontend
  tests (Vitest, Testing Library).
- Multi-stage Dockerfile: non-root chiseled runtime, no SDK or Node.js at runtime.
- Docker Compose stack with LiveKit, optional bundled Traefik, Traefik labels
  for `meet.*`, `rtc.*` and `turn.*`, and presets for local debugging, local
  full stack, local Traefik, server behind an existing Traefik and standalone
  server.
- Woodpecker CI: gates, Compose validation, image build; publishing to
  `registry.digixoil.se` on `main` and `v*` tags.
