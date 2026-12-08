# Meety Documentation

| Document | For | Read it when |
| --- | --- | --- |
| [user-guide.md](user-guide.md) | People in meetings | you start or join meetings, or help someone who does |
| [deployment.md](deployment.md) | Operators | you host Meety: requirements, scenarios, verification, operations, troubleshooting |
| [configuration.md](configuration.md) | Operators, developers | you change a setting or `.env` variable |
| [integration-api.md](integration-api.md) | Application developers | another application should get meeting links from Meety |
| [api/integration-openapi-v1.json](api/integration-openapi-v1.json) | Application developers, tools | you generate a client or check the integration API's exact contract |
| [security.md](security.md) | Operators, reviewers | you assess the threat model, abuse controls, privacy |
| [manual-testing.md](manual-testing.md) | Testers | you test a release on real devices and networks, or set up a test lab |
| [architecture.md](architecture.md) | Developers | you need the components, API, meeting flow and lifecycle |
| [development.md](development.md) | Developers | you build, run or release from source |
| [testing.md](testing.md) | Developers | you run or write automated tests |
| [journal.md](journal.md) | Developers, operators | something breaks: earlier problems and their fixes |
| [branding/README.md](branding/README.md) | Designers, developers | you use the logo, icons, banners, colors or the UI typeface |

## Where to start for a change

| Change | Code | Tests | Read |
| --- | --- | --- | --- |
| A browser API endpoint | `src/Meety.Server/Conferences/ConferenceEndpoints.cs`; shared records, operations and error answers in `ConferenceContracts.cs`, `ConferenceOperations.cs`, `ConferenceProblems.cs` | `src/Meety.IntegrationTests/` | [architecture.md](architecture.md#api-rules) |
| The integration API | `src/Meety.Server/Conferences/IntegrationEndpoints.cs` (its summaries are the published contract) | `IntegrationApiTests`, `IntegrationReferenceTests` (contract snapshot in [api/](api/)) | [integration-api.md](integration-api.md) |
| Starting rooms, LiveKit calls | `RoomCreationCoordinator.cs`, `src/Meety.Server/Media/` | `RoomCreationCoordinatorTests`, `LiveKitRoomClientTests` | [architecture.md](architecture.md#livekit-boundary) |
| Scheduled meetings | `ScheduledMeetings.cs`; in the browser `src/schedule.ts`, `src/timeZone.ts` | `ScheduledMeetingsTests`, `ScheduledMeetingTests`, `schedule.test.ts` | [architecture.md](architecture.md#meeting-lifecycle) |
| Pre-join page | `src/Meety.Web/src/pages/ConferencePage.tsx`, `ConferenceParts.tsx` | `ConferencePage.test.tsx`, `ScheduledConference.test.tsx`, end-to-end specs | [architecture.md](architecture.md#web-client-and-media) |
| Devices, tracks, connection | `src/Meety.Web/src/meeting/livekitSession.ts` (the one owner of tracks) | `livekitSession.test.ts`, end-to-end specs | [architecture.md](architecture.md#web-client-and-media), [security.md](security.md#defaults-that-must-stay) |
| Meeting screen | `src/Meety.Web/src/meeting/MeetingView.tsx` and its parts | `MeetingView.test.tsx` | [user-guide.md](user-guide.md) |
| A setting | `src/Meety.Server/Hosting/MeetyOptions.cs`, `deploy/` | `MeetyOptionsValidatorTests` | [configuration.md](configuration.md) |
| Telemetry, metrics | `src/Meety.Server/Diagnostics/Telemetry.cs`, `MeetyMetrics.cs` | `TelemetryTests`, `RoomCreationCoordinatorTests` | [configuration.md](configuration.md#telemetry) |
| The development stack | `src/Meety.AppHost/` | `ci/apphost-check.sh` | [development.md](development.md#development-stack-aspire) |

Pictures in [images/](images/) are generated from the running application
([testing.md](testing.md#running)).
