# Security and Privacy

## Contents

- [Assets and trust boundaries](#assets-and-trust-boundaries)
- [Threat model](#threat-model)
- [Defaults that must stay](#defaults-that-must-stay)
- [Abuse controls](#abuse-controls)
  - [Scheduled links and API keys](#scheduled-links-and-api-keys)
- [TURN](#turn)
- [Containers](#containers)
- [Operator responsibilities](#operator-responsibilities)
- [Privacy](#privacy)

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

## Threat model

Attackers considered:

| Actor | Can | Wants |
|---|---|---|
| Link holder | open a meeting link (forwarded, guessed from a screenshot, leaked) | listen in, disrupt |
| Anonymous internet client | call the public API and LiveKit, script it | free media relay, resource exhaustion, guessing meeting links |
| Malicious website | make a visitor's browser send requests to Meety | act as the visitor (start or join meetings, change the name) |
| Network attacker | observe or alter traffic between browser and server | read or tamper with media and tokens |
| Log or backup reader | read server, proxy or LiveKit logs and volumes | names, links, tokens, secrets |
| Host or operator compromise | control the server | read media, serve modified client code |

Threats and mitigations:

| Threat | Mitigation | Evidence |
|---|---|---|
| Guessing a meeting link | 128-bit random keys; no listing; malformed keys answer 404 without reaching LiveKit; well-formed unknown keys are looked up in LiveKit, with lookups and joins rate limited per address | key tests; API and abuse tests |
| Joining an ended meeting or reviving it with an old link or token | LiveKit never auto-creates rooms; join checks existence; tokens grant join only | contract and end-to-end tests (S14–S16) |
| A token used for more than intended | server-signed, 5-minute admission window, one room, fixed grant allow-list (no room creation, admin, recording or data) | token tests, contract tests |
| Using another site to act for a visitor (CSRF) | state changes need the exact public `Origin` and a JSON body; SameSite=Lax cookie | API tests |
| Name spoofing or markup injection | names normalized, invisible and direction-override characters rejected, rendered as text | name tests |
| Silent camera or microphone use | no media API before an explicit action; tracks stopped when off or leaving; turning a device off works at once, also while reconnecting; a device that finishes starting after leaving is released, never published; no automatic move to another device when one stops; the "muted" note does not listen to the microphone | end-to-end tests with call instrumentation; session unit tests |
| Flooding: meetings, lookups, joins, name changes | per-address rate limits, active-meeting cap (exact for simultaneous starts), optional code to start meetings | abuse tests |
| Using the TURN relay to reach other hosts | standard TURN (default): LiveKit's built-in rules (no private addresses, LiveKit's own address only on its media ports, no TCP relays, 12 relays per participant), but other public addresses are reachable; hardened TURN (`set-turn-scope.sh`): only LiveKit's media ports at the server's address; TURN can be turned off ([TURN](#turn)) | relay checks for both levels, with standard as the control that shows the exposure; media over TURN/UDP and TURN/TLS in real browsers (`ci/turn-check.sh`) |
| Eavesdropping on the network | HTTPS/WSS (HSTS; the server refuses to start with plain HTTP/WS public addresses other than this computer), WebRTC DTLS-SRTP, TURN over TLS | validation tests, deployment checks |
| Secrets, names or links in logs | no request scopes in logs, no response bodies from LiveKit, log-safety tests; LiveKit sees only hashed room names | log-safety tests, stack log scans |
| Clickjacking, injected scripts | CSP without third-party origins, `frame-ancestors 'none'`, no inline scripts (the optional API reference page: its start script by hash, in that answer only) | header tests |

Accepted risks (documented, not mitigated in this version):

- **Anyone with a link can join** while the meeting runs; there is no host,
  waiting room or removal. Share links deliberately.
- **No end-to-end encryption**: the media server forwards audio and video and
  could read them; whoever controls the host or the web origin could also serve
  modified client code. Run Meety on a host you trust.
- **Rate limits are per address and per instance**: many people behind one NAT
  share a limit; a distributed attacker is limited only by the active-meeting
  cap and the optional creation code.
- **Display names are not identities**: two people can use the same name.
- **An application with an integration key is trusted for its own meetings**:
  it creates, ends and lists them ([integration-api.md](integration-api.md));
  another application's key does not reach them.
- **Notifications** go only to the address the operator configured for the
  application, signed with its own secret (HMAC-SHA256 over time and body,
  five-minute window), without redirects. Meety builds them itself: LiveKit's
  webhook body (which carries the room's TURN password) is never forwarded,
  kept or logged.
- **The LiveKit secret is in the containers' environment**, and the cookie key
  ring is unencrypted on its volume: protect the host, `.env` and backups.
- **Standard TURN relays to the internet** for anyone who can join a meeting
  ([TURN](#turn)); hardened TURN or TURN off avoids it.
- **TURN credentials outlive a meeting**: LiveKit checks their 5-minute
  validity only when a relay is opened, and an open relay keeps working after
  the participant leaves. With hardened TURN this reaches only LiveKit's media
  ports, which still need a valid join.
- **Metadata**: the server, proxy and LiveKit see IP addresses and meeting
  timing.

## Defaults that must stay

- No camera, microphone or screen capture without a deliberate action by
  the person in the current session; permissions given earlier in the
  browser never count on their own. The action is either:
  - in Meety: the pre-join switches and **Join meeting** (capture starts only
    after entering; the switches are off on every visit and never stored); or
  - in an application the operator integrated (for example answering a
    call), passed on by a personal admission link whose devices the server
    sealed for that one connection and occurrence. Nobody else can add them
    to a link; they apply until the admission expires (at most 15 minutes
    after it was made); anything else in the fragment is refused. After such
    a join a notice says which devices are on.

    Meety trusts the integrated application here: it verifies who made the
    link, not that the person opening it agreed. Asking the person first (for
    example by answering the call, with the camera choice made there) is the
    application's task. The browser asks for permission only if none was given
    to this site before; with an earlier "allow", devices start without a
    prompt. A link forwarded before it expires opens the same way, so
    integrations send it only to the person who accepted. Without such an
    admission, links open the pre-join screen with everything off.
- No device enumeration before a device is on; cameras are listed only while
  the camera is on.
- A device that stops by itself is turned off, never replaced by another
  device without the visitor's action.
- No recording, analytics, third-party scripts, fonts or CDNs.
- `Strict-Transport-Security` (one year, this host only) when the public
  address is HTTPS.
- Response headers: strict Content-Security-Policy (only this origin plus the
  LiveKit signaling origin), `Referrer-Policy: no-referrer`,
  `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`,
  `Permissions-Policy` limiting camera, microphone, display capture and the
  screen wake lock to this origin.
- Unknown server paths return ProblemDetails without exception details.
- State-changing API requests need the application's own `Origin` and a JSON
  body; `/api` responses are never cached.
- Display names: trimmed, NFC, at most 64 characters, no control characters,
  bidi overrides, zero-width or private-use characters; always rendered as text.
- LiveKit only ever sees a SHA-256 hash of the invitation key as room name.
- Logs: event messages only, no log scopes (ASP.NET Core request scopes contain
  the request path and therefore invitation keys); tests check that names,
  keys, tokens, cookies and secrets never reach the logs. LiveKit logs room
  names (hashes) and participant identities: random ids, or for a participant
  that another application names, an HMAC that does not tell the value and
  differs between meetings.
- Settings are validated at startup; validation messages name keys, never values.
  URLs with a user name or password are refused, and so is the development
  LiveKit secret of the local presets (it is published) on any address other
  than this computer.
- LiveKit rooms are never auto-created; join tokens cannot create or configure rooms.

## Abuse controls

| Control | Default | Answer |
|---|---|---|
| Code to start meetings (`MEETY_CREATION_CODE`) | off | 403 `creation-code-required` / `creation-code-invalid`; after 5 wrong codes from one address within 15 minutes: 429 (exact also for simultaneous attempts) |
| Meetings at the same time (`MEETY_MAX_ACTIVE_ROOMS`) | 100 | 503 `capacity-reached` |
| Conference requests in progress, all visitors together | 64 | 503 `server-busy` with `Retry-After` |
| Status questions of other applications in progress (counted apart from the line above) | 8, 5 s each | 503 `server-busy` with `Retry-After` |
| Starts waiting for the creation turn (part of the 64, so lookups and joins of running meetings keep at least 47) | 16, each at most 10 s | 503 `server-busy` with `Retry-After`, at once |
| Time for one conference request (all its LiveKit calls and its turn wait) | 15 s (the web app gives up after 20 s) | 503 `media-unavailable` |
| API request body | 16 KiB | 413 |
| Starting / looking up / joining / changing the name per address and minute | 10 / 60 / 60 / 30 (lookups use the join rate, counted separately) | 429 `rate-limited` with `Retry-After` |
| Test meeting with a fixed link (`MEETY_TEST_MEETING_KEY`) | off | joining it restarts it without the creation code; the cap and the limits above still apply; startup warning in the log |
| Participants per meeting (LiveKit `max_participants`) | 10 | 409 `conference-full` before joining; LiveKit refuses at connect time as well |
| Scheduled links (`MEETY_SCHEDULING_SIGNING_SECRET`) | off | planning follows the start rule: the creation code when one is set, otherwise open like starting (a plan creates nothing); a link starts only its own room, only within its period (checked again right before the room is created), through the cap; outside it 409 |
| Integration API keys (`MEETY_INTEGRATION_ID`, `MEETY_INTEGRATION_API_KEY`, 32–512 visible ASCII characters) | off | 401 without a configured key; after 5 wrong keys from one address within 15 minutes, wrong keys get 429 (a right key always works); a key reaches only its own integration's meetings; each meeting is bounded by `MEETY_INTEGRATION_MAX_CONNECTIONS` and ends by `MEETY_INTEGRATION_MAX_DURATION_MINUTES`; integration meetings do not count against the cap |
| Integration reference page (`MEETY_INTEGRATION_REFERENCE_PAGE`) | off | describes the contract only, without a key; the page (Scalar, embedded in the server) loads nothing from other origins, with its telemetry, AI chat and MCP features off. A key typed in it to try a request goes to this server only |

Client addresses come from `X-Forwarded-For` only when the request arrives from
a trusted proxy network (`MEETY_TRUSTED_PROXY_NETWORK`); otherwise the direct
peer address counts. The header is read from the right while each hop is a
trusted proxy, so chains of proxies (edge proxy, then ingress controller) work
when all of them are listed; addresses a visitor writes into the header stay
to the left of the visitor's real address and are ignored. The default (`172.16.0.0/12`) trusts every Docker network;
set it to the subnet of the network Traefik reaches the app through
(`./verify.sh` prints it), so another container cannot fake client addresses to
dodge the limits. In general: trust only networks that hold nothing but your
proxies, and keep the app's port reachable only through them. On a proxy network shared with other applications, those
containers stay trusted. Behind NAT, many people can share one address. The limits
are in memory and per app instance; the active-meeting cap counts every room
in LiveKit and serializes the starts of this instance. The code is compared in constant time and
never logged. **Set a code on any server reachable from the internet** until
you are comfortable with anonymous meeting creation.

### Scheduled links and API keys

- A scheduled link is a bearer link: anyone who has it can join, and within
  its period start the meeting, until its planned end. It cannot be revoked
  one by one; replacing the signing secret ends all of them at once. A long
  period ("any time before", planning far ahead) widens the window; the
  planner chooses it.
- Links are signed with HMAC-SHA256 under their own secret, verified in
  constant time, in exactly one spelling; every failure answers like an
  unknown meeting (404). The content (times, a random id) is readable by
  link holders and holds nothing personal.
- An API key gives full API access. Keep keys on servers; remove a leaked
  key from the list and restart (other keys keep working). Keys, links and
  the signing secret are never logged; like meeting keys, links appear in a
  proxy's access log when one is enabled.

## TURN

LiveKit's embedded TURN relays media for browsers that cannot reach the media
ports directly. Every participant receives TURN credentials, so anyone with a
meeting link can open relays. What a relay may reach depends on the level
chosen for the deployment ([deployment.md](deployment.md#turn-security)):

| | Standard (default) | Hardened | Off |
| --- | --- | --- | --- |
| Third-party public addresses | **reachable** (UDP, any port) | refused | no relays |
| Private addresses | refused | refused (the server's own LAN address allowed when it is the media address) | no relays |
| LiveKit itself | its media ports only (at a public address; not at a private one) | its media ports only | no relays |
| After the credentials expire | existing relays continue and can add destinations | the same, within the scope | - |
| Needs | nothing | the server's address in `.env` (fixed, or discovered and renewed by `set-turn-scope.sh --discover --apply`) | - |

Standard TURN lets a participant use the server to send UDP traffic to other
hosts, from the server's address, during and after the meeting. Starting a
meeting can be limited with a creation code; joining cannot. Prefer hardened
TURN where the server's address can be managed, or turn TURN off when no
participant needs it.

Hardened TURN, verified in isolated tests (`ci/turn-check.sh`): relays to other
public and private addresses are refused, LiveKit's other ports receive
nothing, and audio and video work over TURN/UDP and TURN/TLS. Limits:

- After the server's address changes and before the scope is renewed, TURN
  refuses the new address and can still reach the old one, on LiveKit's media
  ports only. Renewing (`--discover --apply`) closes this; a schedule bounds
  the time.
- Discovery trusts the answer of public STUN servers (the same ones LiveKit
  uses); it refuses to write when they disagree or report a private address.
- One IPv4 media address per server; IPv6 relays are denied.
- Relays are limited per participant (12), not in total: many participants can
  hold many relay ports (30000-40000).
- It is configuration of the official LiveKit server, not a change to it;
  real networks (other NATs, browsers, mobile) are verified by manual tests.

## Containers

- The application image is chiseled (no shell, no package manager), runs as a
  non-root user, with a read-only root filesystem, no capabilities and
  `no-new-privileges` in Compose.
- LiveKit runs as an unprivileged user (65532) with a read-only root filesystem.
- The bundled Traefik reads the Docker socket to discover labels and only
  routes containers of its own Compose project. The read-only mount protects
  the socket file, not the Docker API behind it: whoever controls Traefik
  could ask the daemon for anything. Treat it as privileged; on shared hosts
  prefer an existing Traefik, a socket proxy that allows only reading
  containers, or static routing.
- The app's admin-capable LiveKit API traffic stays on the internal network;
  the public `rtc.*` route carries signaling, which requires a valid token for
  any action, and excludes the management API (`/twirp`), so it answers 404
  from outside (`./verify.sh` checks it).

## Operator responsibilities

- Keep `.env` out of version control and readable only by the operator.
- Use immutable image tags; update base images and LiveKit/Traefik regularly.
- Set `MEETY_CREATION_CODE` on servers reachable from the internet, and
  share it only with people who may start meetings.
- Leave `MEETY_TEST_MEETING_KEY` empty on servers people use; its link does
  not expire. While it is set, share the link only with testers.
- Run `deploy/compose/verify.sh` after each deployment or upgrade; it checks
  certificates, HSTS, the Content-Security-Policy and the cross-site refusal.
- Configure log retention for any collector; logs contain IP addresses.
- Meeting links are the only key to a meeting, and they appear in URL paths
  (`/conference/{key}`, `/api/conferences/{key}`) and in the API's
  `Location` header. Keep access logs off, or drop paths, at every proxy in
  front of Meety (the bundled Traefik has none); do not add request logging
  or tracing that records paths or bodies.
- The Data Protection key ring is stored unencrypted on its volume (the
  framework logs a warning about this); protect the host and its backups.

## Privacy

Meety stores no account data. The display name is a nickname, not a proof of
who someone is: two people can use the same name. It lives in a cookie for up to a
year and can be changed or removed by the visitor; a visitor who turns meeting
sounds off, or chooses a time zone other than the device's, has that choice
kept in the browser's local storage (never sent to the server); while connected, LiveKit
holds it in memory. IP addresses are processed by Traefik and LiveKit to
deliver traffic. Nothing about meetings is stored after they end.

Telemetry export is off unless an operator sets a collector endpoint; what it
carries and leaves out is listed in
[observability.md](observability.md#privacy).

Report vulnerabilities as described in [SECURITY.md](../SECURITY.md).
