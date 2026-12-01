# Journal: What Broke

Problems met while building and running Meety, newest first: symptom, cause,
fix, evidence. Read it before debugging something similar.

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
