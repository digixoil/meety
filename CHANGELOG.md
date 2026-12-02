# Changelog

All notable changes are recorded here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and versions follow
[Semantic Versioning](https://semver.org/).

## [Unreleased]

### Fixed

- Keyboard focus stays on a device button while the device starts (busy
  buttons use `aria-disabled` instead of `disabled`).

- Videos no longer flicker while someone speaks: media elements stay attached
  to their track instead of being re-attached on every update.
- A remote participant turning a device off is shown at once (tracks being
  unpublished now update the view).
- The speaking ring fades out after a short pause instead of blinking between
  words.

### Added

- Privacy page (`/privacy`, linked in the footer) and a threat model in
  `doc/security.md`; HSTS when the public address is HTTPS.
- Accessibility: automated WCAG 2.2 AA checks of every screen at desktop and
  phone size, and a keyboard-only test of the whole flow.

- Abuse controls: optional code to start meetings (joining with a link never
  needs it; wrong codes lock an address out for 15 minutes), a cap on
  meetings running at the same time, per-address rate limits for starting,
  joining and changing the name (429 with `Retry-After`), and a clear "the
  meeting is full" answer before joining a full meeting.

- Full view: the meeting fills the whole window (button in the controls, Esc
  to leave). Tiles share the window in rows and columns chosen for its shape
  (side by side when wide, stacked in portrait); a focused video fills the
  window. Controls float over the video, fade after 3 seconds and return when
  the pointer moves near the bottom, on touch, or when a control gets keyboard
  focus; the cursor hides with them. Captions, "Show all" and notices stay
  inside the window and never under the controls.

- Meeting screen: participant grid with names, speaking and muted indicators,
  microphone, camera and screen-share toggles that release the device when
  turned off, copy link, leave, reconnecting banner, "Turn on sound" when
  autoplay is blocked, device error messages, end-of-meeting reasons (left,
  ended, full, removed, connection lost) with rejoin.
- Meeting controls as icon buttons (struck-through icon when a device is off;
  names and state stay available to screen readers, tooltips say what a click
  does); speaking ring drawn inside tiles so thumbnails never clip it; muted
  shown as a red microphone badge; long names end in an ellipsis inside tiles
  and thumbnails (full name as tooltip) and wrap elsewhere.
- Focus view: click a video to enlarge it; the others float as thumbnails
  (a row below it on phones); click a thumbnail to switch, "Show all" or Esc to
  return; a remote screen share is focused automatically until sent back to
  the grid; a focused participant who leaves returns everyone to the grid.
- End-to-end tests with Playwright and simulated devices (`ci/e2e.sh`).
- Web workflow: name entry and change, "forget me", start a meeting, open a
  pasted invitation link (same site only), conference lookup with distinct
  "not available" and "temporarily unreachable" pages, name prompt that
  resumes the intended meeting, pre-join screen with microphone and camera
  off, copy invitation link, explicit join. No camera, microphone or screen
  API is touched before the user turns a device on (tested).
- Identity API: `GET/PUT/DELETE /api/identity` with a protected, HttpOnly,
  SameSite cookie and strict display-name rules.
- Conferences: create (`POST /api/conferences`), lookup, and join with a
  room-scoped LiveKit token; LiveKit rooms named by a hash of the invitation key.
- LiveKit boundary without an SDK: RoomService over Twirp JSON and HS256 token
  signing with a fixed grant allow-list.
- API protections: same-origin and JSON-only state changes, `no-store` responses;
  a rejected origin is told which address to open (`urn:meety:wrong-origin`).
- Contract tests against a real LiveKit (Testcontainers locally, Woodpecker
  service in CI) and log-safety tests.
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
  `registry.digixoil.se`: `dev` from `main`; `X.Y.Z`, `X.Y`, `X` and `latest`
  from release tags (no per-commit tags).
