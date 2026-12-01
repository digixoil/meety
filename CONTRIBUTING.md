# Contributing

Thanks for your interest. Please open an issue before larger work so we can
agree on the approach.

1. Read [doc/development.md](doc/development.md) and
   [doc/architecture.md](doc/architecture.md).
2. Keep changes small and focused: one behavior per pull request.
3. Add tests for new behavior, including failure paths
   ([doc/testing.md](doc/testing.md)).
4. Never add code that starts camera, microphone or screen capture without an
   explicit user action, and never log display names, invitation keys, tokens
   or secrets ([doc/security.md](doc/security.md)).
5. Update the documentation and the *Unreleased* section of
   [CHANGELOG.md](CHANGELOG.md) in the same pull request when behavior or
   configuration changes.
6. Run `ci/gates.sh` before pushing (and `sh ci/compose-check.sh` when you
   change files under `deploy/`).

Commit messages: an imperative subject line of at most 72 characters, a blank
line, then what changed and why.
