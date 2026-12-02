# Security and Privacy

## Assets and trust boundaries

| Asset | Where | Protection |
| --- | --- | --- |
| LiveKit API secret | `.env` on the host; environment of `app` and `livekit` | Never sent to browsers, logged or baked into images; `.env` mode 600 |
| Meeting links (invitation keys) | Browsers, shared by users | 128-bit random; no listing endpoint; not logged |
| Admission tokens | Browser memory during a join | Signed server-side, room-scoped, short-lived, minimal grants; never in URLs or storage |
| Display names | Visitor's cookie; LiveKit while connected | Cookie protected by the Data Protection key ring; not logged |
| Media | In transit only | WebRTC (DTLS-SRTP) to the media server; never recorded |
| Cookie key ring | Volume `app-keys` | Host file permissions; back up with the host |

Trust boundaries: the browser is untrusted; Traefik terminates TLS; the Meety
server and LiveKit trust each other over the private Docker network; the
self-hosted media server sees media (no end-to-end encryption in this version).
Anyone who controls the web origin could serve modified client code.

## Defaults that must stay

- No camera, microphone or screen capture without an explicit user action in
  the current session; previous browser permissions do not count.
- No recording, analytics, third-party scripts, fonts or CDNs.
- Response headers: strict Content-Security-Policy (only this origin plus the
  LiveKit signaling origin), `Referrer-Policy: no-referrer`,
  `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`,
  `Permissions-Policy` limiting camera, microphone and display capture to this
  origin.
- Unknown server paths return ProblemDetails without exception details.
- State-changing API requests need the application's own `Origin` and a JSON
  body; `/api` responses are never cached.
- Display names: trimmed, NFC, at most 64 characters, no control characters,
  bidi overrides, zero-width or private-use characters; always rendered as text.
- LiveKit only ever sees a SHA-256 hash of the invitation key as room name.
- Logs: event messages only, no log scopes (ASP.NET Core request scopes contain
  the request path and therefore invitation keys); tests check that names,
  keys, tokens, cookies and secrets never reach the logs. LiveKit logs room
  names (hashes) and participant identities (random ids).
- Settings are validated at startup; validation messages name keys, never values.
- LiveKit rooms are never auto-created; join tokens cannot create or configure rooms.

## Abuse controls

| Control | Default | Answer |
|---|---|---|
| Code to start meetings (`MEETY_CREATION_CODE`) | off | 403 `creation-code-required` / `creation-code-invalid`; after 5 wrong codes from one address within 15 minutes: 429 |
| Meetings at the same time (`MEETY_MAX_ACTIVE_ROOMS`) | 100 | 503 `capacity-reached` |
| Starting / joining / changing the name per address and minute | 10 / 60 / 30 | 429 `rate-limited` with `Retry-After` |
| Participants per meeting (LiveKit `max_participants`) | 10 | 409 `conference-full` before joining; LiveKit refuses at connect time as well |

Client addresses come from `X-Forwarded-For` only when the request arrives from
a trusted proxy network (`MEETY_TRUSTED_PROXY_NETWORK`); otherwise the direct
peer address counts. Behind NAT, many people can share one address. The limits
are in memory and per app instance. The code is compared in constant time and
never logged. **Set a code on any server reachable from the internet** until
you are comfortable with anonymous meeting creation.

## Containers

- The application image is chiseled (no shell, no package manager), runs as a
  non-root user, with a read-only root filesystem, no capabilities and
  `no-new-privileges` in Compose.
- LiveKit runs as an unprivileged user (65532) with a read-only root filesystem.
- The bundled Traefik reads the Docker socket read-only to discover labels and
  only routes containers of its own Compose project. Docker socket access is
  powerful; on shared hosts prefer an existing Traefik or a socket proxy.
- The app's admin-capable LiveKit API traffic stays on the internal network;
  the public `rtc.*` route carries signaling, which requires a valid token for
  any action.

## Operator responsibilities

- Keep `.env` out of version control and readable only by the operator.
- Use immutable image tags; update base images and LiveKit/Traefik regularly.
- Prefer a private network or VPN, or protect meeting creation, until abuse
  controls (rate limits, optional creation secret) are in place.
- Configure log retention for any collector; logs contain IP addresses.
- The Data Protection key ring is stored unencrypted on its volume (the
  framework logs a warning about this); protect the host and its backups.

## Privacy

Meety stores no account data. The display name lives in a cookie for up to a
year and can be changed or removed by the visitor; while connected, LiveKit
holds it in memory. IP addresses are processed by Traefik and LiveKit to
deliver traffic. Nothing about meetings is stored after they end.

Report vulnerabilities as described in [SECURITY.md](../SECURITY.md).
