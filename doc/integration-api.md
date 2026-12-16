# Integration API

Other applications (a booking system, a calling app) can get Meety meeting
links from a server they trust, let their own clients take part, and ask
whether a meeting is running. Meety
does not know why a meeting is wanted: scheduling, calendars, contacts,
ringing and sending the link stay in the calling application.

The API is optional and off until the operator sets at least one key
([configuration.md](configuration.md#server-settings),
`Meety:Integration:ApiKeys:N`). Without keys every `/integration` path
answers 404.

## Contents

- [How it is used](#how-it-is-used)
- [Reference](#reference)
- [Access](#access)
- [Scheduled meeting](#scheduled-meeting)
- [Instant meeting](#instant-meeting)
- [Media credentials](#media-credentials)
- [Meeting status](#meeting-status)
- [Answer fields](#answer-fields)
- [Errors and retries](#errors-and-retries)
- [Compatibility](#compatibility)
- [What the participants see](#what-the-participants-see)

## How it is used

A calling application starts a meeting when somebody answers, gives the link
to both people, and asks from time to time whether the meeting still runs:

```mermaid
sequenceDiagram
    participant P as People
    participant A as Your application
    participant M as Meety
    A->>M: POST /integration/v1/meetings
    M-->>A: 201 with key and url
    A->>P: url
    P->>M: open the link and join
    loop every 30 seconds at most, while you need to know
        A->>M: GET /integration/v1/meetings/{key}
        M-->>A: running: true
    end
    P->>M: the last person leaves
    Note over M: the meeting ends after a short time
    A->>M: GET /integration/v1/meetings/{key}
    M-->>A: running: false
    Note over A: the call is over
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

An application with a client of its own, for example a desktop program or a
device, does not open the link. It gets [media credentials](#media-credentials)
for each person and shows the conversation itself. Both ways lead into the same meeting:

```mermaid
sequenceDiagram
    participant C as Your client
    participant A as Your server
    participant M as Meety
    participant L as LiveKit
    A->>M: POST /integration/v1/meetings
    M-->>A: 201 with key and url
    A->>M: POST /integration/v1/meetings/{key}/media-credentials
    M-->>A: address and token
    A-->>C: address and token
    C->>L: enter with LiveKit's SDK
    Note over C,L: others may be there with Meety's page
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
| `POST /integration/v1/meetings` | [Instant meeting](#instant-meeting): a meeting started now |
| `POST /integration/v1/meetings/{key}/media-credentials` | [Media credentials](#media-credentials): enter with a client of your own |
| `GET /integration/v1/meetings/{key}` | [Meeting status](#meeting-status): is this meeting running? |

## Access

Send a configured key on every request:

```http
Authorization: Bearer <key>
```

Every key gives full access to all operations; there are no per-application
rights. Keep keys on servers, never in browsers or mobile apps. Call the API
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

## Instant meeting

An ordinary meeting, started now, for example after a call is answered.

```sh
curl -sS -X POST https://meet.example.com/integration/v1/meetings \
  -H "Authorization: Bearer $MEETY_API_KEY"
```

```http
HTTP/1.1 201 Created

{ "key": "Xq…", "url": "https://meet.example.com/conference/Xq…", "testMeeting": false, "schedule": null, "launch": null }
```

An optional JSON body says how the link opens, for everyone who follows it:

```sh
curl -sS -X POST https://meet.example.com/integration/v1/meetings \
  -H "Authorization: Bearer $MEETY_API_KEY" \
  -H "Content-Type: application/json" \
  -d '{"camera":true,"microphone":true,"joinDirectly":true}'
```

| Field | Default | Meaning |
| --- | --- | --- |
| `camera` | `false` | Camera on when the visitor joins |
| `microphone` | `false` | Microphone on when the visitor joins |
| `joinDirectly` | `false` | Join at once, without the **Ready to join?** screen |
| `closeOnLeave` | `false` | Close the meeting's tab after the visitor leaves |

With any of them true, `url` carries a `launch` parameter
(`…/conference/Xq…?launch=…`) and `launch` repeats the options with
`expiresAt`. The options are signed by the server for this meeting only:
they cannot be added to, or copied onto, other links. They apply for
`Meety:Integration:LaunchMinutes` (default 15) after the request: open the
link at once. A late, changed, foreign or damaged `launch` value is ignored
and the link opens as usual.

- Without `joinDirectly`, the switches are set but the visitor still
  chooses **Join meeting**.
- With `joinDirectly`, a visitor who has used Meety before joins at once; a
  first-time visitor types a name first, then joins. If joining fails (for
  example the meeting is full), the **Ready to join?** screen shows why.
  In the meeting a short notice says which devices are on.
- With `closeOnLeave`, **Leave** ends the visitor's part (camera, microphone
  and connection are released), then closes the tab. Browsers allow that
  only for a tab opened by a script or one that shows the link as its only
  page, as when an application opens it in the system browser. Otherwise the
  tab says it can be closed and still offers **Rejoin**. It applies to
  leaving only, not to a meeting that ends or a lost connection.
- The browser still asks for camera and microphone permission unless it was
  given before. If the visitor refuses, they join with that device off.
- The options apply to the first opening only: Meety removes `launch` from
  the address, so a reload, a return from the meeting and the link copied
  inside Meety open the ordinary page.
- Values other than `true`, `false` or `null` are refused with 400; nothing
  is created then.

The meeting exists from this answer. If nobody joins within the server's
empty timeout (5 minutes in the Compose example), it ends and the link
shows "not available". Send the link at once; do not request instant
meetings in advance (use a scheduled meeting for that).

## Media credentials

What one participant needs to enter a running meeting with one of
[LiveKit's SDKs](https://docs.livekit.io/reference/) instead of Meety's page.
It makes no difference to Meety what kind of client it is.

```sh
curl -sS https://meet.example.com/integration/v1/meetings/Xq…/media-credentials \
  -H "Authorization: Bearer $MEETY_API_KEY" \
  -H "Content-Type: application/json" \
  -d '{"displayName":"Alice Berg","participant":"caller"}'
```

| Field | Required | Meaning |
| --- | --- | --- |
| `displayName` | yes | The name the others see: 1 to 64 characters, without control or invisible characters |
| `participant` | no | Your own value for this participant in this meeting, 1 to 128 characters. Without it every answer is for a further participant |

```http
HTTP/1.1 200 OK
Cache-Control: no-store

{ "serverUrl": "wss://rtc.example.com", "accessToken": "eyJhbGciOi…", "expiresInSeconds": 300 }
```

The client gives `serverUrl` and `accessToken` to the SDK's connect call.
`expiresInSeconds` is the time to enter; a connection that exists goes on after it.

The meeting must be running. An instant meeting runs from the answer that
started it. A scheduled one runs once somebody has joined with its link; this
operation does not start it.

### One participant, one connection

Use the same `participant` each time you ask for the same person. It can be any
value that your application does not give to two people in one meeting, such as
`caller` or an internal number. The others in the meeting cannot see it.

| What happens | Effect |
| --- | --- |
| You ask again, or several times at once | None. A connection goes on |
| Nobody uses the credentials | None. They expire |
| A client enters, and the same participant is inside already | The new connection replaces the earlier one, which ends with `DUPLICATE_IDENTITY` |
| The meeting is full, and the participant is inside already | Credentials are given: no further place is needed |

### Rules for the client

1. Ask right before entering. Keep the credentials in memory only.
2. Make one attempt at a time: end an attempt before you begin another one.
   When several connections of one participant begin in the same instant, it can take half a
   minute until only one is left.
3. After a short loss do nothing. The SDK comes back by itself, also
   when the credentials have expired.
4. After a final loss ask for new credentials and enter again.
5. **`DUPLICATE_IDENTITY` means that this person is now connected elsewhere.** Say
   so, and enter again only when the person asks for it. Otherwise two clients
   push each other out for ever.

### What credentials allow

Whoever has the token can enter this one meeting under this name until it expires: hear and
see, and use microphone, camera and screen. It cannot be withdrawn. Give it
to that person's client over an encrypted connection, and keep it out of logs and
addresses. The integration key stays on your server.

Tested with LiveKit's SDKs for JavaScript and Python and the LiveKit version that this
release of Meety uses. Do not rely on the content of the token or on the
identities that LiveKit shows.

**Example:** [api/example-media-client.py](api/example-media-client.py) starts a
meeting or enters one, plays a tone and says whom it hears.

## Meeting status

Is a meeting running? Ask with its `key`, for instant and scheduled meetings:

```sh
curl -sS https://meet.example.com/integration/v1/meetings/Xq… \
  -H "Authorization: Bearer $MEETY_API_KEY"
```

```http
HTTP/1.1 200 OK

{ "key": "Xq…", "running": true, "schedule": null }
```

| Answer | Means |
| --- | --- |
| `200` with `running: true` | The meeting exists. People may be in it, or nobody has come yet |
| `200` with `running: false` | There is no such meeting now. A meeting started with `POST /meetings` has ended for good. A scheduled one may still start: see `schedule.state` |
| `404` with `type` `urn:meety:conference-not-found` | Not a meeting key of this server |
| `404` without that `type` | This server does not offer the operation: the API is off, or the release is older |
| `503` | **Not known.** Never read it as "ended"; ask again later |

`schedule` is the object described [below](#answer-fields) for scheduled
meetings, and `null` otherwise. Its `state` moves on with the time:

```mermaid
stateDiagram-v2
    [*] --> notYetOpen
    notYetOpen --> early: opensAt
    early --> open: startsAt
    open --> overtime: endsAt, meeting runs
    open --> ended: endsAt, meeting does not run
    overtime --> ended: the meeting ends
    ended --> [*]
```

From `early` on people can join. `running` is separate from it: in `early` and
`open` a meeting can run, not have begun yet, or be empty again and be started
once more.

How to decide, for an instant meeting:

| You get | Do |
| --- | --- |
| `200`, `running: true` | Nothing; ask again later |
| `200`, `running: false` | The meeting is over |
| `503`, or no answer | Keep what you know; ask again later, after `Retry-After` if it is there |
| `404` without `type` | This Meety does not tell you: work without the status |
| `401` | Check the key; the meeting is not affected |


- Meety stores no meetings. It cannot tell a meeting that has ended from one
  that never existed, and it does not say how many people are in it.
- Asking does not start a meeting, change it or keep it alive.
- The end shows with a delay: an empty meeting stays until the server's
  timeouts have passed (in the Compose example 5 minutes if nobody came, and
  1 minute after the last person has left).
- Ask every 30 seconds at most per meeting, and only while you need to know.
  Few questions are answered at the same time; more get `503`
  `urn:meety:server-busy`, so that they never hold up people who want to join.
- The key is part of the address. Meety does not log it, but a proxy in
  between might: it opens the meeting, so treat such logs as confidential.

## Answer fields

The fields of [media credentials](#media-credentials) are described there. The two operations that make a meeting answer `201 Created` with the same
object. Times are ISO 8601 with an offset; treat unknown fields as possible
later additions and ignore them.

| Field | Type | Meaning |
| --- | --- | --- |
| `key` | string | The meeting's key, the last part of `url` |
| `url` | string | The link to send to the participants |
| `testMeeting` | boolean | Always `false` here (only the operator's test meeting has `true`) |
| `schedule` | object or `null` | Scheduled meetings only, see below |
| `launch` | object or `null` | Instant meetings with launch options only, see below |

`schedule`, as the server saw it when answering:

| Field | Meaning |
| --- | --- |
| `opensAt`, `startsAt`, `endsAt` | The planned times, rounded to whole seconds |
| `now` | The server's time of the answer; compare with it, not with your clock |
| `state` | `notYetOpen` (before `opensAt`), `early` (before `startsAt`), `open` (until `endsAt`), `overtime` (after `endsAt`, still running), `ended` |
| `running` | Whether the meeting is running now (`false` in a fresh answer) |

`launch`:

| Field | Meaning |
| --- | --- |
| `camera`, `microphone`, `joinDirectly`, `closeOnLeave` | The options the link applies |
| `expiresAt` | Until when the link applies them; later it opens as usual |

## Errors and retries

| Status | `type` | What to do |
| --- | --- | --- |
| 400 | `urn:meety:invalid-schedule` (with `field`) | Fix the request; do not retry |
| 400 | `urn:meety:display-name-required`, `urn:meety:invalid-display-name`, `urn:meety:invalid-participant` | [Media credentials](#media-credentials): fix the request; do not retry |
| 401 | `urn:meety:api-key-invalid` | Check the key |
| 404 | — | The API or scheduled meetings are off on this server, or it does not have this operation |
| 404 | `urn:meety:conference-not-found` | [Status](#meeting-status): not a meeting key of this server. [Media credentials](#media-credentials): or the meeting is not running |
| 409 | `urn:meety:conference-full` | [Media credentials](#media-credentials): no place for a further participant. Tell the user |
| 413, 415 | — | Body too large, or not JSON; nothing is created |
| 429 | `urn:meety:rate-limited` | Too many wrong keys from your address; wait for `Retry-After` |
| 503 | `urn:meety:server-busy` | Retry after `Retry-After` (2 s) |
| 503 | `urn:meety:capacity-reached`, `urn:meety:media-unavailable` | Retry later, or tell the user. `media-unavailable` also means LiveKit did not answer within the server's 15 s: an instant meeting may have been started anyway (an empty one ends by itself) |

Starting and planning are not deduplicated. A repeated scheduled request returns a
second, equally valid link (use the one you stored). A repeated instant
request may start a second meeting, which ends unused after the empty
timeout. Asking for a status or for media credentials can always be repeated. Otherwise retry only on 503 or a network error, a few times with a pause.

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
choose otherwise, **Join meeting** (an instant meeting's launch options can
switch devices on or join at once, see above). For a scheduled meeting the page also
shows the planned time in the visitor's time zone (the device's, or one they
chose) and its state: not open
yet (with the opening time), early, open, after the planned time (joining
still possible), or ended.
