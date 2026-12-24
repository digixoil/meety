# Meety Documentation

Every document by reader. Each longer document starts with its own
contents list.

## Contents

- [Start here](#start-here)
- [Using Meety](#using-meety)
- [Hosting and operating](#hosting-and-operating)
- [Connecting other applications](#connecting-other-applications)
- [Developing](#developing)
- [Testing](#testing)
- [Design and brand](#design-and-brand)
- [Where to start for a change](#where-to-start-for-a-change)

## Start here

| I want to | Read |
| --- | --- |
| join or start a meeting | [User guide](user-guide.md) |
| host Meety on my server or computer | [Deployment: choose a scenario](deployment.md#choose-a-scenario) |
| change a setting | [Configuration](configuration.md) |
| let another application create meetings, take part with a client of its own, and know when they end | [Integration API](integration-api.md) |
| run Meety from source and work on it | [Developer guide](developer-guide.md) |
| understand how it works | [Architecture](architecture.md) |
| see what the server is doing | [Observability](observability.md) |
| fix something that broke | [Deployment: troubleshooting](deployment.md#troubleshooting), [Developer guide: troubleshooting](developer-guide.md#8-troubleshooting), [Journal](journal.md) |

## Using Meety

| Document | Contents |
| --- | --- |
| [user-guide.md](user-guide.md) | Starting, planning and joining meetings, the meeting screen, when a meeting ends, common problems, privacy |

## Hosting and operating

| Document | Contents |
| --- | --- |
| [deployment.md](deployment.md) | Requirements, local and server scenarios, TURN, verification, operations, troubleshooting, Kubernetes |
| [configuration.md](configuration.md) | Every server setting and `.env` variable, scheduled meetings, telemetry, LiveKit credentials |
| [observability.md](observability.md) | Logs, traces, metrics and health: what each operation emits, the Aspire dashboard, turning export on, privacy |
| [security.md](security.md) | Threat model, defaults that must stay, abuse controls, TURN, containers, operator duties, privacy |
| [../deploy/kubernetes/README.md](../deploy/kubernetes/README.md) | The Kubernetes example: scenarios, client addresses, install, checks, upgrades |
| [journal.md](journal.md) | Problems met before, their causes and fixes |

## Connecting other applications

| Document | Contents |
| --- | --- |
| [integration-api.md](integration-api.md) | The integration API: five minutes with curl, the life of a meeting, admissions by link or media credentials, notifications, states, errors and retries, scheduled meetings, what participants see, a checklist |
| [api/integration-openapi-v1.json](api/integration-openapi-v1.json) | The exact contract (OpenAPI), for generated clients and tools |
| [api/example-media-client.py](api/example-media-client.py) | A client without a browser that takes part in a meeting |

## Developing

| Document | Contents |
| --- | --- |
| [developer-guide.md](developer-guide.md) | Tools for each platform, first setup, running (Aspire, by hand, Docker), debugging, running tests, troubleshooting |
| [development.md](development.md) | Everyday commands, conventions, releasing, CI |
| [architecture.md](architecture.md) | Components, request paths, meeting flow and lifecycle, server structure, API rules, LiveKit boundary, web client and media |
| [../CONTRIBUTING.md](../CONTRIBUTING.md) | How to propose changes |

## Testing

| Document | Contents |
| --- | --- |
| [testing.md](testing.md) | Test layers and what each covers, running them, conventions, smoke checks |
| [manual-testing.md](manual-testing.md) | Release checks on real devices and networks, the test lab |

## Design and brand

| Document | Contents |
| --- | --- |
| [branding/README.md](branding/README.md) | Logo, typography, colour palette, icons, banners, usage guidelines |

Pictures in [images/](images/) are generated from the running application
([testing.md](testing.md#running)).

## Where to start for a change

| Change | Code | Tests | Read |
| --- | --- | --- | --- |
| A browser API endpoint | `src/Meety.Server/Conferences/ConferenceEndpoints.cs`; shared records, operations and error answers in `ConferenceContracts.cs`, `ConferenceOperations.cs`, `ConferenceProblems.cs` | `src/Meety.IntegrationTests/` | [architecture.md](architecture.md#api-rules) |
| The integration API | `src/Meety.Server/Conferences/IntegrationEndpoints.cs` (its summaries are the published contract) | `IntegrationApiTests`, `MeetingStatusTests`, `MediaCredentialsTests`, `ApiCompatibilityTests`, `IntegrationReferenceTests` (contract snapshot in [api/](api/)) | [integration-api.md](integration-api.md) |
| Starting rooms, LiveKit calls | `RoomCreationCoordinator.cs`, `src/Meety.Server/Media/` | `RoomCreationCoordinatorTests`, `LiveKitRoomClientTests` | [architecture.md](architecture.md#livekit-boundary) |
| Scheduled meetings | `ScheduledMeetings.cs`; in the browser `src/schedule.ts`, `src/timeZone.ts` | `ScheduledMeetingsTests`, `ScheduledMeetingTests`, `schedule.test.ts` | [architecture.md](architecture.md#meeting-lifecycle) |
| Pre-join page | `src/Meety.Web/src/pages/ConferencePage.tsx`, `ConferenceParts.tsx` | `ConferencePage.test.tsx`, `ScheduledConference.test.tsx`, end-to-end specs | [architecture.md](architecture.md#web-client-and-media) |
| Devices, tracks, connection | `src/Meety.Web/src/meeting/livekitSession.ts` (the one owner of tracks) | `livekitSession.test.ts`, end-to-end specs | [architecture.md](architecture.md#web-client-and-media), [security.md](security.md#defaults-that-must-stay) |
| Meeting screen | `src/Meety.Web/src/meeting/MeetingView.tsx` and its parts | `MeetingView.test.tsx` | [user-guide.md](user-guide.md) |
| A setting | `src/Meety.Server/Hosting/MeetyOptions.cs`, `deploy/` | `MeetyOptionsValidatorTests` | [configuration.md](configuration.md) |
| Telemetry, metrics, request log | `src/Meety.Server/Diagnostics/` (`Telemetry.cs`, `MeetyMetrics.cs`, `RequestLogging.cs`), `Hosting/HostingLog.cs` | `TelemetryTests`, `RoomCreationCoordinatorTests`, `LiveKitRoomClientTests` | [observability.md](observability.md) |
| The development stack | `src/Meety.AppHost/` | `ci/apphost-check.sh` | [developer-guide.md](developer-guide.md#a-development-stack-aspire) |
