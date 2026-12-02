# Journal: What Broke

Problems met while building and running Meety, newest first: symptom, cause,
fix, evidence. Read it before debugging something similar.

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
