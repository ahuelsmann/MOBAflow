# MOBAflow project reference

**Scope:** current repository structure, app boundaries, runtime behavior,
persisted data, integrations and build entry points.
**Last reviewed:** 2026-10-13 (runtime boundaries, mobile services and dependency documentation)

## Products

| Product | Current role |
| --- | --- |
| **MOBAflow** | WinUI desktop host for editing, operating, monitoring, speech and display workflows |
| **MOBAsmart** | Android host with a local Z21 runtime plus optional MOBAflow/MOBApi synchronization |
| **MOBApi** | Standalone ASP.NET Core cache/bridge for solution data, runtime state, commands, progress, photos and clients |
| **MOBAdisplay** | Rendering/transport library referenced by MOBAflow plus working PlatformIO receiver firmware; end-to-end app integration remains preview-stage |

## Repository structure

```text
Domain/                 Persisted models, enums and JSON converters
Feedback.Base/          Platform-neutral modular feedback contracts (referencing Domain only)
Contracts/              Runtime, command, hub and discovery wire contracts
Common/                 Configuration, events, validation, discovery and helpers
Backend/                Z21 protocol, runtime, journey and workflow services
SharedUI/               Cross-platform ViewModels and UI-facing services
Sound/                  Platform-neutral sound-effect playback contracts and null player
Speech.Base/            Speech contracts, shared output, audio cache and pending retry queue
Speech.Azure/           Windows Azure AI Speech REST synthesis provider
Speech.Piper/           Windows Piper synthesis and pronunciation normalization
Speech.SystemSpeech/    Windows System.Speech synthesis provider
MOBAflow/               Windows WinUI app
MOBAsmart/              Android MAUI app
MOBApi/                 REST and SignalR host
MOBAdisplay/            RGB565 rendering, UDP transport and firmware prototypes
TrackLibrary.Base/      Shared track geometry and catalogue contracts (ITrackCatalog)
TrackLibrary.PikoA/     Piko A catalogue geometry
TrackPlan.Editor/       Catalogue-neutral editable track plan, snapping, validation and render scene
TrackPlan.Renderer/     Platform-neutral render and SVG primitives
Test/                   NUnit test project
MutationTest/           Focused Stryker.NET lanes
docs/                   User, developer, legal and protocol documentation
plans/                  Standalone project, quality, refactoring and roadmap plans
.github/workflows/      Public quality, pages and release workflows
```

## Architecture

```mermaid
flowchart TD
    WinUI["MOBAflow Desktop"] --> SharedUI
    Android["MOBAsmart"] --> SharedUI
    SharedUI --> Runtime["Runtime roles / command gateway"]
    Runtime --> Z21["Roco Z21 via UDP"]
    Runtime --> Domain
    Runtime --> Sound
    WinUI --> Display["MOBAdisplay"]
    WinUI <-->|"REST + SignalR"| API["MOBApi"]
    Android <-->|"REST + SignalR"| API
    Android -->|"direct UDP"| Z21
    API --> Contracts
    API --> Common
```

MOBApi intentionally references only `Contracts` and `Common`. It does not host the Backend
runtime; MOBAflow publishes solution and runtime state into its caches and
consumes queued remote commands.

### Layer responsibilities

| Layer | Responsibility |
| --- | --- |
| `Domain` | Serializable models and workflow payloads without platform dependencies |
| `Feedback.Base` | Platform-neutral feedback source, health, and observation contracts (`Domain`-only) |
| `Contracts` | Runtime snapshots, remote commands, typed RuntimeHub roles and discovery wire contracts |
| `Common` | Configuration, EventBus contracts, validation, discovery and platform-neutral helpers |
| `Backend` | Runtime orchestration, Z21 communication, feedback, journeys and workflows |
| `SharedUI` | Observable state and commands shared by WinUI and MAUI |
| `Sound` | Sound-effect playback contract and null implementation; platform playback lives in the host |
| `Speech.Base` | Platform-neutral speech/provider contracts, shared speech output, cache and pending retry queue |
| `Speech.Azure`, `Speech.Piper`, `Speech.SystemSpeech` | Windows speech synthesis providers; MOBAsmart includes none of these providers |
| App hosts | Platform UI, lifecycle, files, network wiring and process management |

## Runtime and threading

`IMobaRuntime` is implemented by the partial `MobaRuntimeService`:

- `Backend/Service/MobaRuntimeService.cs`
- `Backend/Service/MobaRuntimeService.RuntimeApi.cs`
- `Backend/Service/MobaRuntimeService.Z21Handlers.cs`
- `Backend/Service/MobaRuntimeService.AutoConnect.cs`

The runtime owns Z21 state, project activation, journey sessions, feedback
projection and immutable snapshots. Runtime projects are cloned from the editor
graph so execution does not mutate the solution being edited.

EventBus traffic follows one UI marshalling boundary:

```text
Z21/background publisher
  -> EventBus
  -> UiThreadEventBusDecorator
  -> ViewModel handler on the UI thread
```

ViewModels must not add dispatcher calls inside EventBus handlers.

### MOBAsmart hybrid runtime

MOBAsmart owns a local `IMobaRuntime` for direct Z21 feedback and commands. It
also connects to `/runtime-hub` and the MOBApi REST surface:

- locomotive commands prefer the local Z21 when connected;
- remote commands are the fallback when the desktop runtime is active;
- signal-box/domain state prefers the active MOBAflow session; and
- cached solution/fleet/signal-box data is used while reconnecting.

The mobile responsibilities are split into:

| Component | Current responsibility |
| --- | --- |
| `MobileRuntimeCoordinator` | Routes operator commands to the local Z21 or the remote desktop runtime. |
| [`MobaflowEndpointLocator`](../../SharedUI/Mobile/MobaflowEndpointLocator.cs) | Discovers MOBApi on the LAN, paces rediscovery and health checks, and remembers working addresses. |
| [`MobaflowHubSession`](../../SharedUI/Mobile/MobaflowHubSession.cs) | Checks REST health, registers the phone and manages hub connection retries/reconnect outcomes. |
| [`MobileRuntimeProjection`](../../SharedUI/Mobile/MobileRuntimeProjection.cs) | Owns the last remote fleet/signal-box data, filters it to the selected project and combines live, synchronized, cached and local sources. |
| [`MobileSolutionSynchronizer`](../../SharedUI/Mobile/MobileSolutionSynchronizer.cs) | Serializes initial catalog import and coordinates push, periodic and on-demand solution refresh, including cache fallback. |
| [`MobilePhotoUploader`](../../SharedUI/Mobile/MobilePhotoUploader.cs) | Captures and uploads a photo and reports the status text. |
| `RuntimeHubRemoteClient`, `SolutionRemoteLoader`, `MobileSolutionStore` | Provide SignalR transport, REST solution loading and persistent mobile cache respectively. |

These services are application singletons. [`MauiViewModel`](../../SharedUI/Mobile/MauiViewModel.cs) creates its
[`MobileAppLifecycle`](../../SharedUI/Mobile/MobileAppLifecycle.cs) and keeps UI projection,
subscriptions, the health-check loop and cancellation ownership.
[`MobileSolutionContext`](../../SharedUI/Mobile/MobileSolutionContext.cs), registered by MAUI as `IProjectContext`,
owns the phone's loaded solution and project selection. `SolutionRemoteLoader` applies imported or cached
solutions to that context. The desktop registers its separate `SolutionSession` as `ISolutionSession`,
`IProjectContext` and `IJourneySelectionContext`. Session loss or a
connection-toggle change resets the initial-import flag; shutdown cancels work
and releases subscriptions. See [the architecture flows](ARCHITECTURE.md#-data-flow)
for the state and lifecycle boundaries.

## Persisted model

`Solution.CurrentSchemaVersion` is currently `4`. A solution contains projects;
each project can contain:

- locomotives, passenger wagons, goods wagons and train consists;
- locomotive decoder snapshots and whistle rules;
- stations and platforms;
- workflows;
- journeys with ordered stations, an `IsActive` flag and a `JourneyEventPlan`;
- modular `FeedbackSources` (`Occupancy`, `Rfid`, `Camera`) and `FeedbackVehicleBindings`;
- a `TrackPlanDocument`;
- a `SignalBoxPlan`;
- dated timetable services and their project-wide turnaround policy; and
- 5x5 matrix images.

The current sample is `MOBAflow/solution.json`. `MOBAflow/data.json` contains
shared master data loaded through `MasterDataStore`.

### Journeys and feedback

`InPortCounterService` subscribes to the project's composed `IFeedbackSource` instances (`FeedbackSourceComposer`), counts accepted activations per configured InPort, stamps authoritative UTC `ObservedAtUtc` via `TimeProvider.GetUtcNow()`, and
persists counts through `IInPortCounterStore` / `FileInPortCounterStore`. Projects with no explicit `FeedbackSources` default to a 1:1 `Z21OccupancyFeedbackSource`; explicit `Rfid`/`Camera`/custom sources map technical channels to 1-based `InPort`s (sharing an `InPort` only when all mappings set `AllowSharedInPort = true`). The host states the storage with
a required `InPortCounterPersistence`: WinUI gives each project runtime its own store
(`%LOCALAPPDATA%/MOBAflow/inport-counters/{projectId:N}.json`), Android one counter service that switches to
the selected project's file in its app-data directory, and a host that registers nothing keeps counts in
memory. Counts survive restarts; timestamps and lap
timing do not. Set/reset commands save corrections without publishing feedback
activations. An unreadable store disables counting until a later load succeeds
or an explicit reset replaces the saved counts. A journey's
`EventPlan` holds independent `JourneyEvent` entries (InPort, count, optional
workflow, optional `RequiredSourceType` / `RequiredLocomotiveId`, enabled). For every accepted activation, `JourneyManager` evaluates all
journeys marked `IsActive` and starts the workflow of each enabled event whose
InPort counter has just reached its count and matches any required source type and `Known` locomotive identity, attaching `SourceFeedback` (`FeedbackCountedObservation`) to `ActionExecutionContext`. Virtual stops change only through the
`ChangeJourneyStop` workflow action. Moving beyond the last stop leaves it unchanged.
There is no automatic completion, restart or follow-up journey. Counts without a
matching rule do nothing; the journey remains active. The current
stop is stored separately by `JourneyRuntimeStateStore` and exposed through
snapshots and MOBApi.

Timetable definitions remain part of the solution. Operator holds,
cancellations, actual times and live train/journey assignments are stored in a
separate project-scoped timetable session file. Runtime journey snapshots can
infer arrivals only when exactly one nonterminal service owns that journey;
departures remain manual dispatcher decisions.

The high-level flow is:

```text
Feedback sources (Z21 R-BUS fallback, RFID, Camera, custom IFeedbackSource)
  -> FeedbackSourceComposer -> InPortCounterService (authoritative UTC + count per InPort)
  -> FeedbackCountedObservation -> JourneyManager (all active journeys + optional SourceType/LocomotiveId filter)
  -> FeedbackReceivedEvent / FeedbackStateChangedEvent -> PlatformManager, TrackPlan, Whistle, Recording, Interlocking
  -> MobaRuntimeSnapshot (InPortCounters + FeedbackSources)
```

## Workflows

A workflow stores an ordered `List<WorkflowAction>` and is reusable by multiple
event assignments through its stable ID. List order determines execution order;
`Number` is only the displayed ordinal. The workflow has no trigger or graph nodes.

`WorkflowValidator` checks workflow/action IDs, nonempty lists, typed payloads and
nonnegative `DelayAfterMs`. `WorkflowService` awaits each action and its delay,
propagates cancellation and stops at the first failure. It validates the selected
workflow independently of unrelated unfinished drafts.

`ActionExecutionContext` already provides project, journey, active session, stop,
platform and service dependencies. Its factory creates a separate context container
per invocation, including the triggering `IEvent` and event-definition ID. Later
actions see intentional stop updates in that invocation. The current Event Manager
supports feedback assignments; accepting generic event data does not add new subscriptions.
`WorkflowExecutionCoordinator` retains its FIFO and cancellation responsibilities.

Dry-run uses `WorkflowEffectPlanner`; it never calls an
`IWorkflowActionHandler`, waits for a delay, or performs network, hardware,
audio, script, display, filesystem-script, or mutable journey effects. Live
execution dispatches actions through `ActionExecutor` to typed handlers:

| Action type | Current runtime behavior |
| --- | --- |
| `Announcement` | Generate station-aware text and speak it locally |
| `Audio` | Play a local WAV file |
| `Command` | Send configured raw command bytes to the Z21 |
| `ExecuteScript` | Execute a PowerShell script with arguments |
| `SelectSignalAspect` | Resolve and send the configured multiplex signal command |
| `TrainDestinationDisplay` | Registered, but currently logs/skips when no display service is configured |
| `ChangeJourneyStop` | Move the active journey to the next or selected station |
| `Matrix` | Persisted enum value; no handler is registered |

Every run publishes correlated `WorkflowLifecycleEvent` records with source,
execution, optional parent, workflow and step IDs; mode; monotonic sequence;
attempt; timestamp; elapsed duration; and sanitized result/detail. The
in-memory `WorkflowTraceStore` retains at most 100 executions and 10,000 entries
by default. Trace persistence is deliberately outside `solution.json`.

EventManagerPage and WorkflowsPage use the same `WorkflowLibraryViewModel` and
the authoritative wrappers from `ProjectViewModel.Workflows`. EventManagerPage
shows compact event rows, a searchable workflow Values panel and selected
event Properties. It toggles the journey's active flag, resets the InPort
counters and supports workflow assignment and event move/copy through the shared
solution history (`ISolutionHistoryService`), with no separate per-page stack.
Events stay editable while a journey is active; each change is re-applied to the
runtime. WorkflowsPage owns workflow authoring,
validation, dry-run and trace; both pages share the library and autosave state.
The workflow editor provides typed action settings, reordering, and duplication.
Its **Graph** view (`WorkflowGraphCanvasControl`, WinUI only) is a projection of the same
ordered action list: node positions, selection and validation markers are ViewModel
presentation state and are not persisted ([issue #378](https://github.com/ahuelsmann/MOBAflow/issues/378)).
Deleting a workflow is blocked while any journey event references it.

The earlier graph *model* executor and its authoring controls have been removed. Earlier graph
metadata/IDs remain readable, but actions are empty and execution is rejected until
the operator recreates the workflow. There is no automatic flattening or parallel
legacy executor. The existing lifecycle field `StepId` now holds the action ID.
See [issue #132](https://github.com/ahuelsmann/MOBAflow/issues/132).

## Track plan

`Domain.TrackPlanDocument` is the persisted neutral format.
`TrackPlanEditorDocument` (`FromDomainDocument`/`ToDomainDocument`) maps it to the editable plan, using the
`ITrackCatalog` of the configured catalogue (Piko A).
`TrackPlanSolutionBinder` keeps the selected project and editor synchronized across edits and shared history
replays; `TrackPlanEditorService` records placement, grouped move, snap, rotate, disconnect, delete, and
feedback `InPort` edits into `ISolutionHistoryService` (`TrackPlan.Editor/UndoRedoService<T>` is retired).

The dependency direction is:

```text
TrackLibrary.Base -> TrackPlan.Renderer -> TrackPlan.Editor
TrackLibrary.Base -> TrackLibrary.PikoA (implements ITrackCatalog)
MOBAflow -> composes the catalogue, Win2D input and drawing
```

Vendor-specific geometry must not be added to the neutral renderer or editor.

## Display pipeline

The display library renders labels and clocks into RGB565 frames. The registered
`UdpDisplayFrameSender` opens a `DisplayProtocolFrameSession`, negotiates device
capabilities and sends each frame as one atomic version-1 transaction.
`UdpDisplayDeviceClient` owns the interactive diagnostic session used by the
desktop Display page.

```text
Display configuration
  -> SkiaFrameRenderer / ClockRenderer
  -> RGB565 big-endian frame
  -> Hello / BeginFrame / FrameRegion(s) / CompleteFrame
  -> versioned UDP datagrams
  -> ESP32-S3 target
```

The session validates dimensions, pixel format, rotation and atomic-frame
capabilities before sending frame data. Regions respect the negotiated payload
limit and carry packet ordering metadata; completion is accepted only after the
firmware has assembled and CRC-validated the full frame. See
`MOBAdisplay/docs/protocol.md`. MOBAflow stores one explicit IP address and UDP
port in user settings. The Display page validates that endpoint, negotiates live
capabilities, reports health, and gates test and optional commands against the
current session. It does not persist capabilities, identities, session IDs, or
credentials. No production destination-display workflow service is wired into
the default action handler yet.

The frame scheduler options have no target address by default. The UDP frame sender rejects an
unconfigured address before creating a transport connection.

`MOBAdisplay/esp32/src/main.cpp` implements the current 240x280 receiver: Wi-Fi
setup/status endpoints, a length-safe version-1 parser, bounded replay
protection, `FrameAssembler` staging and atomic TFT presentation.
`MOBAdisplay/MobaDisplay/MobaDisplay.ino` is an older standalone color-test
sketch and does not implement networking.

## MOBApi endpoints

MOBApi maps controllers plus two SignalR hubs.

| Route | Purpose |
| --- | --- |
| `GET /api/status` | API/runtime host status and clients |
| `GET/PUT /api/solution` | Current solution cache |
| `GET /api/solution/meta` | Solution metadata |
| `GET /api/runtime/meta?projectId={id}` | Runtime cache metadata of one project |
| `GET /api/runtime/snapshot?projectId={id}` | Current runtime snapshot of one project |
| `PUT /api/runtime/snapshot` | Store a snapshot; the snapshot names its project (`projectId`) |
| `POST /api/runtime/commands/signal-aspect` | Queue/forward a signal command (every command names its `projectId`) |
| `POST /api/runtime/commands/locomotive/drive` | Queue/forward a drive command |
| `POST /api/runtime/commands/locomotive/function` | Queue/forward a function command |
| `GET /api/runtime/commands/pending` | Consume pending commands |
| `GET /api/runtime/journeys/{id}/feedback-progress` | Read journey progress |
| `POST /api/runtime/journeys/{id}/feedback-progress/reset` | Reset journey progress |
| `POST /api/clients/register` | Register a client |
| `POST /api/clients/unregister` | Unregister a client |
| `GET /api/photos/health` | Photo service health |
| `GET /api/photos/file` | Serve a stored photo |
| `POST /api/photos/upload` | Store a photo and notify clients |
| `/runtime-hub` | Live runtime and solution notifications |
| `/photos-hub` | Photo notifications |

`PUT /api/solution` validates and caches the raw JSON body. Its optional
`X-MOBAflow-Solution-Path` and `X-MOBAflow-Active-Project` headers supply metadata.
Each uses a parameter-scoped binder that keeps the first value exposed by ASP.NET Core,
including an empty or whitespace value, without joining repeated values or splitting
commas. A missing header remains `null`; Kestrel removes HTTP optional whitespace on
the wire before binding. Invalid solution JSON returns `400` without changing the
solution or snapshot caches or broadcasting a solution update.

The default HTTP port is `5001`. `UdpDiscoveryService` runs in standalone MOBApi
unless `MOBAFLOW_DISCOVERY_IN_WINUI` indicates that the WinUI host owns
discovery. Discovery responses carry the address and HTTP port
(`MOBAFLOW_REST_API|ip|port`).

MOBAsmart's quick HTTP discovery pass uses the same private IPv4 candidate
filter as its full subnet scan: recent addresses first, then nearby hosts, with
duplicates removed. Explicit saved addresses have no special factory-address
exception. Its named HTTP clients and SignalR HTTP transport target MOBApi
directly and do not automatically follow HTTP redirects.

MOBApi has no authentication: every REST and SignalR operation is available over
plain HTTP to every device in the home network, as described in the
[operating model](../../SECURITY.md#operating-model). Every remote command passes one
admission step that validates its values before it is forwarded to MOBAflow or
queued; the fallback queue holds at most 128 commands. Every command that this
admission step rejects (failed validation or full queue) increments the counter
`moba.runtime_commands.rejected` of the meter `Moba.MOBApi`, tagged with `reason`
(`invalid` or `queue_full`) and `command`; a full queue is also logged as a
warning. Malformed requests that the REST or SignalR boundary rejects earlier
(for example a missing body or an unparsable project, signal or aspect value) are
not counted. Watch the counter live with
`dotnet-counters monitor --name MOBApi --counters Moba.MOBApi`.

MOBAflow starts MOBApi from an isolated copy of its build output so updates and
cleanup do not race the running process.

## App surfaces

### MOBAflow navigation

The current page registration includes Overview, Solution, Locomotives,
Passenger Wagons, Goods Wagons, Trains, Workflows, Stations, Journeys, Timetable, Event
Manager, Journey Map, Train Control, Track Plan, Signal Box, ESP32 Display,
Matrix Images, Monitor, Recorder, Help, Info and Settings.

On the **Trains** page, `TrainCardDialog` presents an ephemeral read-only
**Planned consist · Edited Solution data** card produced by `TrainCardBuilder`
and `TrainCardViewModel`, with optional A5 portrait print preparation through
`ITrainCardPrintService` / `TrainCardPrintService`, without mutating Solution
models, saving JSON, or calling runtime/hardware paths.

Page availability and Preview labels are controlled by the keyed
`FeatureToggles.Pages` entries of the SharedUI `UiSettings` root; pages without an entry use the defaults of
`FeatureToggleRegistry`.

### Shared solution Undo/Redo

MOBAflow Desktop shares one in-memory `ISolutionHistoryService` (`100`-step capacity)
across the shell command bar (`Undo` / `Redo` buttons, `HistoryStatusInfoBar`, and
focus-safe `Ctrl+Z` / `Ctrl+Y` / `Ctrl+Shift+Z` shortcuts) and all desktop editing
pages, including `EventManagerPage`, `TrackPlanPage`, locomotive decoder CV imports,
whistle-rule edits, and Train Control function appearance. The history is cleared
when opening or creating a solution and excludes runtime `InPort` counters, live Z21
commands, `AppSettings`/`UiSettings`, `TrackPlanDocument` viewport zoom/pan state,
and read-only interlocking/handbook metadata.

### MOBAsmart tabs

MOBAsmart exposes four tabs: Counter, SignalBox, Engines and Control.
The pages are mounted lazily by `AppTabHostPage` to reduce startup work.

## Configuration

| File | Role |
| --- | --- |
| `global.json` | Required .NET SDK feature band |
| `Directory.Packages.props` | Central package versions |
| `Directory.Build.props` / `.targets` | Shared build policy |
| `version.json` | MinVer settings |
| `MOBAflow/appsettings.json` | Shipped desktop defaults |
| `MOBAflow/appsettings.schema.json` | Settings schema |
| `MOBAflow/Build/Schemas/*.schema.json` | Build-time data schemas |

Important application sections are `Z21`, `RestApi`, `Speech`, `Application`,
`Counter`, `HealthCheck`, `SignalBox` and `TrainControl` (neutral `AppSettings` in `Common`) and `Display`,
`Layout`, `FeatureToggles`, `WinUiTrainControlHost` and `MauiTrainControlHost` (`UiSettings` in `SharedUI`).

## Build and test entry points

```powershell
dotnet build MOBAflow/MOBAflow.csproj
dotnet restore MOBAsmart/MOBAsmart.csproj
dotnet build MOBAsmart/MOBAsmart.csproj --framework net10.0-android
dotnet build MOBApi/MOBApi.csproj
dotnet test Test/Test.csproj
```

The WinUI project requires Windows tooling and MOBAsmart requires the Android
MAUI workload. Cross-platform projects and most tests can be built separately.
See `docs/developer/BUILD-PERFORMANCE.md` for the clean Android Release AAB workflow,
fast local configurations, and coverage commands. For `dotnet restore`, `-f`
means `--force`; use `--framework` with `dotnet build` or `dotnet publish` when
framework selection is required.

Repository-defined CI and release workflows live in `.github/workflows/`.
SonarCloud, CodeQL default setup and Dependabot run as hosted GitHub
integrations without a workflow file in the repository.

## Legal and third-party surface

MOBAflow is MIT licensed. Direct package versions are managed centrally and
their license surface is summarized in `docs/user/THIRD-PARTY-NOTICES.md`. External
product names such as Roco Z21, Piko A, AnyRail and ESP32 identify compatibility
only; MOBAflow is independent from their vendors.
