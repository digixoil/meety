# Contributing

Thanks for your interest in Meety! There are many ways to help, and code is
only one of them.

## Questions, ideas and feedback

- **Questions** about using or hosting Meety:
  [Q&A](https://github.com/russlank/meety/discussions/categories/q-a).
- **Ideas, wishes and experiences**:
  [Ideas & Feedback](https://github.com/russlank/meety/discussions/categories/ideas-feedback).
- **Something broken**: [open an issue](https://github.com/russlank/meety/issues/new/choose)
  (bug report, feature request or deployment problem). A short report is fine.
- **Security problems**: privately, never in public ([SECURITY.md](SECURITY.md)).

Please leave meeting links, display names, `.env` contents and secrets out of
anything you post. Be kind and patient: Meety is maintained in spare time.

## Code and documentation

Please open an issue before larger work so we can agree on the approach.

1. Set up and run Meety with the [developer guide](doc/developer-guide.md);
   read [doc/development.md](doc/development.md) (conventions) and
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
