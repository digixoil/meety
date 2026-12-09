# Journal: What Broke

Problems met while building and running Meety, newest first: symptom, cause,
fix, evidence. Read it before debugging something similar.

## Contents

- [2026-12-09 — Two tests failed now and then in CI](#2026-12-09--two-tests-failed-now-and-then-in-ci)
- [2026-12-09 — A default for BUILDPLATFORM would have built ARM images under emulation](#2026-12-09--a-default-for-buildplatform-would-have-built-arm-images-under-emulation)
- [2026-12-09 — LiveKit's metrics listed as a second livekit in the Aspire dashboard](#2026-12-09--livekits-metrics-listed-as-a-second-livekit-in-the-aspire-dashboard)
- [2026-12-09 — LiveKit's trace setting sent nothing](#2026-12-09--livekits-trace-setting-sent-nothing)
- [2026-12-09 — Media statistics mixed LiveKit's two connections](#2026-12-09--media-statistics-mixed-livekits-two-connections)
- [2026-12-09 — LiveKit's room_started missing from the creation's trace](#2026-12-09--livekits-room_started-missing-from-the-creations-trace)
- [2026-12-08 — Grafana charts empty while Prometheus had the metrics](#2026-12-08--grafana-charts-empty-while-prometheus-had-the-metrics)
- [2026-12-08 — Readiness gauge missing in the Compose stack](#2026-12-08--readiness-gauge-missing-in-the-compose-stack)
- [2026-12-08 — LiveKit could not start when it referred to the server](#2026-12-08--livekit-could-not-start-when-it-referred-to-the-server)
- [2026-12-08 — An error line every 5 s while LiveKit was down](#2026-12-08--an-error-line-every-5-s-while-livekit-was-down)
- [2026-12-08 — Aspire dashboard showed no traces for the server](#2026-12-08--aspire-dashboard-showed-no-traces-for-the-server)
- [2026-12-08 — Development stack: web-installer exited with code 1 on Windows](#2026-12-08--development-stack-web-installer-exited-with-code-1-on-windows)
- [2026-12-08 — Integration API unreachable on the development origin](#2026-12-08--integration-api-unreachable-on-the-development-origin)
- [2026-12-08 — `ci/e2e.sh`: "ports are not available"](#2026-12-08--cie2esh-ports-are-not-available)
- [2026-12-05 — Black floating player on a Samsung phone; desktop window did not grow](#2026-12-05--black-floating-player-on-a-samsung-phone-desktop-window-did-not-grow)
- [2026-12-05 — Phone floating view: a meeting sign instead of a participant's video](#2026-12-05--phone-floating-view-a-meeting-sign-instead-of-a-participants-video)
- [2026-12-05 — Phone floating window changed size](#2026-12-05--phone-floating-window-changed-size)
- [2026-12-05 — Phone floating player: stretched portrait video, enlarged tile ignored](#2026-12-05--phone-floating-player-stretched-portrait-video-enlarged-tile-ignored)
- [2026-12-05 — A replaced floating window closed without telling](#2026-12-05--a-replaced-floating-window-closed-without-telling)
- [2026-12-05 — The own camera went black for the others in the background (phones)](#2026-12-05--the-own-camera-went-black-for-the-others-in-the-background-phones)
- [2026-12-04 — A click on a meeting control hung in end-to-end tests](#2026-12-04--a-click-on-a-meeting-control-hung-in-end-to-end-tests)
- [2026-12-04 — The second camera switch on a computer failed](#2026-12-04--the-second-camera-switch-on-a-computer-failed)
- [2026-12-04 — The meeting opened as "You left the meeting" in development](#2026-12-04--the-meeting-opened-as-you-left-the-meeting-in-development)
- [2026-12-04 — Stopping a screen share while it started left its audio on](#2026-12-04--stopping-a-screen-share-while-it-started-left-its-audio-on)
- [2026-12-03 — Every visitor behind two proxies shared one address](#2026-12-03--every-visitor-behind-two-proxies-shared-one-address)
- [2026-12-03 — Release images reported a tag object as their commit](#2026-12-03--release-images-reported-a-tag-object-as-their-commit)
- [2026-12-02 — Full view showed only the top of stacked videos](#2026-12-02--full-view-showed-only-the-top-of-stacked-videos)
- [2026-12-02 — Deployment check failed with 404 right after start](#2026-12-02--deployment-check-failed-with-404-right-after-start)
- [2026-12-02 — A full meeting only said "joining failed"](#2026-12-02--a-full-meeting-only-said-joining-failed)
- [2026-12-02 — Videos flickered while someone spoke](#2026-12-02--videos-flickered-while-someone-spoke)
- [2026-12-02 — Joining failed from a browser on the host](#2026-12-02--joining-failed-from-a-browser-on-the-host)
- [2026-12-02 — Invitation keys in logs](#2026-12-02--invitation-keys-in-logs)
- [2026-12-02 — A non-JSON body returned 404 instead of 415](#2026-12-02--a-non-json-body-returned-404-instead-of-415)
- [2026-12-01 — LiveKit ignored its keys and its config file](#2026-12-01--livekit-ignored-its-keys-and-its-config-file)
- [2026-12-01 — Traefik router names stayed literal](#2026-12-01--traefik-router-names-stayed-literal)
- [2026-12-01 — Docker build failed on `RUN --mount`](#2026-12-01--docker-build-failed-on-run---mount)
- [2026-12-01 — `COMPOSE_FILE` with two files failed on Windows](#2026-12-01--compose_file-with-two-files-failed-on-windows)

## 2026-12-09 — Two tests failed now and then in CI

- **Symptom:** the `main` pipeline failed once on
  `Capability_NamesTheParticipant_UntilItExpires` (`p-1` found in the
  capability), and locally `ExportedTelemetry_IsUseful_AndHoldsNothingSensitive`
  failed in 2 of 5 runs of `ci/gates.sh dotnet` ("Collection was modified").
- **Cause:** the capability is random base64url text, which contains the
  three characters `p-1` about once in 2,600 runs. The telemetry tests
  disposed the host and then read the in-memory metrics, but the meter
  provider exports once more at shutdown, and that export landed after
  `DisposeAsync` returned: the list doubled (35 to 70 entries) on every run,
  sometimes while it was being read. Spans and logs did not change after
  disposal.
- **Fix:** the capability test uses a 30-character participant identity.
  Test metrics are exported only on demand (no timer) and read from a copy
  taken at `ForceFlush`, before the host stops (`TelemetryTests` and the
  diagnostics tests' helper).
- **Evidence:** a probe after disposal showed only the metric list growing;
  with the fix the telemetry test passed 25 runs alone and `ci/gates.sh
  dotnet` 5 runs (439 each).

## 2026-12-09 — A default for BUILDPLATFORM would have built ARM images under emulation

- **Symptom:** with the build stages on `--platform=$BUILDPLATFORM`, the
  legacy builder (`DOCKER_BUILDKIT=0`, used by local checks here) failed:
  `failed to parse platform : "" is an invalid OS component`. The usual fix,
  `ARG BUILDPLATFORM=linux/amd64` in the Dockerfile, looked harmless.
- **Cause:** the legacy builder does not set the automatic platform
  arguments. BuildKit does, but a default declared with `ARG` replaces its
  value: a test with `ARG BUILDPLATFORM=linux/s390x` built for `linux/arm64`
  ran its build stage as s390x (`exec format error` on a host without
  emulation). On an ARM build machine the amd64 default would have run the
  whole web and .NET build under emulation, or failed.
- **Fix:** no `ARG` default; the stages use `--platform=${BUILDPLATFORM:-linux}`.
  BuildKit's value wins, and for the legacy builder `linux` alone means this
  machine's architecture.
- **Evidence:** BuildKit build for `linux/amd64,linux/arm64` on a host
  without QEMU: web and server stages ran once on amd64, the arm64 image
  only copied; the application layers of both images have the same digests.
  Legacy build passes; the same test with `linux` alone ran natively.

## 2026-12-09 — LiveKit's metrics listed as a second livekit in the Aspire dashboard

- **Symptom:** besides the `livekit` container, the dashboard showed a
  telemetry source `livekit` (Metrics) not attached to any resource.
- **Cause:** the collector's Prometheus receiver names scraped metrics after
  the job and target (`service.name=livekit`,
  `service.instance.id=livekit:6789`). The dashboard links telemetry to a
  resource only by name and the instance id it assigned; nothing matched.
- **Fix:** the collector stamps its own Aspire identity on the metrics
  (`resource_detection` with the `env` detector reads
  `OTEL_RESOURCE_ATTRIBUTES`; `service.name` from `OTEL_SERVICE_NAME`), so
  LiveKit's metrics belong to the `livekit-metrics` resource. The LiveKit
  container's own instance id is not available to another container.
- **Evidence:** the pinned collector (0.166.0) with these processors exported
  `service.name=livekit-metrics` and the instance id from the environment;
  dashboard check on Windows pending.

## 2026-12-09 — LiveKit's trace setting sent nothing

- **Symptom:** with `trace.jaeger_url` pointing at Alloy, Tempo had no
  `livekit` spans after starting rooms and a two-person meeting; Alloy's
  OTLP/HTTP receiver counted no request, and LiveKit logged no export error.
- **Cause:** LiveKit v1.13.11 creates spans only in the psrpc middleware of
  its egress, ingress, SIP, agent dispatch and keepalive clients. The room
  manager client (room creation) is built without it, and room, participant,
  signalling and media code has no spans. Meety uses none of the instrumented
  services.
- **Fix:** the setting is not wired; LiveKit's view stays webhooks, metrics
  and logs ([observability.md](observability.md#livekits-view)).
- **Evidence:** a packet capture on port 4318 in LiveKit's network namespace
  while a room was created: no traffic; the v1.13.11 sources
  (`cmd/server/main.go`, `pkg/routing/roommanager.go`, `pkg/service/wire_gen.go`).

## 2026-12-09 — Media statistics mixed LiveKit's two connections

- **Symptom:** none visible; found by review. Loss and round trip in
  `media.stats` could describe the wrong connection.
- **Cause:** LiveKit uses one peer connection to send and one to receive.
  Chrome names their statistics alike (`T1`, `CP1`, ...), and the browser
  merged all tracks' reports by id, so one connection's entries replaced the
  other's; loss was computed from the totals of whatever remained.
- **Fix:** one sample per path from that path's tracks, loss per stream
  since the previous sample (new or restarted streams from zero, departed
  ones forgotten), values left out when the statistics do not give them.
- **Evidence:** `mediaStats.test.ts` (colliding ids, restarts, negative
  loss), `livekitSession.test.ts`; a two-browser meeting reported both paths.

## 2026-12-09 — LiveKit's room_started missing from the creation's trace

- **Symptom:** `livekit room_started` appeared as a trace of its own instead
  of in the trace that started the meeting.
- **Cause:** the server remembered the creation's trace after LiveKit's
  answer; LiveKit sends `room_started` as soon as it creates the room, which
  can arrive first.
- **Fix:** the trace is remembered right before the creation call.
- **Evidence:** in the Grafana stack `room_started` now carries
  `meety.correlated=true` in the creation's trace; `ci/observability-check.sh`
  checks it.

## 2026-12-08 — Grafana charts empty while Prometheus had the metrics

- **Symptom:** in the Compose Grafana stack, the Meety overview showed "No
  data" in most charts; queries against Prometheus returned series, and
  LiveKit's charts (scraped) drew.
- **Cause:** the .NET OpenTelemetry SDK exports metrics every 60 s by
  default. Grafana's `$__rate_interval` was one minute, so a rate window
  rarely held two points of the app's metrics.
- **Fix:** the overlay sets `OTEL_METRIC_EXPORT_INTERVAL=15000` for the app.
- **Evidence:** after the change the same panels drew within a minute; a
  screenshot of the dashboard before and after during validation.

## 2026-12-08 — Readiness gauge missing in the Compose stack

- **Symptom:** `meety.livekit.ready` never appeared in Prometheus, and no
  readiness lines were logged, although the app exported everything else.
- **Cause:** the readiness check runs only when `/health/ready` is called.
  The image's health check and the Kubernetes probes call `/health/live`
  (on purpose: one replica should not leave the ingress while LiveKit
  restarts), and the Compose stack had no monitor.
- **Fix:** Alloy probes `/health/ready` every 15 s in the Grafana stack
  (`probe_success`, and the app's gauge and logs follow); the docs say a
  monitor on `/health/ready` is what feeds them.
- **Evidence:** with LiveKit stopped for 40 s: probe and gauge 0 within one
  interval, one "not ready" and one "ready" line, a meeting start 503.

## 2026-12-08 — LiveKit could not start when it referred to the server

- **Symptom:** with LiveKit's webhook pointing at the server, the `livekit`
  resource stayed `FailedToStart`: "container network tunnel proxies did not
  start ... docker command 'BuildImage' ... unknown flag: --progress".
- **Cause:** a container that refers to a host endpoint (the server, the
  dashboard) reaches it through Aspire's container tunnel, an image Aspire
  builds with Docker buildx. In that WSL shell buildx (and Compose) were
  links into Docker Desktop's WSL integration, and Docker Desktop was not
  running: the links pointed nowhere.
- **Fix:** the AppHost asks `docker buildx version` first and wires LiveKit's
  webhooks and the metrics collector only when it answers; otherwise it says
  so and the stack runs without them.
- **Evidence:** without buildx the stack starts healthy and prints the
  reason; the webhooks and collector were checked against a standalone
  dashboard with host networking (participant and room events in the join's
  and the creation's traces, LiveKit's metrics as resource `livekit`).

## 2026-12-08 — An error line every 5 s while LiveKit was down

- **Symptom:** during a LiveKit outage the server's log filled with
  "Health check livekit with status Unhealthy" errors, one per probe.
- **Cause:** the framework's health check service logs every unhealthy
  result.
- **Fix:** readiness changes are logged by the check itself, once each
  (1404 lost with the reason, 1405 back); the framework's category is held
  back unless configured.
- **Evidence:** `DiagnosticsTests.Readiness_ChangesAreLoggedOnce`; on the
  Aspire stack, stopping and starting LiveKit gave one line each.

## 2026-12-08 — Aspire dashboard showed no traces for the server

- **Symptom (owner, Windows):** the dashboard's Traces page was empty for
  the `server` resource, while a second "server" appeared under Telemetry
  sources.
- **Cause:** `AddService` generated a random `service.instance.id`, which
  overrode the one Aspire passes in `OTEL_RESOURCE_ATTRIBUTES`; the dashboard
  links telemetry to a resource by that id. The Aspire CLI's `otel` commands
  find telemetry by name, so checks with them passed.
- **Fix:** a given instance id wins; without one, the host name is used.
- **Evidence:** `TelemetryTests.ResourceIdentity_KeepsTheGivenInstanceId`
  failed before the fix (a random id instead of the given one).

## 2026-12-08 — Development stack: web-installer exited with code 1 on Windows

- **Symptom (owner):** `web` never started; Aspire reported only that
  `web-installer` finished with exit code 1, with a long stack trace.
- **Cause:** Node.js 20; the web client requires 24 (`engines`) and
  `.npmrc` sets `engine-strict`, so `npm install` refused at once.
- **Fix:** the AppHost checks the Node.js version first and stops with one
  line naming the found and the needed version; the developer guide shows
  how to switch versions.
- **Evidence:** the AppHost run with a fake Node 20 and without Node on the
  `PATH`.

## 2026-12-08 — Integration API unreachable on the development origin

- **Symptom:** end-to-end integration tests failed against the Aspire stack
  (`http://127.0.0.1:5173`); the reference page answered with the web app.
- **Cause:** Vite forwarded only `/api`, `/health` and `/system` to the
  server.
- **Fix:** Vite also forwards `/integration`.
- **Evidence:** the integration and scheduled end-to-end specs, 6 passed
  against the Aspire stack after the change (3 failed before).

## 2026-12-08 — `ci/e2e.sh`: "ports are not available"

- **Symptom:** the test stack did not start: Docker Desktop reported ports
  7881 or 8080 as not available, though nothing in WSL listened on them.
- **Cause:** another development stack held them, here the Aspire stack
  started from Windows (its orchestrator `dcp` held `127.0.0.1:8080`).
- **Fix:** stop the other stack, or move the test stack to other ports
  ([developer guide](developer-guide.md#8-troubleshooting)).
- **Evidence:** `ci/e2e.sh` with moved ports, 44 passed + 2 skipped.

## 2026-12-05 — Black floating player on a Samsung phone; desktop window did not grow

- **Symptom (owner):** on one Samsung phone the player showed the old page
  for a second, then black; on two other Android phones (14, 17) the meeting
  sign showed. On computers, a participant joining with video was visible
  only by scrolling the floating window.
- **Cause (player, suspected, not confirmed on the device):** the sign was
  sent as a single frame (zero-rate canvas stream); a player that builds its
  surface after opening and gets no new frame shows the system's snapshot,
  then black. Not caching: `index.html` is `no-cache`, the bundle is
  content-hashed, there is no service worker (only a tab left open from
  before an update runs an old version).
- **Cause (window):** tiles kept 16:9 at the window's width; the window keeps
  its size, and browsers allow `resizeBy`/`resizeTo` on it only with recent
  user activation.
- **Fix:** while the player is open the picture is sent again at once, every
  second and on player resize (nothing while closed). The window's tiles share
  its height before it scrolls, and a resize to fit is attempted when the
  number of tiles changes (it works only shortly after a click).
- **Evidence:** unit tests (refresh timing, resize call and refusal); E2E:
  a joining participant is visible without scrolling (fails with the previous
  styles), frames: none in 2 s while closed, 1-3 in 2 s while open. The
  Samsung device: owner re-test.

## 2026-12-05 — Phone floating view: a meeting sign instead of a participant's video

- **Symptom (owner, phones incl. older Android):** after the fixed-size
  picture, the native player still varied in size between devices, and its
  picture was at times frozen or outdated.
- **Cause:** the player showed live remote video re-processed in the page
  (cloned track, frame reader and generator, canvas drawing per frame). That
  depends on browser and device behaviour for decoding, background
  processing and the player window, which the page does not control.
- **Decision:** browsers with only the video player show a still meeting sign
  drawn locally on a 480x270 canvas, sent as a frame only when the status
  changes. The window's size stays the system's choice. The remote-video path
  and its tests were removed (see the architecture notes). Earlier entries
  below describe that path.
- **Found on the way:** the background camera pause had a race: returning
  while the mute was still in flight let the resume see an unmuted track, skip
  the unmute, and then the mute landed: the others saw the initials for good
  and the page showed the camera off. Mute and unmute now run one step at a
  time, each checking visibility, camera generation, ownership and the track
  again after the SDK answers. A deferred-promise test fails against the
  previous code (with two more: a switch while paused, and leaving meanwhile;
  the last only by a renamed field).
- **Evidence:** end-to-end: the indicator opens alone and with sound only at
  480x270, keeps its stream and size through camera and focus changes, sends
  no frames in 2 s idle, and its stream ends when leaving; unit and mutation
  checks (8 of 9 guards fail a test when removed; the ninth is backed by a
  check that never enables a stopped track). Device behaviour: owner (M10).

## 2026-12-05 — Phone floating window changed size

- **Symptom (owner, Android):** after the 16:9 crop, the floating player's
  size and shape still varied; at times it grew to about 80% of the screen
  width. On computers the window stayed consistent.
- **Cause:** Android sizes the floating window from the video's shape and,
  when that shape changes, recomputes it keeping about the same area (a
  window that was tall becomes a wide one about 1.8 times as wide). The
  cropped frames still changed: their size followed the received quality and
  source (seen in the test: 360x202, then 640x360), and a frame that could
  not be cropped was shown whole, in its own shape. Cropping by narrowing the
  visible area is fragile on phones: hardware decoders deliver frames whose
  coded size is larger than the picture, and frames may carry a rotation.
- **Fix:** every frame is drawn into one fixed 960x540 canvas (cover, centred)
  and the canvas is sent on; a frame that cannot be drawn is skipped; a first
  dark picture gives the player its size at once.
- **Evidence:** end-to-end tests: the player's picture is exactly 960x540 for
  a portrait and a landscape camera and never fires `resize` across switches;
  with the previous feed they fail (360x202, 640x360). The Android window
  itself: owner check on the device (M10).

## 2026-12-05 — Phone floating player: stretched portrait video, enlarged tile ignored

- **Symptom (owner, Android):** the video player showed a portrait camera
  stretched wide, and showed the first participant although another one was
  enlarged in the page.
- **Cause:** the player kept the video it opened with while open (a design
  choice to avoid jumping), so enlarging someone later had no effect; and it
  played each remote track at its own shape, so the player's shape followed
  whichever video it opened with or changed while open.
- **Fix:** the player follows the enlarged tile while open; where the browser
  offers the video frame functions, it plays one generated track cut to 16:9
  from the chosen video, so its shape never changes. Gotcha met on the way:
  Chromium's simulated camera already sends 16:9 for Meety's 1280x720 request,
  so an aspect check against it passes without any crop; the end-to-end test
  gives the other visitor a drawn 360x640 camera instead.
- **Evidence:** unit tests (tile choice, crop rectangle); the end-to-end
  check gets 16:9 with the crop and fails (0.5625) with it turned off; a
  three-person end-to-end test sees the open player change to the enlarged
  participant.

## 2026-12-05 — A replaced floating window closed without telling

- **Symptom:** in a probe with Playwright's Chromium, a second
  `documentPictureInPicture.requestWindow()` from the same page closed the
  first window, but the first window fired no `pagehide`; only its `closed`
  property turned true. Code waiting for `pagehide` would keep showing the
  placeholder for a window that no longer exists.
- **Fix:** the floating view also checks `closed` twice a second while a
  window is open.
- **Evidence:** the probe (2026-12-05); a unit test closes a fake window
  without the event, and it fails when the check is removed.

## 2026-12-05 — The own camera went black for the others in the background (phones)

- **Symptom:** on a phone with the camera on, about 5 s after leaving the
  browser (also with the floating view open), the others saw a black
  picture (observed by the owner); from the source, it could also stay black
  after returning while the switch showed on.
- **Cause:** livekit-client 2.26.1 sets `enabled = false` on the local camera
  of mobile browsers when the page has been hidden for 5 s, and resumes only
  tracks the SDK captured itself (by restarting them). Meety captures its own
  tracks, so nothing resumed them, and a disabled track sends black frames.
- **Fix:** after the same 5 s the session mutes the camera publication (the
  others see the initials; for application-provided tracks the SDK's mute
  neither stops nor restarts the camera) and unmutes and re-enables it when
  the page is visible again; nothing new is captured.
- **Evidence:** `LocalVideoTrack.handleAppVisibilityChanged`,
  `LocalTrack.handleAppVisibilityChanged` and `LocalVideoTrack.mute` in the
  pinned SDK; unit tests fail without the fix; an end-to-end test with a
  phone-like browser sees the initials on the other side and video again on
  return.

## 2026-12-04 — A click on a meeting control hung in end-to-end tests

- **Symptom:** the meeting-sounds test timed out on "Sounds: on" in 2 of 3
  runs; the page showed the button, pressed.
- **Cause:** meetings now open in full view, whose controls fade after 3 s
  and then ignore the pointer. Playwright checks that the button receives
  the click before it moves the mouse there, so the move that would wake
  the controls never happened. Runs that got there within 3 s passed.
- **Fix:** `enterMeeting` rests the pointer on the controls, as a person
  reaching for them would.
- **Evidence:** the same 2-in-3 failure with and without the change under
  test; 4 of 4 repeats and the whole suite pass with the fix.

## 2026-12-04 — The second camera switch on a computer failed

- **Symptom:** on a computer with a built-in and a USB camera, the first
  switch worked; the second said "That camera could not be started. You are
  still on the previous one." The browser console showed nothing.
- **Cause:** the built-in camera reports `facingMode: "user"`, so the switch
  took it for a phone and asked for the opposite side (`environment`), which
  no camera has.
- **Fix:** front/back flipping only when another camera is named for the
  opposite side (labels with back/rear or front); otherwise the switch moves
  to the other camera by its id.
- **Evidence:** a unit test with exactly these cameras fails without the fix.
  Chromium's simulated cameras report no side, so the end-to-end test of two
  cameras could not catch it.

## 2026-12-04 — The meeting opened as "You left the meeting" in development

- **Symptom:** with the development server (`npm run dev`), entering a
  meeting immediately showed "You left the meeting". Release builds worked.
- **Cause:** React StrictMode runs effects twice in development (setup,
  cleanup, setup). The cleanup left the meeting, and the second setup
  connected the same, already closed session.
- **Fix:** a session connects only once; leaving after an unmount waits for
  the next task and is cancelled when the same session is set up again.
- **Evidence:** a test with the real session under StrictMode ended with
  "left" before the fix.

## 2026-12-04 — Stopping a screen share while it started left its audio on

- **Symptom:** stopping a screen share right after starting it (while its
  audio was still being published) ended the video but kept the screen audio
  captured; the same happened to a camera turned off during publication.
- **Cause:** the start continued after each await without knowing that a
  stop had run in between.
- **Fix:** each stop of a source (microphone, camera, screen) increases a
  generation number; a start that sees a newer generation releases what it
  acquired.
- **Evidence:** session tests for both cases failed before the fix.

## 2026-12-03 — Every visitor behind two proxies shared one address

- **Symptom:** with an edge proxy in front of an ingress controller, one
  person's wrong creation codes locked everyone out of starting meetings.
- **Cause:** `X-Forwarded-For` was read for one trusted proxy only, so every
  visitor got the edge proxy's address and all shared the rate limits.
- **Fix:** the header is read from the right for as long as each hop is a
  trusted proxy; entries a visitor adds are ignored
  ([deployment.md](deployment.md#client-addresses-and-proxies)).
- **Evidence:** integration tests behind one and two trusted proxies (each
  visitor its own budget, added entries ignored); released in 0.1.2.

## 2026-12-03 — Release images reported a tag object as their commit

- **Symptom:** `/system/component-identity` of a release image named a
  commit that did not exist in the history.
- **Cause:** the publishing pipeline read the revision of the checked-out
  ref, which for an annotated tag is the tag object, not the commit.
- **Fix:** the pipeline writes `git rev-parse HEAD^{commit}`.
- **Evidence:** release 0.1.2 reports its commit.

## 2026-12-02 — Full view showed only the top of stacked videos

- **Symptom:** in full view on a 16:10 window (1280x800), two people are
  stacked in wide strips, and each strip showed the top of the video: faces
  were cut at the nose or the eyebrows instead of being cropped around the
  middle.
- **Cause:** a tile centers its content with CSS grid, but its implicit row
  grows to the content: the video (`height: 100%`) took its natural height
  (716 px in a 394 px strip) and started at the top, so `object-fit: cover`
  never cropped; the tile's `overflow: hidden` cut the rest.
- **Fix:** tiles and the focus button define one cell exactly their size
  (`grid-template: minmax(0, 1fr) / minmax(0, 1fr)`).
- **Evidence:** the full-view end-to-end test now also runs at 1280x800 and
  checks that each video fills its tile; it fails without the fix (video
  715.5 px in a 394 px tile) and passes with it. Found while generating the
  documentation screenshots with realistic faces; the earlier test pattern
  hid it.

## 2026-12-02 — Deployment check failed with 404 right after start

- **Symptom:** a deployment check run right after `docker compose up -d
  --wait` reported 404 for every request to `meet.*` (health, page, API),
  while `rtc.*` worked.
- **Cause:** Traefik adds a route only once the container reports healthy.
  `--wait` returned at the moment the app became healthy, before Traefik had
  processed that event; LiveKit had been healthy slightly longer.
- **Fix:** `deploy/compose/verify.sh` retries readiness for up to 30 seconds
  while Traefik answers 404; the deployment guide mentions the delay.
- **Evidence:** the same check a minute later passed every item; a probe from
  another machine at that time showed ready 200.

## 2026-12-02 — A full meeting only said "joining failed"

- **Symptom:** a third visitor in a two-person meeting saw "Joining the
  meeting failed".
- **Cause:** LiveKit refuses the participant ("room has exceeded its max
  participants" in its log) but the browser only sees the WebSocket close, so
  the client cannot know why. LiveKit's room list also reports participant
  counts 2–3 seconds late.
- **Fix:** the join endpoint checks the room's participant count and limit and
  answers 409 `conference-full`; joins within LiveKit's reporting delay still
  race, so the generic message now names the likely cause.
- **Evidence:** end-to-end test S17; LiveKit room list polled during a
  meeting (0, then 2 of 2 participants after about 3 s).

## 2026-12-02 — Videos flickered while someone spoke

- **Symptom:** while a participant talked and the speaking ring moved, the
  whole meeting view looked like it was reloading.
- **Cause:** every room event (active speakers change several times a
  second) rebuilt the snapshot with new media references; each video and
  audio element saw a "new" source and detached and re-attached its track,
  which empties and reloads the element.
- **Fix:** one media reference per track for its whole life
  (`src/meeting/mediaRefs.ts`); the speaking ring fades out with a delay. A
  browser test watching a remote video for `emptied` events and stream changes
  also found that remote unpublish events were not handled (a participant
  turning the microphone off still showed as on); the session now listens to
  them.
- **Evidence:** view test (one attach across repeated speaking changes);
  end-to-end scenario "Video is not reloaded when other state changes".

## 2026-12-02 — Joining failed from a browser on the host

- **Symptom:** in a Windows browser against the local stack, joining failed
  after a few seconds: LiveKit sent a leave with reason 14 (connection
  timeout); LiveKit logged `removing participant without connection`, ICE pair
  `127.0.0.1:7882` with 8 requests sent and 0 received. The end-to-end tests
  passed, because their browser ran inside Docker's network.
- **Cause:** the local presets advertised `127.0.0.1` as media address.
  Browsers never use the loopback interface for WebRTC, so the browser's checks
  never reached LiveKit.
- **Fix:** local presets take the machine's LAN address
  (`deploy/compose/set-local-ip.sh`) and publish the media ports on all
  interfaces; `ci/e2e.sh` keeps `127.0.0.1` for its containerized browser.
- **Evidence:** with `MEETY_RTC_NODE_IP` set to the LAN address the end-to-end
  suite passes (7/7); owner retest in the Windows browser.

## 2026-12-02 — Invitation keys in logs

- **Symptom:** a stack smoke test found the invitation key in the app's JSON
  logs and in LiveKit's info logs.
- **Cause:** ASP.NET Core request log scopes carry `RequestPath`
  (`/api/conferences/<key>/join`), and the JSON console formatter wrote scopes;
  LiveKit logs every RoomService call with the room name, which was the key.
- **Fix:** console scopes off (`IncludeScopes: false`, checked by a test); the
  LiveKit room name is a SHA-256 hash of the key.
- **Evidence:** log-safety integration test; stack smoke test greps app and
  LiveKit logs for name, key and token: 0 matches.

## 2026-12-02 — A non-JSON body returned 404 instead of 415

- **Symptom:** `PUT /api/identity` with a form body answered 404.
- **Cause:** endpoint routing dropped the JSON-only endpoint and the catch-all
  404 route for `/api` matched instead.
- **Fix:** the API middleware rejects non-JSON bodies with 415 before routing
  to endpoints.

## 2026-12-01 — LiveKit ignored its keys and its config file

- **Symptom:** `livekit-server` v1.13.11 exited with "one of key-file or keys
  must be provided" although `LIVEKIT_KEYS="key: secret"` (or `--keys`) was set;
  with `LIVEKIT_CONFIG` plus a mounted `--config` file, settings from the file
  (TURN ports, JSON logging) were missing ("invalid TURN ports").
- **Cause:** observed behavior of this version: the keys variable is parsed
  (a malformed value gives a parse error) but not used; a config body replaces
  the config file instead of merging with it.
- **Fix:** Compose renders the complete LiveKit configuration, including
  `keys:`, into `LIVEKIT_CONFIG` from `.env` values.
- **Evidence:** container runs with each variant on 2026-12-01; the final form
  started with TURN on 3478/5349 and JSON logs.

## 2026-12-01 — Traefik router names stayed literal

- **Symptom:** rendered labels contained `traefik.http.routers.${COMPOSE_PROJECT_NAME:-meety}-rtc.rule`.
- **Cause:** Compose interpolates values, not mapping keys.
- **Fix:** labels use list syntax (`- "key=value"`), where the whole item is a value.
- **Evidence:** `docker compose config` shows `traefik.http.routers.meety-rtc.rule`.

## 2026-12-01 — Docker build failed on `RUN --mount`

- **Symptom:** "the --mount option requires BuildKit" with a Docker engine
  without the buildx plugin.
- **Fix:** the Dockerfile uses no BuildKit-only syntax, so it builds with any
  builder (cache mounts can return once every builder has BuildKit).

## 2026-12-01 — `COMPOSE_FILE` with two files failed on Windows

- **Symptom:** "compose file `compose.yaml:compose.build.yaml` ... cannot find the file".
- **Cause:** Compose on Windows separates `COMPOSE_FILE` entries with `;`.
- **Fix:** every `.env` example sets `COMPOSE_PATH_SEPARATOR=:`.
