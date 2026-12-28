# Development

Reference for working on Meety: everyday commands, conventions, releases
and CI. To set up a machine, run, debug and test Meety step by step (Aspire,
by hand or in Docker; Windows, WSL 2, Linux, macOS; command line and IDEs),
read the [developer guide](developer-guide.md).

## Contents

- [Everyday commands](#everyday-commands)
- [Conventions](#conventions)
- [Releasing](#releasing)
- [Integration branches](#integration-branches)
- [CI](#ci)

## Everyday commands

| Task | Command |
| --- | --- |
| All gates (as CI) | `ci/gates.sh` |
| .NET only | `ci/gates.sh dotnet` or `cd src && dotnet test --solution Meety.slnx` |
| Web only | `ci/gates.sh web` or `cd src/Meety.Web && npm run gates` |
| Fix formatting | `cd src && dotnet format Meety.slnx`; `cd src/Meety.Web && npm run format` |
| Validate Compose files | `sh ci/compose-check.sh` |
| Validate the Kubernetes example | `sh ci/kubernetes-check.sh` (needs kubectl and kubeconform, or the `alpine/k8s` image) |
| TURN levels and media over TURN | `ci/turn-check.sh` (Docker; the browser part needs host port 443 free); `ci/turn-check.sh generator` without Docker |
| Development stack end to end | `ci/apphost-check.sh` (Docker; starts the stack, checks meetings, LiveKit recovery and traces, stops it). `MEETY_APPHOST_CHECK_BROWSER=1` adds a two-person media test |
| Build the image | `docker build -t meety:local .` |
| Full stack from source | see [deployment.md](deployment.md#local-full-stack) |

## Conventions

- Settings: strongly typed options bound from `Meety:*`, validated at startup.
  Add new keys to `MeetyOptions`, the validator, `appsettings.json`,
  `deploy/compose/compose.yaml`, `.env.example` and
  [configuration.md](configuration.md) in the same change.
- Logging: `[LoggerMessage]` methods in one catalog (`Hosting/HostingLog.cs`),
  event ids by area: 1000 hosting, 1100 API protections, 1200 identity, 1300
  conferences and room creation, 1400 LiveKit. Never log display names,
  invitation keys, tokens or secrets.
- Errors: ProblemDetails with `traceId`; never return exception messages.
- Versions: the product version lives only in `src/Directory.Build.props`;
  package versions only in `src/Directory.Packages.props`; lock files
  (`packages.lock.json`, `package-lock.json`) are committed and CI restores in
  locked mode. After changing a package, run `dotnet restore` and commit the
  updated lock files.
- Frontend: exact dependency versions (`save-exact`), TypeScript strict mode,
  no runtime requests to third-party origins.
- UI texts: the shortest wording that still says what to know or do. Labels
  name the thing, buttons the action, choices the option. No explaining what
  the screen shows, no reassurances. More detail only for errors (cause and
  what to do), privacy and access (who can join, what is kept or switched
  on) and non-obvious effects (a short hint under the field). Screen reader
  texts may be fuller; the user guide explains the rest.
- C#: nullable enabled, analyzers with warnings as errors, `Async` suffix and
  `CancellationToken` last.
- Names and comments: a name says what a thing means in the domain
  (`PlanScheduledMeeting`, `handleDeviceLost`, `NullIfBlank`), not only what
  kind of thing it is (`Sign`, `lost`, `Blank`); short names are fine in a
  small local scope. Comments explain what the code cannot: why (browser and
  SDK constraints, races after an `await`, privacy rules), ownership,
  preconditions and what a step must not do; not what the next line does. A
  long workflow gets one summary at its entry point, and the parts point to
  it. The terms used across code and docs: an *invitation key* (instant
  meeting) and a *scheduled link*; the *creation turn* (one start at a time
  counts and creates rooms); a *stop always wins* (a newer stop makes a start
  in flight stale); the session's *snapshot* (what the UI renders).

## Releasing

1. Set `VersionPrefix` in `src/Directory.Build.props` and clear `VersionSuffix`;
   move the *Unreleased* changelog entries under the new version, with known
   limitations. Check that the documentation matches the release (settings,
   screenshots: [testing.md](testing.md#running)). Set `MEETY_VERSION` in
   the server presets (`deploy/compose/.env.example`, `presets/server-*.env.example`)
   to the new version. Copy `doc/api/integration-openapi-v1.json` over
   `src/Meety.IntegrationTests/Released/integration-openapi-v1.json` and
   empty the `Announced` list in `ApiCompatibilityTests`: from now on the
   tests compare with this release (for a tag without suffix,
   `ci/check-version.sh` checks the copy).
2. Merge to `main`; CI publishes the moving `dev` image.
3. Tag `v<version>` on that commit and push the tag. The tag pipeline checks
   that the tag equals the build version and publishes `X.Y.Z`, `X.Y`, `X`
   and `latest` to the project's build registry (a pre-release such
   as `v0.2.0-rc.1` publishes only its exact tag). No commit-SHA tags are
   published, so the registry keeps one image per release plus `dev`.
   Before the tag, pin the Docker Hub overview
   [deploy/dockerhub/README.md](../deploy/dockerhub/README.md) to the release:
   every link and the clone command, the version, tag table and
   `MEETY_VERSION`. `ci/dockerhub-readme-check.sh v<version>` checks it; the
   tag pipeline runs it before publishing anything and stops on a stale page.
4. The tag pipeline then copies the release to Docker Hub (`russlank/meety`)
   with the same tags, without rebuilding (`ci/dockerhub-copy.sh`), checks
   that both registries serve the same digest, and sets the Docker Hub
   overview from the README (`ci/dockerhub-overview.py`). Docker Hub gets no
   `dev` and no pre-releases. Edit the overview only in the repository: each
   release overwrites the page. To correct the page between releases, start
   a manual pipeline run on `main` (it changes only the overview, no image).
5. Last, the tag pipeline creates the GitHub release of the tag
   (`ci/github-release.py`), named `Meety X.Y.Z`, with the version's
   changelog section as its notes, relative links pointing at the tag, and
   the Docker Hub pull command when the image is there. Only the highest
   released version is marked latest; pre-releases are marked as such. Edit
   the notes only in `CHANGELOG.md`: a run updates an existing release. The
   step needs the CI secret `meety_github_release_token` (fine-grained token for the
   repository, "Contents: read and write"); to set a release by hand, or for
   tags from before this step:
   `GITHUB_TOKEN=... ci/github-release.py v0.1.0 v0.1.1` (`--dry-run` prints
   the notes and changes nothing).
6. Deploy the release image to a test server, run `deploy/compose/verify.sh`
   and the release checklist in [manual-testing.md](manual-testing.md).
7. Set `VersionSuffix` back to `dev` (and bump `VersionPrefix`) for the next cycle.

## Integration branches

A feature starts from `main` on its own branch and goes back to `main` from
there. To try several unfinished features together with another application,
use a branch `integration/<name>`:

- It only receives merges, from `main` and from feature branches, and is
  never merged into `main`.
- A fix found there is made on the feature's own branch and merged again.
- It can be deleted and built again at any time. Delete it, and its image
  tag, when no feature needs it any more.
- Its image has the one moving tag `integration-<name>`. To repeat a test of
  an older state, build the image from that commit; the running commit is at
  `/system/component-identity`.

This command lists commits that exist only on the integration branch. The
list must be empty:

```sh
git log --oneline --no-merges integration/<name> --not main \
  $(git for-each-ref --format='%(refname)' refs/heads/feature refs/heads/fix)
```

## CI

Woodpecker runs `.woodpecker/ci.yaml` (gates for .NET and web, Compose and
Kubernetes validation, the hardened TURN generator tests; for pull requests also an image build without publishing) on every push, pull request and tag, and
`.woodpecker/publish.yaml` after it on `main` (tag `dev`), on `feature/*`
branches (tag `feature-<name>`: the branch name after `feature/`, lowercased,
other characters than letters, digits, `.`, `_` and `-` replaced by `-`; for
example `feature/pip` publishes `feature-pip`), on `fix/*` branches the same
way (`fix/turn-relay-scope` publishes `fix-turn-relay-scope`), on
`integration/*` branches too (`integration/<name>` publishes
`integration-<name>`, see [Integration branches](#integration-branches)) and on `v*` tags (release
tags). Branch images go to the project registry only, never to Docker Hub;
each push moves its branch's tag. Delete a branch's tag from the registry
when the branch is merged or dropped. Other branches get the gates but no
image. The repository
needs the secrets `digixoil_registry_username` and `digixoil_registry_password`,
and for Docker Hub `dockerhub_username` and `dockerhub_token` (an access token
with the "Read, Write, Delete" scope, which changing the overview needs), and
for GitHub releases `meety_github_release_token`. A manual run publishes only
the Docker Hub overview. A failed overview update or GitHub release does not
fail the release; the image copy does.
With the secret `nexus_notification_url`, a webhook address of a Nexus channel,
each pipeline posts its outcome there once (`ci/notify.py`): the gates their
failures, and their success where no publishing follows; publishing its own
outcome. The address is never printed, and a message that cannot be sent fails
nothing.
The scripts in `ci/` contain all logic, so another CI provider only needs to
call them.
