# Testing

## Layers

| Layer | Project / tool | Scope | Runs in |
| --- | --- | --- | --- |
| Unit | `src/Meety.UnitTests` (xUnit v3) | settings validation, component identity, security headers, display-name rules, invitation keys, room names, token grants | `ci/gates.sh dotnet` |
| Integration | `src/Meety.IntegrationTests` (xUnit v3, WebApplicationFactory) | HTTP behavior: health, identity API and cookie, conferences and join, origin/JSON rules, ProblemDetails, SPA fallback, headers, startup failure, log safety; LiveKit replaced by an in-memory room store | `ci/gates.sh dotnet` |
| LiveKit contract | `LiveKitContractTests` in the integration project | room client and tokens against the pinned LiveKit: create, lookup, token acceptance, forged tokens, expiry and non-recreation | Testcontainers locally; Woodpecker service container in CI (`MEETY_IT_LIVEKIT_URL`) |
| Frontend unit | `src/Meety.Web/src/**/*.test.ts(x)` (Vitest, Testing Library, jsdom) | routing, components, media-control logic | `ci/gates.sh web` |
| Stack | `ci/compose-check.sh`, manual smoke checks | Compose files and presets; running stack health | CI (config), developer (running) |
| End-to-end (planned) | Playwright, two or three browser contexts with simulated devices | join, media exchange, consent, leave, reconnect | stack in CI |
| Manual | real devices and networks | permission dialogs, mobile browsers, NAT/TURN across networks | before releases |

Simulated media and mocks do not prove that real devices or internet paths
work; releases include the manual checks.

## Running

```sh
ci/gates.sh                                      # everything CI runs
cd src && dotnet test --solution Meety.slnx      # .NET tests
cd src/Meety.Web && npm test                     # frontend tests
```

The .NET test projects use Microsoft.Testing.Platform (`src/global.json`); a run
in which no test ran fails.

The LiveKit contract tests start `livekit/livekit-server` (same pin as the
Compose stack) with Testcontainers when Docker is available. To use an existing
server instead, set `MEETY_IT_LIVEKIT_URL`, `MEETY_IT_LIVEKIT_API_KEY` and
`MEETY_IT_LIVEKIT_API_SECRET` (it must run with `auto_create: false` and the
short timeouts in `LiveKitServer.cs`). Without Docker and without that variable
the contract tests are skipped locally; in CI (`CI` set) they fail instead.

## Conventions

- Test names: `Method_State_ExpectedBehavior` (for example
  `Validate_ShortSecret_FailsWithoutEchoingTheSecret`).
- Every new behavior gets tests for its failure paths.
- Tests never contain real credentials, names or meeting keys; use obvious
  placeholders (`test-key`, `*.example.test`).
- Timing-dependent tests (room expiry) poll with a deadline instead of fixed
  sleeps and use short, configured timeouts.
- Security-relevant output (logs, error bodies, identity) is checked for the
  absence of secrets.

## Stack smoke check

After `docker compose up -d` with the `local-full` preset:

```sh
curl -fsS http://127.0.0.1:8080/health/live
curl -fsS http://127.0.0.1:8080/health/ready          # LiveKit reachable
curl -fsS http://127.0.0.1:8080/system/component-identity
curl -s -o /dev/null -w '%{http_code}\n' http://127.0.0.1:8080/api/unknown   # 404 problem+json
curl -fsS http://127.0.0.1:7880/                      # LiveKit: OK
```
