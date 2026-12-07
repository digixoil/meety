# Security Policy

## Supported versions

Fixes go into the latest release and `main`. Older releases are not patched:
upgrade to the latest release (`MEETY_VERSION`, [doc/deployment.md](doc/deployment.md#operations)).

## Reporting a vulnerability

Please do not report a vulnerability in a public issue, discussion or pull
request. Report it privately instead:

1. Open [Report a vulnerability](https://github.com/russlank/meety/security/advisories/new)
   (repository tab *Security*; needs a GitHub account). Only the maintainers
   see the report.
2. Describe the problem, how to reproduce it, and the affected version (shown
   at the bottom of every Meety page, or at `/system/component-identity`).
3. Leave out real meeting links, keys, secrets and other people's data; a
   test setup is enough.

You will get an answer within a week. We agree on a fix and on when to
publish it together, and credit you in the advisory if you wish.

If you cannot use private reporting, open an issue that only asks for a
private contact, without any details.

Problems in LiveKit, Traefik or .NET themselves belong to those projects;
report how Meety's configuration of them is affected here.

## Security model in short

- Anyone with a meeting link can join while the meeting exists; links are
  128-bit random and never listed.
- The LiveKit API secret stays on the server; browsers receive short-lived,
  room-scoped tokens only.
- Camera, microphone and screen are captured only after an explicit user action.
- Media is encrypted in transit; the self-hosted media server is trusted (no
  end-to-end encryption yet).
- Nothing is recorded; display names exist only in a cookie and in the live room.

Details, trust boundaries and operator responsibilities:
[doc/security.md](doc/security.md).
