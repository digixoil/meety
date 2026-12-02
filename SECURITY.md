# Security Policy

## Supported versions

Fixes go into the latest release and `main`. Older releases are not patched:
upgrade to the latest release (`MEETY_VERSION`, [doc/deployment.md](doc/deployment.md#operations)).

## Reporting a vulnerability

Please do not open a public issue for a vulnerability. Report it privately to
the maintainers through the repository host's private vulnerability reporting
(or the contact listed on the repository page), with steps to reproduce and the
affected version (`/system/component-identity` shows it). You will get an
answer within a week.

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
