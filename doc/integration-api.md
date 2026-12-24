# Integration API

Other applications (a booking system, a calling app) can create Meety
meetings from a server they trust, ask whether they run and who is
connected, and end them. Meety does not know why a meeting is wanted:
scheduling, calendars, contacts, ringing and sending links stay in the
calling application.

The API is optional and off until the operator configures at least one
integration ([configuration.md](configuration.md#server-settings),
`Meety:Integrations:N`). Without one every `/integration` path answers 404.

## Contents

- [How it is used](#how-it-is-used)
- [Reference](#reference)
- [Access](#access)
- [Scheduled meeting](#scheduled-meeting)
- [Meetings](#meetings)
- [Meeting status](#meeting-status)
- [Admissions](#admissions)
- [Ending a meeting](#ending-a-meeting)
- [Notifications](#notifications)
- [Answer fields](#answer-fields)
- [Errors and retries](#errors-and-retries)
- [Compatibility](#compatibility)
- [What the participants see](#what-the-participants-see)

## How it is used

A calling application creates a meeting under its own reference, for example
the call's identifier, and asks from time to time whether it still runs:

```mermaid
sequenceDiagram
    participant A as Your application
    participant M as Meety
    A->>M: POST /integration/v1/meetings {"reference":"call-42"}
    M-->>A: 201 with id and occurrence
    loop every 30 seconds at most, while you need to know
        A->>M: GET /integration/v1/meetings/call-42
        M-->>A: running, with its connections
    end
    A->>M: DELETE /integration/v1/meetings/call-42?occurrence=o_…
    M-->>A: 204
```

A booking system asks for a link to a planned time, stores it and sends it.
Nothing exists in Meety until somebody joins:

```mermaid
sequenceDiagram
    participant P as People
    participant A as Your application
    participant M as Meety
    A->>M: POST /integration/v1/scheduled-meetings with the times
    M-->>A: 201 with key and url
    Note over A: store the url, Meety cannot produce it again
    A->>P: url, for example in an invitation
    P->>M: open the link and join, from opensAt on
    Note over M: the first person starts the meeting
```

## Reference

While the API is on, its OpenAPI 3.1 document is at
`/integration/openapi/v1.json`, for client generators and API tools. With
`Meety:Integration:ReferencePage` set, `/integration/reference` shows the
same contract as a page where requests can be tried with a key. Both name
the server's version and commit, and need no key.

The same document, for this version of the source, is in the repository:
[api/integration-openapi-v1.json](api/integration-openapi-v1.json) (the
server's version and commit replaced by placeholders). The tests compare it
with the server's, so it changes only with the contract.

| Method and path | Operation |
| --- | --- |
| `POST /integration/v1/scheduled-meetings` | [Scheduled meeting](#scheduled-meeting): a link for a planned time |
| `POST /integration/v1/meetings` | [Meetings](#meetings): create a meeting, or find the one running |
| `GET /integration/v1/meetings` | [Meeting status](#meeting-status): your running meetings |
| `GET /integration/v1/meetings/{id}` | [Meeting status](#meeting-status): is this meeting running, and who is connected? |
| `POST /integration/v1/meetings/{id}/admissions` | [Admissions](#admissions): let one person in |
| `DELETE /integration/v1/meetings/{id}/connections/{connection}` | [Admissions](#admissions): disconnect one connection |
| `DELETE /integration/v1/meetings/{id}` | [Ending a meeting](#ending-a-meeting) |

## Access

Send a configured key on every request:

```http
Authorization: Bearer <key>
```

Each key belongs to one integration. An integration sees and changes only
the meetings it created; another integration's references are separate,
even when they are equal. An integration may have two keys at once, to
change a key without a pause. Keep keys on servers, never in browsers or mobile apps. Call the API
from your server to Meety's public address (`Meety:PublicBaseUrl`); the
operator may limit `/integration` to your addresses at their proxy.

Bodies are JSON (`Content-Type: application/json`), at most 16 KiB.
Answers are JSON and never cached; errors are
[ProblemDetails](https://www.rfc-editor.org/rfc/rfc9457) with a stable
`type`.

## Scheduled meeting

A link for a meeting at a planned time. Nothing is created now and Meety
stores nothing. The link starts the meeting when someone joins between
`opensAt` and `endsAt`. While the meeting runs, everyone with the link
joins it, also after `endsAt`. After `endsAt` a meeting that is no longer
running cannot be started again.

```sh
curl -sS https://meet.example.com/integration/v1/scheduled-meetings \
  -H "Authorization: Bearer $MEETY_API_KEY" \
  -H "Content-Type: application/json" \
  -d '{"startsAt":"2026-12-14T09:00:00Z","endsAt":"2026-12-14T10:00:00Z","opensAt":"2026-12-14T08:45:00Z"}'
```

| Field | Required | Meaning |
| --- | --- | --- |
| `startsAt` | yes | Planned start, ISO 8601 with an offset (`Z` or `+01:00`) |
| `endsAt` | yes | Planned end; after it the link no longer starts the meeting |
| `opensAt` | no | From when the link may start the meeting; default 15 minutes before the start. A time in the past means "now". Use the time of the request for "any time before" |

Times are rounded down to whole seconds. The end must be after the start,
at most `Meety:Scheduling:MaxHours` (default 12) later and at most
`Meety:Scheduling:MaxDaysAhead` (default 90) days from now. A start in the
past is allowed (the meeting is then open at once).

```http
HTTP/1.1 201 Created
Content-Type: application/json

{
  "key": "AR…",
  "url": "https://meet.example.com/conference/AR…",
  "testMeeting": false,
  "schedule": {
    "opensAt": "2026-12-14T08:45:00+00:00",
    "startsAt": "2026-12-14T09:00:00+00:00",
    "endsAt": "2026-12-14T10:00:00+00:00",
    "now": "2026-12-07T15:02:11+00:00",
    "state": "notYetOpen",
    "running": false
  },
  "launch": null
}
```

Send `url` to the participants: one link for everyone. Anyone with it can
join; it cannot be withdrawn one by one. Store it if you need it again,
because Meety cannot produce it a second time. It needs the operator's
signing secret; without one this operation answers 404.

## Meetings

A meeting created now, for example when a call is answered. All fields are
optional, and so is the body:

```sh
curl -sS -X POST https://meet.example.com/integration/v1/meetings \
  -H "Authorization: Bearer $MEETY_API_KEY" \
  -H "Content-Type: application/json" \
  -d '{"reference":"call-42","access":"restricted","maxConnections":2}'
```

```http
HTTP/1.1 201 Created
Location: /integration/v1/meetings/call-42

{ "id": "call-42", "occurrence": "o_…", "access": "restricted", "createdAt": "…", "endsBy": "…", "link": null }
```

| Field | Default | Meaning |
| --- | --- | --- |
| `reference` | chosen by Meety (`m_…`) | Your name for the meeting: 1 to 128 letters, digits or `-._~:`. It is the `id` in the other paths |
| `access` | `open` | `open`: whoever has the meeting's link enters. `restricted`: only people you admit |
| `createBefore` | none | A time (ISO 8601): after it, the request answers 410 and creates nothing |
| `startTimeoutSeconds` | the server's | How long the meeting waits for its first connection, 1 to 86400 |
| `departureTimeoutSeconds` | the server's | How long it stays after the last connection has left, 1 to 86400 |
| `maxConnections` | the operator's limit | At most this many connections, within the operator's limit |
| `maxDurationMinutes` | the operator's limit (24 hours by default) | The meeting ends at `endsBy` at the latest (Meety checks every minute), also with people in it |

The request can be repeated safely. While a meeting with the reference
runs, Meety answers `200` with it, if it was asked for with the same
fields, and `409` `urn:meety:reference-conflict` otherwise; nothing changes
then. Once it has ended, the same reference creates a new meeting with a
new `occurrence`. `occurrence` tells one meeting under a reference from
the next: keep it, and pass it when you end the meeting.

An `open` meeting's answer has a `link` for everybody: whoever has it enters
under a name of their own while this occurrence runs. A `restricted` meeting
has none; people enter with [admissions](#admissions) only.

Meety stores no meetings: they live in the media server only. Of a meeting
that has ended nothing remains.

## Meeting status

Is a meeting running, and who is connected?

```sh
curl -sS https://meet.example.com/integration/v1/meetings/call-42 \
  -H "Authorization: Bearer $MEETY_API_KEY"
```

```http
HTTP/1.1 200 OK

{ "id": "call-42", "state": "running", "occurrence": "o_…", "createdAt": "…", "policies": "known",
  "access": "restricted", "endsBy": "…",
  "connections": [ { "participant": "p_…", "connection": "c_…", "joinedAt": "…" } ] }
```

| Answer | Means |
| --- | --- |
| `200`, `state` `running` | The meeting exists. People may be in it, or nobody has come yet |
| `200`, `state` `absent` | There is no such meeting now: it has ended, or never existed. Only `id` and `state` are set |
| `503` | **Not known.** Never read it as "ended"; ask again later |

With `policies` `unknown` the meeting runs but Meety cannot read its
settings (for example after the operator changed secrets): `access` and
`endsBy` are then `null`, and creating it again answers 409 until it ends.

`GET /integration/v1/meetings` lists your running meetings with `id`,
`occurrence`, `createdAt` and the number of `connections`.

- Asking does not start a meeting, change it or keep it alive.
- The end shows with a delay: an empty meeting stays until its timeouts
  have passed.
- Ask every 30 seconds at most per meeting, and only while you need to know.
  Few questions are answered at the same time; more get `503`
  `urn:meety:server-busy`, so that they never hold up people who want to join.

## Admissions

An admission lets one person in, as one connection: with a personal link for
Meety's page, with media credentials for a client of your own, or both.

```sh
curl -sS https://meet.example.com/integration/v1/meetings/call-42/admissions \
  -H "Authorization: Bearer $MEETY_API_KEY" \
  -H "Content-Type: application/json" \
  -d '{"participant":"caller","displayName":"Alice Berg","camera":true,"microphone":true,"joinDirectly":true}'
```

```http
HTTP/1.1 200 OK

{ "participant": "p_…", "connection": "c_…", "expiresAt": "…",
  "link": "https://meet.example.com/join#…", "credentials": null }
```

| Field | Default | Meaning |
| --- | --- | --- |
| `displayName` | required | The name the others see: 1 to 64 characters, without control or invisible characters |
| `participant` | none | Your value for this person in this meeting, 1 to 128 characters, such as `caller`. The same value gives the same `participant`; without it every admission is a participant of its own |
| `deliver` | `link` | `link`, `credentials` or `both` |
| `camera`, `microphone` | `false` | Link: devices on when entering |
| `sound` | `true` | Link: the others are heard from the start |
| `joinDirectly` | `false` | Link: enter at once, without the **Ready to join?** screen |
| `expiresInSeconds` | `300` | Link: how long it can be used to enter, at most 900 |
| `onLeave` | `stay` | Link: `stay`, `close` (the tab), `return` (to `returnUrl`) or `closeOrReturn` |
| `returnUrl` | none | With `return` or `closeOrReturn` only: an address within the integration's return origins (`Meety:Integrations:N:ReturnOrigins`) |

- **One admission, one connection.** The same link opened again (a reload,
  or a second device) is the same connection: the later one replaces the
  earlier. Other admissions of the same participant are connections of their
  own; a participant may have `Meety:Integration:MaxConnectionsPerParticipant`
  (default 4) at a time.
- **The link is a key.** Whoever has it enters as this person until
  `expiresAt`: give it to that person only. Its secret part is in the
  fragment (after `#`), which browsers do not send in addresses; Meety never
  logs it. It enters only this occurrence: once the meeting has ended, the
  link no longer works, also if the reference is used again.
- **Credentials** are LiveKit's address and a token for one of
  [LiveKit's SDKs](https://docs.livekit.io/reference/): `{ "serverUrl", "accessToken", "expiresInSeconds" }`.
  The token is for entering within `expiresInSeconds` (300); a connection that
  exists goes on after it. A token cannot be withdrawn.
- Asking for a full meeting answers `409` `urn:meety:conference-full` (best
  effort: entering can still fail when others came at the same time).

`DELETE /integration/v1/meetings/{id}/connections/{connection}` disconnects
one connection; the others stay, and Meety's page does not reconnect. It
withdraws nothing: an admission that is still valid can enter again. The
answer is always `204`.

## Ending a meeting

```sh
curl -sS -X DELETE "https://meet.example.com/integration/v1/meetings/call-42?occurrence=o_…" \
  -H "Authorization: Bearer $MEETY_API_KEY"
```

Everyone connected leaves at once. The answer is always `204`, also when the
meeting no longer runs. With `occurrence`, only that occurrence ends: a
later meeting under the same reference is left alone. Without it, whatever
meeting runs under the reference ends.

## Notifications

With `Meety:Integrations:N:NotificationUrl`, Meety tells your server what
happens in your meetings: a `POST` with a JSON body.

| `type` | When | Fields besides the common ones |
| --- | --- | --- |
| `connection.joined` | A connection entered | `participant`, `connection`, `joinedAt` |
| `connection.left` | A connection left | `participant`, `connection`, `reason`: `left` (by the person), `removed` (by you), `replaced` (the same admission entered again), `ended` (the meeting ended), `lost` (the connection broke; about 20 s after a device vanished), `unknown` |
| `meeting.ended` | The meeting ended | `reason`: `deleted` (by you or at `endsBy`), `idle` (nobody came or everybody left), `shutdown` (rarely sent), `unknown` |

Every notification has `id`, `type`, `occurredAt`, `meeting` (the id) and
`occurrence`:

```json
{ "id": "n_…", "type": "connection.left", "occurredAt": "…", "meeting": "call-42",
  "occurrence": "o_…", "participant": "p_…", "connection": "c_…", "reason": "left" }
```

- **Check the signature** before you act. The header
  `Meety-Signature: t=<seconds>,k=<key id>,v1=<hex>` carries the time, the
  key id (`NotificationKeyId`) and HMAC-SHA256 over `t` + `.` + the body
  with `NotificationSecret`, in lower-case hex. Accept it only when `t` is
  within five minutes of your clock, and compare in fixed time.
- **They are hints.** Answer any `2xx` quickly. Meety tries again for about
  two minutes on other answers (except `4xx` other than 408 and 429), then
  drops it; a restart of Meety, or of the media server, loses them. The same
  event may come twice with the same `id`. Confirm with a
  [status](#meeting-status) before you rely on one, and ignore types you do
  not know.
- There is no `meeting.started` and no order across meetings.

## Answer fields

Times are ISO 8601 with an offset; treat unknown fields as possible later
additions and ignore them.

A meeting (`200` or `201` from `POST /meetings`):

| Field | Meaning |
| --- | --- |
| `id` | The reference |
| `occurrence` | This meeting under the reference (`o_…`) |
| `access` | `open` or `restricted` |
| `createdAt` | When the meeting was created |
| `endsBy` | When it ends at the latest |

A connection in a status: `participant` (`p_…`, the same for one person in
one meeting), `connection` (`c_…`, one per entry) and `joinedAt`.

A scheduled meeting answers `201 Created` with:

| Field | Meaning |
| --- | --- |
| `key` | The meeting's key, the last part of `url` |
| `url` | The link to send to the participants |
| `testMeeting` | Always `false` here (only the operator's test meeting has `true`) |
| `schedule` | See below |
| `launch` | Always `null` |

`schedule`, as the server saw it when answering:

| Field | Meaning |
| --- | --- |
| `opensAt`, `startsAt`, `endsAt` | The planned times, rounded to whole seconds |
| `now` | The server's time of the answer; compare with it, not with your clock |
| `state` | `notYetOpen` (before `opensAt`), `early` (before `startsAt`), `open` (until `endsAt`), `overtime` (after `endsAt`, still running), `ended` |
| `running` | Whether the meeting is running now (`false` in a fresh answer) |

## Errors and retries

| Status | `type` | What to do |
| --- | --- | --- |
| 400 | `urn:meety:invalid-meeting` (with `field`) | Fix the request; do not retry |
| 400 | `urn:meety:invalid-admission` (with `field`) | Fix the request; do not retry |
| 400 | `urn:meety:invalid-schedule` (with `field`) | Fix the request; do not retry |
| 401 | `urn:meety:api-key-invalid` | Check the key |
| 404 | — | The API or scheduled meetings are off on this server, or it does not have this operation |
| 404 | `urn:meety:conference-not-found` | [Admissions](#admissions): no such meeting runs now |
| 409 | `urn:meety:reference-conflict` | A meeting with this reference runs with other settings. Use another reference, or end it first |
| 409 | `urn:meety:conference-full`, `urn:meety:participant-limit` | [Admissions](#admissions): no place now, or this participant has the most connections allowed. Tell the user, or remove a connection |
| 409 | `urn:meety:policies-unknown` | [Admissions](#admissions): Meety cannot read the meeting's settings (after its key ring was replaced). End it and create it again |
| 410 | `urn:meety:too-late` | `createBefore` has passed; nothing was created |
| 413, 415 | — | Body too large, or not JSON; nothing is created |
| 429 | `urn:meety:rate-limited` | Too many wrong keys from your address; wait for `Retry-After` |
| 503 | `urn:meety:server-busy` | Retry after `Retry-After` (2 s) |
| 503 | `urn:meety:media-unavailable` | The media server did not answer. Retry later; a creation may have taken place, and repeating it is safe |

Creating, asking and ending can always be repeated. A repeated scheduled
request returns a second, equally valid link (use the one you stored).
Retry only on 503 or a network error, a few times with a pause.

## Compatibility

**Before Meety 1.0.0 there is no promise.** A release may change the API so
that an application has to be changed too. The [changelog](../CHANGELOG.md)
then says so at the top of the release. Therefore run a fixed version of Meety,
such as `0.4.3` and not `latest`, and read the changelog before updating it.

**From Meety 1.0.0 on,** an application written for one release keeps working
with later releases, as long as it uses `/integration/v1`. The API's version is
the one in the path; it does not follow Meety's release version. The rest of
this section describes this promise.

| May change in `v1` at any time | Needs a new version (`v2`) |
| --- | --- |
| New operations | Removing or renaming an operation or a field |
| New optional fields and parameters in requests | A new required field or parameter |
| New fields in answers | Another type or meaning of a field; an answer field that may now be `null` or missing |
| New error `type` values, with a fitting status | Another status for the same situation; a new value in a fixed list, such as `state` |
| Higher limits | Lower fixed limits |

What this asks of your application, already today:

- Ignore fields you do not know.
- Treat an error `type` you do not know by its status.
- Expect limits that the operator sets, such as the longest planned meeting,
  to differ between servers.

When a new version of the API is released as stable, the old one is deprecated
in the [changelog](../CHANGELOG.md) and stays until **both** six months and two
minor releases have passed. The changelog names the release that removes it.

A security problem may force an incompatible change without this delay. The
changelog then says so at the top of the release.

The promise covers releases. Images built from branches (`dev`, `feature-…`)
can change on any day.

## What the participants see

The link opens Meety's normal meeting page: name, devices off until they
choose otherwise, **Join meeting**. For a scheduled meeting the page also
shows the planned time in the visitor's time zone (the device's, or one they
chose) and its state: not open
yet (with the opening time), early, open, after the planned time (joining
still possible), or ended.
