# Integration API

For people who connect another application to Meety: a calling app, a
booking system, a help desk. The application creates meetings from a server
it trusts, lets people in, learns who is connected and ends the meetings.
Meety does not know why a meeting is wanted: scheduling, calendars, contacts,
ringing and sending links stay in the application.

- [Overview](#overview)
- [Try it in five minutes](#try-it-in-five-minutes)
- [Basics](#basics): address, keys, bodies and answers, repeating requests
- [The life of a meeting](#the-life-of-a-meeting)
- [What an integration keeps](#what-an-integration-keeps)
- [States of a meeting](#states-of-a-meeting)
- [Notifications](#notifications)
- [All requests](#all-requests)
- [Problems](#problems) and [limits](#limits)
- [What the participants see](#what-the-participants-see)
- [What may change](#what-may-change)
- [Checklist for an integration](#checklist-for-an-integration)

The exact description for tools and generated code is
[integration-openapi-v1.json](api/integration-openapi-v1.json) (OpenAPI 3.1).
What each request answers in each state of a meeting is in
[meeting-states.json](api/meeting-states.json).

The API is optional and off until the operator configures at least one
integration ([configuration.md](configuration.md#server-settings),
`Meety:Integrations:N`). Without one every `/integration` path answers 404.

## Overview

```mermaid
flowchart LR
    A[Your server]
    M[Meety]
    P[People: Meety's page or your client]
    A -- "1. requests: create, admit, ask, end" --> M
    M -- "2. notifications: something has happened" --> A
    A -- "3. a link or credentials" --> P
    P -- "4. take part" --> M
```

1. **Requests** create a meeting under your own reference, let one person in
   at a time, ask who is connected, and end it. Meety alone knows whether a
   meeting runs.
2. **Notifications** (optional) tell your server that a connection joined or
   left, or that a meeting ended. They are hints: a lost one does no harm,
   because a [status](#meeting-status) says what is true.
3. **Admissions** give a person a link to Meety's page, or media credentials
   for a client of your own.
4. **The meeting** takes place in Meety's media server. Meety stores no
   meetings: of a meeting that has ended nothing remains.

## Try it in five minutes

You need a running Meety with an integration configured (for example the
local stack with `MEETY_INTEGRATION_ID` and `MEETY_INTEGRATION_API_KEY` set,
[configuration.md](configuration.md#server-settings)) and its key:

```bash
export MEETY_URL=http://127.0.0.1:8080
export MEETY_API_KEY=<integration key>
```

### With curl

Create a meeting, let Alice in, look who is there, end it:

```bash
curl -sS -X POST "$MEETY_URL/integration/v1/meetings" \
  -H "Authorization: Bearer $MEETY_API_KEY" -H "Content-Type: application/json" \
  -d '{"reference":"call-42"}'
# 201 {"id":"call-42","occurrence":"o_…","access":"open",…,"link":"…/join#…"}

curl -sS -X POST "$MEETY_URL/integration/v1/meetings/call-42/admissions" \
  -H "Authorization: Bearer $MEETY_API_KEY" -H "Content-Type: application/json" \
  -d '{"displayName":"Alice","camera":true,"microphone":true,"joinDirectly":true}'
# 200 {"participant":"p_…","connection":"c_…","expiresAt":"…","link":"…/join#…"}
```

Open the admission's `link` in a browser: Alice enters at once with camera
and microphone. Open the meeting's common `link` in another browser, give a
name and join. Then:

```bash
curl -sS "$MEETY_URL/integration/v1/meetings/call-42" -H "Authorization: Bearer $MEETY_API_KEY"
# 200 {"id":"call-42","state":"running",…,"connections":[{…},{…}]}

curl -sS -X DELETE "$MEETY_URL/integration/v1/meetings/call-42" -H "Authorization: Bearer $MEETY_API_KEY"
# 204; both pages say that the meeting has ended
```

### With the example client

[example-media-client.py](api/example-media-client.py) takes part without a
browser, with credentials from an admission. It plays a tone, says whom it
hears, and leaves after a minute:

```bash
pip install livekit==1.3.0
python3 doc/api/example-media-client.py --meeting call-42
```

It prints the meeting's common link: open it in a browser, and the page and
the client hear each other.

## Basics

### Address and description

Call the API from your server at Meety's public address
(`Meety:PublicBaseUrl`) under `/integration/v1`. The operator may limit
`/integration` to your addresses at their proxy.

While the API is on, its OpenAPI document is at
`/integration/openapi/v1.json`. With `Meety:Integration:ReferencePage` set,
`/integration/reference` shows the same contract as a page where requests
can be tried with a key. Both name the server's version and commit, and need
no key. The copy in this repository has placeholders for version and commit;
the tests compare it with the server's, so it changes only with the contract.

### Keys

Send a configured key on every request:

```http
Authorization: Bearer <key>
```

Each key belongs to one integration. An integration sees and changes only
the meetings it created; another integration's references are separate,
even when they are equal. An integration may have two keys at once, to
change a key without a pause. Keep keys on servers, never in browsers or
mobile apps.

### Bodies and answers

Bodies are JSON (`Content-Type: application/json`), at most 16 KiB. Answers
are JSON and never cached; errors are
[ProblemDetails](https://www.rfc-editor.org/rfc/rfc9457) with a stable `type`
([Problems](#problems)). Times are ISO 8601 with an offset. Ignore fields you
do not know.

### Repeating requests

Creating, asking, admitting, removing and ending can always be repeated.
Creating again finds the running meeting; ending a meeting that has ended
answers `204`. Retry only on `503` or a network error, a few times with a
pause (`Retry-After` when given). A repeated admission is a new admission:
the one you did not receive is never used.

## The life of a meeting

A calling application creates a meeting when a call is answered, admits the
two people, and ends it when the call is over:

```mermaid
sequenceDiagram
    participant P as People
    participant A as Your server
    participant M as Meety
    A->>M: POST /meetings {"reference":"call-42","access":"restricted"}
    M-->>A: 201 id, occurrence
    A->>M: POST /meetings/call-42/admissions {"participant":"caller",…}
    M-->>A: 200 link
    A->>P: link (to that person only)
    P->>M: open the link, enter
    M-->>A: connection.joined
    P->>M: leave
    M-->>A: connection.left, reason left
    A->>M: DELETE /meetings/call-42?occurrence=o_…
    M-->>A: 204
    M-->>A: meeting.ended, reason deleted
```

- **Creating** is safe to repeat: while the meeting runs, the same request
  finds it. A meeting that nobody joins ends after its start timeout; an
  empty one after its departure timeout; at `endsBy` every meeting becomes due
  to end (see [the end](#the-end-of-a-meeting)).
- **Admitting** gives one person one connection. Admit each person when they
  are about to enter: a link can be used for at most 15 minutes.
- **Asking** (`GET /meetings/{id}`) says what is true now. Ask only while
  you need to know, every 30 seconds at most per meeting.
- **Ending** disconnects everyone at once. With `occurrence`, a later meeting
  under the same reference is left alone.

A booking system asks for a link to a planned time instead, stores it and
sends it. Nothing exists in Meety until somebody joins:

```mermaid
sequenceDiagram
    participant P as People
    participant A as Your server
    participant M as Meety
    A->>M: POST /scheduled-meetings with the times
    M-->>A: 201 key and url
    Note over A: store the url: Meety cannot produce it again
    A->>P: url, for example in an invitation
    P->>M: open the link and join, from opensAt on
    Note over M: the first person starts the meeting
```

## What an integration keeps

| What | Why |
| --- | --- |
| The key | On your server only |
| Your reference of each meeting | It is the meeting's `id` in every path |
| The `occurrence` | It tells one meeting under a reference from the next; pass it when you end the meeting, and compare it in notifications |
| Your `participant` values | The same value gives the same `participant` (`p_…`) in one meeting |
| `participant` and `connection` of each admission | To recognise them in a status or a notification, and to remove a connection |
| The `id` of each notification | To ignore one that comes twice |
| A scheduled meeting's `url` | Meety cannot produce it again |

Not worth keeping: admission links and credentials (they expire within
minutes; admit again), and the common `link` beyond the meeting's life.

## States of a meeting

To an integration a meeting is either **absent** (it ended, or never
existed: nothing of it remains) or **running**. A running meeting's
`policies` are `known`, or `unknown` when Meety cannot read its settings
(after the operator replaced its secrets).

```mermaid
stateDiagram-v2
    [*] --> running: create (201)
    running --> running: create with the same settings (200), admit, remove a connection
    running --> absent: end, endsBy, nobody came, everybody left
    absent --> running: create again: a new occurrence
```

| Request | absent | running | running, policies unknown |
| --- | --- | --- | --- |
| Create | `201`, then running | `200`; other settings `409` `reference-conflict` | `409` `reference-conflict` |
| Status | `200` `absent` | `200` `running` | `200` `running`, `access` and `endsBy` `null` |
| Admit | `404` `conference-not-found` | `200`; or `409` `conference-full`, `participant-limit` | `409` `policies-unknown` |
| Remove a connection | `204` | `204` | `204` |
| End | `204` | `204`, then absent | `204`, then absent |

Any request may answer `503`: **not known**. Never read it as "ended"; ask
again later. [meeting-states.json](api/meeting-states.json) has the same
table for programs; the tests check it against the server. An unreadable
meeting can only be ended: create it again afterwards.

The end shows with a delay: an empty meeting stays until its timeouts have
passed.

### The end of a meeting

At `endsBy` the meeting becomes due to end. Meety checks at startup and once a
minute while it is healthy, and then ends it with the people in it; an outage
of Meety or LiveKit delays this until they are back. A meeting that cannot be
ended in one check is tried again at the next one, without holding up the
others. Until it has ended, the meeting answers as running and admissions
still work: do not rely on `endsBy` as an exact cutoff.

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
  event may come twice with the same `id`. Meety sends at most 4 to your
  endpoint at a time, and a slow endpoint delays only its own notifications,
  not those of other integrations. Confirm with a
  [status](#meeting-status) before you rely on one, and ignore types you do
  not know.
- There is no `meeting.started` and no order across meetings.

## All requests

| Method and path | Operation |
| --- | --- |
| `POST /integration/v1/meetings` | [Create a meeting](#create-a-meeting), or find the one running |
| `GET /integration/v1/meetings` | [List](#meeting-status) your running meetings |
| `GET /integration/v1/meetings/{id}` | [Meeting status](#meeting-status): is it running, and who is connected? |
| `POST /integration/v1/meetings/{id}/admissions` | [Admissions](#admissions): let one person in |
| `DELETE /integration/v1/meetings/{id}/connections/{connection}` | [Remove a connection](#remove-a-connection) |
| `DELETE /integration/v1/meetings/{id}` | [End a meeting](#end-a-meeting) |
| `POST /integration/v1/scheduled-meetings` | [Scheduled meeting](#scheduled-meeting): a link for a planned time |

### Create a meeting

All fields are optional, and so is the body:

```bash
curl -sS -X POST https://meet.example.com/integration/v1/meetings \
  -H "Authorization: Bearer $MEETY_API_KEY" -H "Content-Type: application/json" \
  -d '{"reference":"call-42","access":"restricted","maxConnections":2}'
```

```http
HTTP/1.1 201 Created
Location: /integration/v1/meetings/call-42

{ "id": "call-42", "occurrence": "o_…", "access": "restricted", "createdAt": "…", "endsBy": "…", "link": null }
```

| Field | Default | Meaning |
| --- | --- | --- |
| `reference` | chosen by Meety (`m_…`) | Your name for the meeting: 1 to 128 letters, digits or `-._~:`, not `.` or `..`. It is the `id` in the other paths |
| `access` | `open` | `open`: whoever has the meeting's link enters. `restricted`: only people you admit |
| `createBefore` | none | A time: after it, the request answers 410 and creates nothing |
| `startTimeoutSeconds` | the server's | How long the meeting waits for its first connection, 1 to 86400 |
| `departureTimeoutSeconds` | the server's | How long it stays after the last connection has left, 1 to 86400 |
| `maxConnections` | the operator's limit | At most this many connections, within the operator's limit |
| `maxDurationMinutes` | the operator's limit (24 hours by default) | The meeting becomes due to end at `endsBy`, also with people in it ([the end](#the-end-of-a-meeting)) |

While a meeting with the reference runs, the same request answers `200` with
it; other fields answer `409` `urn:meety:reference-conflict` and change
nothing. Once it has ended, the reference creates a new meeting with a new
`occurrence`. Integration meetings do not count against the server's cap on
meetings started from its home page.

The answer: `id` (the reference), `occurrence` (`o_…`), `access`,
`createdAt`, `endsBy`, and for an `open` meeting a common `link`: whoever has
it enters under a name of their own while this occurrence runs. Keep it
confidential like the meeting. A `restricted` meeting has none.

### Meeting status

```bash
curl -sS https://meet.example.com/integration/v1/meetings/call-42 \
  -H "Authorization: Bearer $MEETY_API_KEY"
```

```http
HTTP/1.1 200 OK

{ "id": "call-42", "state": "running", "occurrence": "o_…", "createdAt": "…", "policies": "known",
  "access": "restricted", "endsBy": "…",
  "connections": [ { "participant": "p_…", "connection": "c_…", "joinedAt": "…" } ] }
```

With `state` `absent` only `id` and `state` are set. With `policies`
`unknown`, `access` and `endsBy` are `null` ([states](#states-of-a-meeting)).
A connection has `participant` (`p_…`, the same for one person in one
meeting), `connection` (`c_…`, one per admission) and `joinedAt`.

`GET /integration/v1/meetings` lists your running meetings, each with `id`,
`occurrence`, `createdAt` and the number of `connections`; meetings whose
policies are unknown are left out:

```json
{ "meetings": [ { "id": "call:4f1c…", "occurrence": "o_…", "createdAt": "2026-12-24T10:00:00Z", "connections": 2 } ] }
```

Asking does not start a meeting, change it or keep it alive. Few questions
are answered at the same time; more get `503` `urn:meety:server-busy`, so
that they never hold up people who want to join.

### Admissions

An admission lets one person in, as one connection: with a personal link
for Meety's page, with media credentials for a client of your own, or both.

```bash
curl -sS https://meet.example.com/integration/v1/meetings/call-42/admissions \
  -H "Authorization: Bearer $MEETY_API_KEY" -H "Content-Type: application/json" \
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
| `onLeave` | `stay` | Link: `stay`, `close` (the tab), `return` (to `returnUrl`) or `closeOrReturn`; on leaving, and 5 seconds after the meeting ended or the person was removed |
| `returnUrl` | none | With `return` or `closeOrReturn` only: an address within the integration's return origins (`Meety:Integrations:N:ReturnOrigins`), at most 2,048 characters. A link that would be longer than 4,096 characters gives `400` naming `returnUrl` (characters outside ASCII count several times) |

- **One admission, one connection.** The same link opened again (a reload,
  or a second device) is the same connection: the later one replaces the
  earlier. Other admissions of the same participant are connections of their
  own; a participant may have `Meety:Integration:MaxConnectionsPerParticipant`
  (default 4) at a time.
- **The link is a key.** Whoever has it enters as this person until
  `expiresAt`: give it to that person only. Its secret part is in the
  fragment (after `#`), which browsers do not send to servers; Meety's page
  sends it in a request body only, and Meety never logs it. It enters only
  this occurrence: once the meeting has ended, the link no longer works, also
  if the reference is used again.
- **Credentials** are LiveKit's address and a token for one of
  [LiveKit's SDKs](https://docs.livekit.io/reference/): `{ "serverUrl", "accessToken", "expiresInSeconds" }`.
  The token is for entering within `expiresInSeconds` (300); a connection that
  exists goes on after it. A token cannot be withdrawn.
- A full meeting answers `409` `urn:meety:conference-full` (best effort:
  entering can still fail when others came at the same time).

### Remove a connection

`DELETE /integration/v1/meetings/{id}/connections/{connection}` disconnects
one connection; the others stay, and Meety's page offers no way back in. It
withdraws nothing: an admission that is still valid can enter again. The
answer is always `204`.

### End a meeting

```bash
curl -sS -X DELETE "https://meet.example.com/integration/v1/meetings/call-42?occurrence=o_…" \
  -H "Authorization: Bearer $MEETY_API_KEY"
```

Everyone connected leaves at once. The answer is always `204`, also when the
meeting no longer runs. With `occurrence`, only that occurrence ends;
without it, whatever meeting runs under the reference ends.

### Scheduled meeting

A link for a meeting at a planned time. Nothing is created now and Meety
stores nothing. The link starts the meeting when someone joins between
`opensAt` and `endsAt`. While the meeting runs, everyone with the link joins
it, also after `endsAt`. After `endsAt` a meeting that is no longer running
cannot be started again.

```bash
curl -sS https://meet.example.com/integration/v1/scheduled-meetings \
  -H "Authorization: Bearer $MEETY_API_KEY" -H "Content-Type: application/json" \
  -d '{"startsAt":"2026-12-14T09:00:00Z","endsAt":"2026-12-14T10:00:00Z","opensAt":"2026-12-14T08:45:00Z"}'
```

| Field | Required | Meaning |
| --- | --- | --- |
| `startsAt` | yes | Planned start, ISO 8601 with an offset (`Z` or `+01:00`) |
| `endsAt` | yes | Planned end; after it the link no longer starts the meeting |
| `opensAt` | no | From when the link may start the meeting; default 15 minutes before the start. A time in the past means "now" |

Times are rounded down to whole seconds. The end must be after the start, at
most `Meety:Scheduling:MaxHours` (default 12) later and at most
`Meety:Scheduling:MaxDaysAhead` (default 90) days from now. A start in the
past is allowed (the meeting is then open at once).

```http
HTTP/1.1 201 Created

{ "key": "AR…", "url": "https://meet.example.com/conference/AR…", "testMeeting": false,
  "schedule": { "opensAt": "…", "startsAt": "…", "endsAt": "…", "now": "…", "state": "notYetOpen", "running": false } }
```

Send `url` to the participants: one link for everyone. Anyone with it can
join; it cannot be withdrawn one by one. `schedule` is as the server saw it:
`now` is its time (compare with it, not your clock), and `state` is
`notYetOpen`, `early`, `open`, `overtime` (after `endsAt`, still running) or
`ended`. A repeated request returns a second, equally valid link. It needs
the operator's signing secret; without one this operation answers 404.

## Problems

| Status | `type` | What to do |
| --- | --- | --- |
| 400 | `urn:meety:invalid-meeting` (with `field`) | Fix the request; do not retry |
| 400 | `urn:meety:invalid-admission` (with `field`) | Fix the request; do not retry |
| 400 | `urn:meety:invalid-schedule` (with `field`) | Fix the request; do not retry |
| 401 | `urn:meety:api-key-invalid` | Check the key |
| 404 | — | The API or scheduled meetings are off on this server, or it does not have this operation |
| 404 | `urn:meety:conference-not-found` | [Admissions](#admissions): no such meeting runs now |
| 409 | `urn:meety:reference-conflict` | A meeting with this reference runs with other settings, or with unknown policies. Use another reference, or end it first |
| 409 | `urn:meety:conference-full`, `urn:meety:participant-limit` | [Admissions](#admissions): no place now, or this participant has the most connections allowed. Tell the user, or remove a connection |
| 409 | `urn:meety:policies-unknown` | [Admissions](#admissions): Meety cannot read the meeting's settings. End it and create it again |
| 410 | `urn:meety:too-late` | `createBefore` has passed; nothing was created |
| 413, 415 | — | Body too large, or not JSON; nothing is created |
| 429 | `urn:meety:rate-limited` | Too many wrong keys from your address; wait for `Retry-After` |
| 503 | `urn:meety:server-busy` | Retry after `Retry-After` (2 s) |
| 503 | `urn:meety:media-unavailable` | The media server did not answer. Retry later; a creation may have taken place, and repeating it is safe |

Treat a `type` you do not know by its status.

### Limits

| Limit | Value |
| --- | --- |
| Reference, `participant` | 1 to 128 characters |
| `displayName` | 1 to 64 characters |
| Link to enter | at most 900 s (default 300) |
| Credentials to enter | 300 s |
| Connections of a meeting | `maxConnections`, within `Meety:Integrations:N:MaxConnections` and `Meety:Integration:MaxConnections` |
| Connections of a participant | `Meety:Integration:MaxConnectionsPerParticipant` (default 4) |
| Longest meeting | `Meety:Integrations:N:MaxDurationMinutes` and `Meety:Integration:MaxDurationMinutes` (default 1440) |
| Body | 16 KiB |
| Status questions | every 30 s per meeting at most |

Limits the operator sets differ between servers.

## What the participants see

A personal link opens Meety's page at `/join`. It enters as the admission
says: the devices switched on, at once or after **Ready to join?** with the
devices preset, the others silent with **Turn on sound** when `sound` is
`false`. On leaving it stays, closes the tab, or returns to `returnUrl`
(`closeOrReturn` returns where the browser keeps the tab open; browsers let
a page close itself only when a script opened it). When the meeting ends,
or the person is removed, the page says so and does the same after 5
seconds; **Close** or **Back to the application** does it at once. With
`stay` the page stays. A person removed from the meeting is not offered to
rejoin. A link that is forged, expired, of an
ended meeting, or for a full meeting shows one short sentence instead.

The common link of an open meeting asks for a name first, like a meeting
started from Meety's home page.

A scheduled meeting's link opens Meety's normal meeting page: name, devices
off until they choose otherwise, **Join meeting**, with the planned time in
the visitor's time zone and its state.

## What may change

**Before Meety 1.0.0 there is no promise.** A release may change the API so
that an application has to be changed too. The [changelog](../CHANGELOG.md)
then says so at the top of the release. Therefore run a fixed version of
Meety, such as `0.7.0` and not `latest`, and read the changelog before
updating it.

**From Meety 1.0.0 on,** an application written for one release keeps
working with later releases, as long as it uses `/integration/v1`. The API's
version is the one in the path; it does not follow Meety's release version.

| May change in `v1` at any time | Needs a new version (`v2`) |
| --- | --- |
| New operations | Removing or renaming an operation or a field |
| New optional fields and parameters in requests | A new required field or parameter |
| New fields in answers | Another type or meaning of a field; an answer field that may now be `null` or missing |
| New error `type` values, with a fitting status | Another status for the same situation; a new value in a fixed list, such as `state` |
| New notification types | Another meaning of a notification type or reason |
| Higher limits | Lower fixed limits |

When a new version of the API is released as stable, the old one is
deprecated in the changelog and stays until **both** six months and two
minor releases have passed. The changelog names the release that removes it.
A security problem may force an incompatible change without this delay; the
changelog then says so at the top of the release. The promise covers
releases: images built from branches (`dev`, `feature-…`) can change on any
day.

## Checklist for an integration

- [ ] The key is on your server only, never in a browser or app.
- [ ] Meetings are created under your own reference; you keep the
      `occurrence` and pass it when ending.
- [ ] Each person gets their own admission, made shortly before they enter;
      links go to that person only.
- [ ] `503` is "not known", never "ended"; you retry it with a pause.
- [ ] Unknown fields, error types and notification types are ignored or
      treated by their status.
- [ ] Notifications are checked (signature, time, duplicate `id`) and
      confirmed with a status before you rely on them.
- [ ] Status questions come every 30 seconds at most per meeting, only while
      you need to know.
- [ ] `returnUrl` lies within the return origins the operator configured.
- [ ] You run a fixed Meety version and read the changelog before updating.
