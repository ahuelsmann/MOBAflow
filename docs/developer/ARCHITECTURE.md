# MOBAflow Architecture

## 📐 System Overview

For the current repository-wide implementation reference, including pages,
models, workflow action support, display rendering, ESP32-S3 transport,
configuration files, build/deploy commands, and documentation findings, see
[`PROJECT-REFERENCE.md`](PROJECT-REFERENCE.md).

MOBAflow is built on **Clean Architecture** principles with a clear
separation of concerns:

```mermaid
flowchart TD
    WinUI["MOBAflow Desktop"] --> SharedUI
    MAUI["MOBAsmart"] --> SharedUI
    SharedUI --> Runtime["Backend / project runtimes"]
    Runtime --> Domain
    Runtime --> Z21["Z21 UDP"]
    WinUI <-->|"REST + SignalR"| API["MOBApi caches and bridge"]
    MAUI <-->|"REST + SignalR"| API
    MAUI -->|"direct UDP"| Z21
    API --> Contracts
    API --> Common
```

MOBApi is deliberately a thin standalone host that references `Contracts` and
`Common`, not `SharedUI` or `Backend`. MOBAflow publishes the current solution and runtime
snapshots to it and consumes remote commands from it.

## 🏗️ Architecture Layers

### Project dependency rules

Dependencies point from the hosts towards `Domain`. This table defines the allowed
dependency graph, not an inventory of direct `ProjectReference` entries. A project
may reference any project it reaches through these edges, never one above it. The
architecture test reads this table and checks transitive reachability. For example,
MOBAsmart directly references `SharedUI`, `Common` and `Sound`; its allowed speech
dependency is `Speech.Base`, reached through the shared projects. Read the project
files for the actual direct references, including conditional entries.

| Project | Root namespace | References |
| --- | --- | --- |
| `Domain` | `Moba.Domain` | none |
| `Feedback.Base` | `Moba.Feedback.Base` | `Domain` |
| `TrackLibrary.Base` | `Moba.TrackLibrary.Base` | none |
| `Contracts` | `Moba.Contracts` | `Domain` |
| `Common` | `Moba.Common` | `Contracts`, `Domain` |
| `Sound` | `Moba.Sound` | `Common` |
| `Speech.Base` | `Moba.Speech.Base` | `Common` |
| `Speech.Azure` | `Moba.Speech.Azure` | `Speech.Base` |
| `Speech.Piper` | `Moba.Speech.Piper` | `Speech.Base` |
| `Speech.SystemSpeech` | `Moba.Speech.SystemSpeech` | `Speech.Base` |
| `Backend` | `Moba.Backend` | `Common`, `Domain`, `Feedback.Base`, `Sound`, `Speech.Base` |
| `TrackPlan.Renderer` | `Moba.TrackPlan.Renderer` | `TrackLibrary.Base` |
| `TrackLibrary.PikoA` | `Moba.TrackLibrary.PikoA` | `TrackLibrary.Base` |
| `TrackPlan.Editor` | `Moba.TrackPlan.Editor` | `Domain`, `TrackLibrary.Base`, `TrackPlan.Renderer` |
| `MOBAdisplay` | `Moba.MOBAdisplay` | `Domain` |
| `MOBApi` | `Moba.MOBApi` | `Common`, `Contracts` |
| `MOBAdemo` | `Moba.Demo` | none |
| `SharedUI` | `Moba.SharedUI` | `Backend`, `Common`, `MOBAdisplay`, `TrackPlan.Renderer`, `TrackPlan.Editor` |
| `MOBAflow` (WinUI host) | `Moba.MOBAflow` | `Backend`, `Common`, `MOBApi`, `SharedUI`, `TrackLibrary.Base`, `TrackPlan.Renderer`, `TrackLibrary.PikoA`, `TrackPlan.Editor`, `MOBAdisplay`, `Speech.Azure`, `Speech.Piper`, `Speech.SystemSpeech` |
| `MOBAsmart` (MAUI host) | `Moba.MOBAsmart` | `SharedUI`, `Common`, `Sound`, `Speech.Base` |

`MOBAdemo` only serves the static MOBAdemo web showcase: the files of its web root (precompressed `.br`/`.gz`
variants selected by `Accept-Encoding`), `/health` and `/robots.txt`, with security and cache headers, neutral plain-text
errors and GET/HEAD only. Requests are limited per client address (60 non-static requests per minute, 200 static-file
requests per hour, then HTTP 429 with `Retry-After`); the client address comes from one forwarded-headers pass.
It references no other project and is not part of the runtime, MOBApi or app graph.

Further rules:

- Only `MOBAflow` uses WinUI and only `MOBAsmart` uses MAUI. Every other
  project stays free of UI framework types. `Speech.Azure`, `Speech.Piper` and `Speech.SystemSpeech` target Windows
  for synthesis; `Speech.Base` remains platform-neutral and is the only speech project referenced by MOBAsmart.
- Project references point to projects in `Moba.slnx`. The rules also apply
  to `Directory.Build.props`, `Directory.Build.targets` and imported build files.
- Every namespace declared in a project starts with the root namespace in the
  table.
- A new project needs a row in this table.
- Single-host ViewModels, concrete services, shell contracts, and interop in `SharedUI` live below `Moba.SharedUI.Desktop` (for `MOBAflow`) and `Moba.SharedUI.Mobile` (for `MOBAsmart`), while UI service role interfaces remain in `SharedUI/Interface` (`Moba.SharedUI.Interface`). `MOBAsmart` and `Moba.SharedUI.Mobile` never use `Moba.SharedUI.Desktop`; `MOBAflow` and `Moba.SharedUI.Desktop` never use `Moba.SharedUI.Mobile`; and neutral `SharedUI` folders never use either `Moba.SharedUI.Desktop` or `Moba.SharedUI.Mobile`.

`Test/Architecture/SolutionArchitectureTests.cs` enforces these rules from this
table, the project and build files, and the C# syntax of the sources; a failure
message names the broken rule.

### Common and Contracts boundary

`Contracts` holds the wire types shared by MOBApi, MOBAflow and MOBAsmart: runtime snapshots, remote runtime
commands, hub method names and the MOBApi discovery protocol (`Contracts/Runtime`, `Contracts/Discovery`).
`Common` keeps neutral infrastructure used by several projects and declares only these namespaces below
`Moba.Common`:

| Namespace | Content |
| --- | --- |
| `Configuration` | The neutral `AppSettings` root and the sections Backend, speech and the hosts read |
| `Discovery` | LAN address helpers, the MOBApi UDP discovery responder and the MOBApi path and deployment helpers |
| `Events` | `IEvent`, the event bus and the runtime, Z21, workflow, solution and REST events |
| `Extension`, `IO`, `Validation` | Task helpers, the file-system abstraction and JSON validation |
| `Multiplex` | Viessmann multiplex signal definitions shared by Backend, `SharedUI` and both hosts |
| `Path` | Photo path and remote photo URI helpers |
| `Recording` | Recording and replay format, session and validation types |
| `Serilog` | The in-memory log sink |

UI layout, feature toggles, navigation and presentation helpers belong to `SharedUI` or the host that uses
them; the `UiSettings` root in `SharedUI/Configuration` extends `AppSettings` and holds the Train Control page
settings (`TrainControl`). `SolutionArchitectureTests` reads this table and fails when `Common` declares another
namespace or a type named like a `SharedUI` settings type; a new `Common` namespace needs a row here.

The theme flags `IsDarkMode` and `UseSystemTheme` stay in the neutral `Application` section. That section also
holds values that are not about the UI (`LastSolutionPath`, `AutoStartWebApp`, `PhotoStoragePath`). Moving only
the two flags while keeping their JSON path would need a second `Application` object on `UiSettings`, and a
separate UI theme section would be a settings-format decision.

### Speech dependency rule

`Speech.Base` owns the provider contracts, structured results and shared output. `AnnouncementService`,
workflow execution contexts and the Settings test command all use `ISpeechOutput`. It captures the current
provider ID and shared request options on each call. Local providers synthesize WAV data without opening
an audio device; MOBAflow's cancellable WAV player owns audible playback. `Sound` keeps sound effects and
no longer references `System.Speech`. Android registers `NullSpeechOutput` and includes no Windows provider.

The Windows host shares one `AudioCache` below `%LOCALAPPDATA%/MOBAflow/SpeechCache`. It stores WAV files and an
atomic index under SHA-256 keys; request text and provider options are absent from file names and the index.
The default WAV limit is 500 MiB (`Speech.CacheSizeLimitMegabytes`); least recently played entries are evicted, and
synthesized audio is stored only after successful playback. The limit also applies before cache hits. A lock file
serializes cache access across MOBAflow processes, which reload the index for every operation.
Providers prepare a synthesis snapshot before cache lookup. Identical concurrent misses share one provider call,
which stays joinable until its audio has played and been stored, while each caller owns its wait and playback
cancellation. The last cancelled waiter cancels the shared synthesis;
host disposal cancels and awaits synthesis and playback. Clearing the cache invalidates writes from older work.
When a provider fails as `Unavailable` or `Failed`, `SpeechOutput` falls back to the first available local provider
other than the failed one (an empty `Speech.FallbackProviderId` means "None" and disables fallback; otherwise configured `Speech.FallbackProviderId`, then Piper if configured, then System Speech), records
a `SpeechDiagnostic` (`FallbackUsed` / `AnnouncementSkipped`) surfaced by `SpeechHealthCheck`, `HealthCheckService`,
`SystemStatusViewModel`, and `SettingsPageViewModel`, and—for transient non-local `Unavailable` misses—enqueues a
background `PendingSynthesisQueue` entry that writes completed WAVs into `AudioCache` with exponential backoff without
replaying missed announcements. `Speech.Azure` reads its region from `AppSettings` and its subscription key from
`ISpeechCredentialStore` (`WindowsSpeechCredentialStore` on Windows), keeping keys out of settings JSON, logs, diagnostics,
and SHA-256 cache keys.

#### Adding a speech provider

1. **Create a dedicated provider library** (`Speech.<Name>`) referencing only `Speech.Base` (and `Common` if configuration
   is needed). Target Windows when the adapter uses Windows-only SDKs or tools; never reference concrete provider
   projects from `SharedUI`, `Backend`, `MOBApi`, or `MOBAsmart`.
2. **Implement `ISpeechProvider`** (`Id`, `DisplayName`, `IsLocal`, `GetCapabilitiesAsync`, `PrepareSynthesis`,
   `SynthesizeAsync`):
   - Synthesize RIFF PCM WAV bytes in memory without opening an audio output device.
   - Capture current provider options in `PrepareSynthesis` and build a deterministic fingerprint via
     `SpeechCacheKey.Fingerprint(...)` covering only non-secret synthesis inputs (never credentials).
   - Mark non-transient failures (such as `401`/`403` authentication rejections) with `isTransient: false` so
     `PendingSynthesisQueue` does not retry them.
3. **Register the provider in the Windows host** (`MOBAflow/Extensions/MobaWinUiServiceCollectionExtensions.cs`) via
   `services.AddSingleton<ISpeechProvider, ...>()`. Keep secrets in `ISpeechCredentialStore` and settings in
   `Common/Configuration/AppSettings.Sections.cs` + `MOBAflow/appsettings.schema.json`.
4. **Update tests and architecture docs**: add unit tests covering `GetCapabilitiesAsync`, WAV output/error handling,
   and secret exclusion, and register the new project in the project dependency table in `docs/developer/ARCHITECTURE.md`
   (verified by `SolutionArchitectureTests`) and in `docs/developer/PROJECT-REFERENCE.md`.

### Track-plan dependency rule

Track-plan code follows an explicit inward dependency direction:

`TrackLibrary.Base contracts → TrackPlan.Renderer, TrackPlan.Editor → platform adapters`

`TrackLibrary.PikoA` implements catalogue-specific geometry (`ITrackCatalog`) and may depend only on
`TrackLibrary.Base`. `TrackPlan.Editor` owns the editable plan, placement geometry, snapping,
validation and render scene and reaches the catalogue only through `ITrackCatalog`; neither the
renderer nor the editor references Piko A. `TrackPlan.Editor` keeps no private undo/redo stack
(`UndoRedoService<T>` is retired); `SharedUI`'s `TrackPlanEditorService` records track-plan edits into
the shared `ISolutionHistoryService`. Win2D conversion stays in the Windows host. Runtime projection of
EventBus feedback, timers and railroad state belongs to `Backend/Service/TrackPlan`, not `SharedUI`.
`Test/TrackPlanRenderer/TrackLayoutArchitectureTests.cs` protects these rules.

### Platform adapter rule

Shared projects hold platform-neutral contracts, null objects and coordination logic; platform-specific
implementations belong in the host that uses the role.

### Feedback dependency rule

`Feedback.Base` owns the platform-neutral `IFeedbackSource`, `IFeedbackSourceProvider`, `FeedbackSourceConfig`,
`FeedbackSourceHealth`, `FeedbackRawObservation`, `FeedbackCountedObservation`, `FeedbackVehicleIdentity`, and
`NullFeedbackSource` contracts and references **`Domain` only** (zero dependencies on `Common`, Z21 UDP sockets,
or UI frameworks). `Backend` hosts `Z21OccupancyFeedbackSource`, `SimulatedRfidFeedbackSource`,
`SimulatedCameraFeedbackSource`, and `FeedbackSourceComposer`, while `InPortCounterService` remains the sole
owner of `InPort` counter state, persistence, and host-UTC `TimeProvider.GetUtcNow()` timestamps.
All downstream feedback consumers (`JourneyManager`, `PlatformManager`, `TrackPlanRailroadStateProjector`,
`LocomotiveWhistleAutomationService`, `TrackPlanFeedbackHighlighter`, `CoreRecordingEventMappers`,
`InterlockingRuntimeService`, and `SimulateFeedbackAsync`) consume the unified `InPortCounterService` stream
rather than raw `IZ21.Received` or direct Z21 `EventBus` publications.

- **Sound:** `Sound` contains `ISoundPlayer` and `NullSoundPlayer` and has no Windows API or package. MOBAflow
  plays WAV files through its internal `WindowsSoundPlayer`; MOBAsmart registers `NullSoundPlayer`. Every host
  registers a sound player and an `ISpeechOutput`: the shared `ActionExecutionContext` registration requires both.
- **Discovery addresses:** [`ILocalIpv4AddressSource`](../../Common/Discovery/ILocalIpv4AddressSource.cs) supplies
  private LAN addresses for the /24 candidate scans used by Z21 and MOBApi discovery. Shared backend registration
  defaults to [`NetworkInterfaceIpv4AddressSource`](../../Common/Discovery/NetworkInterfaceIpv4AddressSource.cs).
  MAUI registers [`AndroidLocalIpv4AddressSource`](../../MOBAsmart/Service/AndroidLocalIpv4AddressSource.cs), which
  merges those interface addresses with Android's active-network addresses from `ConnectivityManager`.
  Both `Z21DiscoveryService` and MOBAsmart's `RestApiDiscoveryService` consume the platform-selected source.
- **Files:** `SharedUI/Interface` defines one interface per file role: `ISolutionIoService` (solution
  new/load/save, with `CanPersist`), `IFilePickerService` (open and save pickers) and `IPhotoStorageService`
  (vehicle photos below the photo root). MOBAflow implements them in `SolutionFileService`, `FilePickerService`
  and `PhotoStorageService`; the first two get the main window ID from `WinUiWindowContext`, and
  `SolutionFileService` also gets the XAML root there for its dialogs. Only MOBAflow implements the file roles
  and registers `ISolutionIoService`; MOBAsmart has no solution file access and registers
  `NullFilePickerService` as its `IFilePickerService`. `SolutionSession`, `MobileSolutionContext` and the
  solution, project and workflow wrappers receive the picker, the preview sound player and the logger factory
  through the required `SolutionViewModelServices` record, which each host registers (MOBAsmart with
  `NullFilePickerService` and `NullSoundPlayer`). `NullSolutionIoService` (`CanPersist` is false) serves tests
  only. Consumers request only the role they use; there is no aggregate file interface.
  `PhotoAssignmentService` combines picking and storing for the locomotive and wagon pages.

### 1. **Domain Layer** (`Domain/`)

**Purpose:** Pure business logic, independent from UI or infrastructure.

**Content:**

- POCO Models (Solution, Journey, Workflow, FeedbackPoint, etc.)
- Domain Events & Aggregates
- Business Rules & Validation Logic

**Key Classes:**

The persisted domain uses mutable POCO classes such as `Solution`, `Project`,
`Journey`, `Station`, `Workflow`, and `WorkflowAction`. A workflow stores a
reusable ordered list of typed actions. Events reference its stable ID and supply
the context of each execution. Runtime snapshots
are the immutable boundary exposed to UI consumers.

**Domain rules:** a rule that needs only the data of one domain object lives on that object, without I/O, time or
runtime state, and leaves user-facing findings to the Backend. Such a rule returns values or domain issue records, or
throws a domain exception for an invalid request. RF-27 ([#339](https://github.com/ahuelsmann/MOBAflow/issues/339))
moved the qualifying rules that its audit of `Backend` and `SharedUI` found. `Journey.ResolveStopTransition`
and `Journey.IndexOfStop` decide stop changes; `ResolveStopTransition` throws `InvalidOperationException` when the
configured target station is not a stop of the journey. `JourneyStopTransitionService` only applies the result to
the runtime `JourneySessionState`, and `JourneyManager` finds the current stop only through `Journey.IndexOfStop`.
`Station.ResolvePlatform` returns the selected platform or the first one, for announcements and the train-control
timetable strip. `LocomotiveWhistleRule.FindIssues` returns the `LocomotiveWhistleRuleIssue` values that keep a
rule from running; `LocomotiveWhistleAutomationService` turns them into English messages. `Locomotive` defines the
F0-F31 function range once (`MaxFunctionIndex`, `IsFunctionIndex`) and owns the stored function symbol and colour
edits (`SetFunctionSymbol`, `SetFunctionAppearance`, `ClearFunctionAppearance`): the list grows to the index, a
cleared slot stores `ClearedFunctionAppearance` (`"none"`) and a colour is stored only in the `#RRGGBB` form
(`IsStoredFunctionColor`). `FunctionPanel`, the appearance resolver, `TrainControlViewModel` and the mobile
coordinator's all-off loop use that range. The default assets and colours and the rendering of stored values stay in
`SharedUI/Appearance`; the Z21 packet bound and the wire-contract bound remain separate protocol facts.
`Workflow.FindStructureIssues` returns `IReadOnlyList<WorkflowStructureIssue>` with issue kinds and field paths;
`WorkflowValidator` turns them into coded, user-facing issues and adds the payload checks.
`Project.FindWorkflowsWithInvalidIds` returns an `IReadOnlySet<int>` of zero-based positions in
`Project.Workflows` whose ID is empty or repeats an earlier one; the Backend maps those positions to user-facing
issues. Validators that check consistency across many entities and produce user-facing findings, such as the
interlocking definition, digital address conflicts, timetable evaluation against runtime states and project
completeness, stay in `Backend/Service`.

**Characteristics:**

- ✅ **Framework-agnostic** - No dependencies on UI frameworks
- ✅ **Testable** - Unit tests without mocking UI
- ✅ **Reusable** - Shared across all platforms (MOBAflow, MOBAsmart)
- ✅ **Serializable** - JSON for configuration files

---

### 2. **Backend/Service Layer** (`Backend/`, `Common/`)

**Purpose:** Application services, coordination, external integrations.

**Content:**

- IZ21 (Z21 Control Station Communication)
- IMobaRuntime / MobaRuntimeService (authoritative runtime owner)
- `WorkflowService` (validated ordered action execution and dry-run planning)
- `WorkflowValidator` and `WorkflowEffectPlanner`
- `WorkflowExecutionCoordinator` (FIFO execution per journey)
- `WorkflowTraceStore` (bounded in-memory lifecycle projection)
- `ActionExecutor` and typed action handlers (shared validation/domain resolution)
- `IWorkflowEffectAdapter` / `ProductionWorkflowEffectAdapter` (replaceable external effects; production owns environment probes and output)
- `MasterDataStore` (shared cities/locomotives/multiplex master JSON, e.g. `data.json`)
- `ActiveProjectContext` (runtime project activation inside `MobaRuntimeService`)
- Runtime Snapshots (MobaRuntimeSnapshot, JourneyRuntimeSnapshot)
- Configuration & Settings Management (neutral `AppSettings` sections in `Common/Configuration`)
- Logging Infrastructure (Serilog)

**Key Interfaces:**

```csharp
public interface IZ21 : IZ21Connection, ILocoControl, IAccessoryControl, IZ21Diagnostics
{
}

public interface IMobaRuntime
{
    MobaRuntimeSnapshot Current { get; }
    Task ActivateProjectAsync(Project editableProject, CancellationToken cancellationToken = default);
    Task ConnectAsync(CancellationToken cancellationToken = default);
    Task SetTrackPowerAsync(bool isOn, CancellationToken cancellationToken = default);
}

public interface IActionExecutor
{
    Task ExecuteAsync(
        WorkflowAction action,
        ActionExecutionContext context,
        CancellationToken cancellationToken = default);
}

public interface IWorkflowService
{
    Task<WorkflowExecutionResult> ExecuteAsync(
        WorkflowExecutionRequest request,
        CancellationToken cancellationToken = default);
}
```

**Characteristics:**

- ✅ **UDP Communication** - Direct Z21 protocol (no HTTP/REST dependencies)
- ✅ **Async-First** - All I/O operations use async/await
- ✅ **DI-Friendly** - Registered in ServiceCollection
- ✅ **Logging** - Structured logging with Serilog

---

### 3. **Presentation Layer** (`SharedUI/`)

**Purpose:** Shared ViewModels, MVVM infrastructure, cross-platform utilities.

**Content:**

- `SolutionSession` (solution ownership, selection, dirty state and auto-save)
- MainWindowViewModel (shell: solution new/open/save, Z21 status, host commands, operating state and photo routing)
- `LayoutPersistenceService` (the single boundary that persists the saved layout)
- `UiSettings` settings root (`SharedUI/Configuration`): the neutral `AppSettings` plus layout, keyed feature toggles
  (`FeatureToggleRegistry`), display, Train Control page and per-host train-control settings; both hosts register
  one instance as `UiSettings` and `AppSettings`, so Backend keeps the neutral type and appsettings.json stays one file
- Page-specific ViewModels (JourneyViewModel, WorkflowViewModel, etc.)
- ViewModels read runtime state through narrow runtime roles and send commands through
  `IRuntimeCommandGateway` (see [Runtime command path](#runtime-command-path))
- MVVM Commands & Converters
- Observable Property Definitions

**Runtime access pattern:**

| ViewModel responsibility | Required dependency |
| --- | --- |
| Read current operating state | `IRuntimeSnapshotProvider` |
| Start, activate a project, connect or disconnect | `IConnectionRuntime` |
| Inspect traffic | `ITrafficMonitor` |
| Send an operator command | `IRuntimeCommandGateway` |

See the actual [runtime roles](../../Backend/Interface/IMobaRuntime.cs),
[command gateway](../../SharedUI/Interface/IRuntimeCommandGateway.cs), and
[MainWindowViewModel constructor](../../SharedUI/Desktop/ViewModel/MainWindowViewModel.cs).
ViewModels do not receive the complete `IMobaRuntime` or create their own gateway.

**Characteristics:**

- ✅ **Platform-Agnostic** - Used by MOBAflow and MOBAsmart (MOBApi is a thin REST host with only `Contracts` and `Common`)
- ✅ **MVVM Toolkit** - CommunityToolkit.Mvvm for source generators
- ✅ **Observable Properties** - Reactive UI updates
- ✅ **Commands** - RelayCommand for user interactions

---

### Runtime Boundary (Current Refactoring State)

The runtime split now covers the shared shell and the remaining
Z21-driven shared ViewModels:

```mermaid
flowchart TD
    VM["Shared ViewModels"] -->|"read state and lifecycle"| Roles["Narrow runtime roles"]
    VM -->|"operator commands"| Gateway["IRuntimeCommandGateway"]
    Roles --> Desktop["SelectedProjectRuntime / ProjectRuntimeHost"]
    Gateway --> Desktop
    Roles --> Mobile["MOBAsmart local runtime"]
    Gateway --> Routing["MobileRuntimeCoordinator"]
    Routing --> Mobile
    Routing -->|"remote fallback"| API["MOBApi command queue"]
```

On Windows, `ProjectRuntimeHost` owns the per-project runtimes and
`SelectedProjectRuntime` exposes the selected one. On Android, the read roles
resolve to the local runtime; the command coordinator chooses local or remote
execution. The full `IMobaRuntime` contract is reserved for hosts, gateways and
runtime services.

**Responsibilities of `IMobaRuntime` / `MobaRuntimeService`:**

- Owns Z21 connection state, auto-connect, disconnect and track power
- Owns active project execution via `ActiveProjectContext` and constructs
  `JourneyManager` when a project is activated
- Surfaces traffic monitor access, locomotive commands, multiplex signals,
  journey reset, and fail-safe / operator-ack state
- Publishes runtime projections via `MobaRuntimeSnapshot`
  (system, journeys, counters, locomotives and signal-box state)
- Implementation is split into partial files under `Backend/Service/`
  (`RuntimeApi`, `Z21Handlers`, `AutoConnect`, and the core snapshot/constructor file)

**ViewModel wiring:**

- `MainWindowViewModel`, `TrainControlViewModel` and `MauiViewModel` take only the runtime roles they
  read (`IRuntimeSnapshotProvider`, `IConnectionRuntime`, `ITrafficMonitor`) and a required
  `IRuntimeCommandGateway` from DI. `InPortCounterViewModel` reads `IRuntimeSnapshotProvider` and sends its
  reset through the gateway; `MonitorPageViewModel` reads `ITrafficMonitor` and `IRuntimeSnapshotProvider`
  and takes no gateway. MOBAsmart
  registers one `MobaRuntimeService` behind every role; MOBAflow registers the
  selected project's runtime (see below)
- Journey-related UI still receives state from snapshots rather than owning
  `JourneyManager` directly

**Solution ownership and the RF-24 boundary:**

- `SolutionSession` is the desktop owner of the loaded solution, selected project
  and journey, dirty state and auto-save. The WinUI host registers the same instance as
  `ISolutionSession`, `IProjectContext` and `IJourneySelectionContext`.
- Saves are written one at a time, and each takes its snapshot on the UI thread once it may write:
  `SolutionSaving` subscribers run there, the file receives a copy of the solution, never the live
  model, and a later write never holds an older state. The Save As picker also runs on the UI thread.
- Each snapshot records the edits it contains. When a write finishes, the UI thread checks whether
  an edit followed: only then does the save report Saved. A manual save (Save, Save As, the save
  before New) returns only once its file holds the latest edit, so edits made while its picker was
  open are written to the chosen file before New replaces the solution.
- Each loaded or new solution is a new generation; a save of an earlier generation is not
  started, and a finished one does not change the path or save state of the current solution.
- A change of a tracked object refreshes the runtime of the project that was selected when the
  object was tracked, so a late change after a project switch reaches the right runtime.
- MOBAsmart uses `MobileSolutionContext` as its `IProjectContext`, as described in
  [the mobile session boundary](#mobasmart-session-and-projection).
- Shared ViewModels and host services reach solution ownership through those
  contracts. Only the shell, the main window that hosts it, OverviewPage (Z21 status
  and telemetry) and the composition root remain explicitly named in
  [SolutionSessionArchitectureTests](../../Test/Architecture/SolutionSessionArchitectureTests.cs).
  RF-24 removed the page, layout and shell-state dependencies.
- The [RF-23 acceptance record](../../specs/008-project-runtimes/acceptance.md)
  maps the feature criteria to tests and distinguishes automated evidence from
  app/device and live-hardware checks.

**Shared solution history (`#137`):**

- `ISolutionHistoryService` (`SharedUI/Interface/`) and `SolutionHistoryService` (`SharedUI/Service/`,
  in-house zero-dependency `net10.0` journal bounded to `100` steps) own the single Undo/Redo history for
  the loaded `Solution` and clear it when a new or opened solution replaces the session.
- `SolutionSession` (`SolutionSession.cs` and `SolutionSession.Tracking.cs`) attaches property tracking
  across the wrapper tree as wrappers enter collections (independent of UI selection), coalesces consecutive
  edits on the same property until `CommitCoalescing()` (sealed on focus change or `Enter`), groups
  multi-property/collection operations via `BeginScope` and `SolutionHistoryEdits`, refreshes only the owning
  project's runtime snapshot once per replayed step, and triggers a single auto-save without sending Z21
  hardware commands or mutating `InPort` counters.
- `MainWindowViewModel.History.cs`, `SolutionHistoryCommandRunner`, and `SolutionShortcutGuard` expose the
  shell command-bar `Undo` / `Redo` buttons, dynamic tooltips, closable `HistoryStatusInfoBar`, Narrator
  announcements, and focus-safe `Ctrl+Z` / `Ctrl+Y` / `Ctrl+Shift+Z` shortcuts (yielding inside `TextBox`,
  `NumberBox`, `PasswordBox`, and `RichEditBox`).
- Both `EventManagerViewModel` (private `_undo`/`_redo` stacks removed) and `TrackPlanEditorService` /
  `TrackPlanViewModel` / `TrackPlanSolutionBinder` (`TrackPlan.Editor/UndoRedoService<T>` retired) record
  into and replay through the same `ISolutionHistoryService` instance.
- `Test/SharedUI/SolutionHistoryCoverageTests.cs` enforces the `FR-017` strict zero-uncovered ratchet across
  every persisted `Domain` property reachable from `Solution`.

**Locomotive presentation (RF-24 slice 2a):**

- The host owns one `LocomotivesPageViewModel`, shared by LocomotivesPage and the locomotive
  library in TrainsPage. It depends on ISolutionSession, existing I/O/settings services,
  LayoutColumnWidthsViewModel and the existing LocomotiveManagementViewModel; it has no shell dependency.
- Selection, search/filter identity, inventory CRUD, photo commands and panel expansion belong
  to the focused editor. The session keeps canonical project selection and auto-save ownership.
  Decoder/CV/passport presentation continues to use the same management instance.
- Uploaded-photo navigation stays in the shell and forwards locomotive assignments to the editor.
  The host supplies the Windows Explorer action; shared presentation contains no Explorer launch.
  Photo copying retains the initiating entity/solution checks and ignores results after disposal.
- The page coordinates visual column widths and matching load/unload subscriptions. Editor disposal
  releases session, collection and model handlers without changing bound state during shutdown.
  The architecture guard rejects shell dependencies in LocomotivesPage. Train-composition
  is extracted in slice 2c below; layout persistence is centralized in slice 6 below.

**Read-only locomotive/train usage (#306):**

- The pure [ILocomotiveTrainReferenceAnalyzer](../../Backend/Interface/ILocomotiveTrainReferenceAnalyzer.cs)
  scans explicit project-local locomotive vehicle entries. Its immutable locations preserve repeated
  positions and distinguish rule identity from finding identity. ProjectDiagnosticsService uses the
  same traversal for missing-reference errors; valid uses appear only in an explicit usage query.
- [ILocomotiveTrainRuntimeUsageReader](../../Backend/Interface/ILocomotiveTrainRuntimeUsageReader.cs)
  is an alias of the existing Windows ProjectRuntimeHost singleton, not a new owner. Shared Backend DI
  registers only the analyzer. The reader captures the actual ActiveProjectContext clone under the
  existing host-gate then activation-lock ordering, without I/O, lifecycle calls or queued RequestFactory execution.
- Request-local receipts bind existing host/owner/context/definition identities and are checked immediately
  before projection. Replacement, disposal and definition refresh invalidate them. Loaded definitions (A)
  can be Complete; retained definitions (B) and operative use (C) remain Unknown, so aggregate runtime
  evidence is at most Partial. No deletion permission or remote protocol is introduced.
- LocomotiveTrainUsageViewModel uses ISolutionSession load/model/selection events, cancellable request
  contexts and coalesced receipt checks on all-project snapshot hints. Raw callbacks marshal UI changes
  through IUiDispatcher. The existing locomotive page exposes Show usage and existing Messages merges
  source-qualified findings; coverage remains outside the Information filter. Delete and persistence stay unchanged.
- Messages Refresh rebuilds project diagnostics while retaining the current usage observation and its timestamp;
  only a new Show usage query reads fresh usage evidence. Session model-change notifications invalidate both
  edited and runtime query results without starting another read.

**Wagon presentation (RF-24 slice 2b):**

- The host owns one WagonsPageViewModel, shared by PassengerWagonPage, GoodsWagonPage and both
  wagon libraries in TrainsPage. It reads ISolutionSession directly and reuses the existing
  I/O/settings services and LayoutColumnWidthsViewModel without depending on the shell.
- Passenger/goods selection, search, stable filter identity, inventory CRUD, photos and persisted
  expansion state belong to this editor. The session owns project selection and auto-save;
  the inventory pages retain their visual column-width handling and load/unload subscriptions.
- The shell's small photo-assignment partial forwards uploaded photos to the active editor.
  The host adapts Windows Explorer launching. Asynchronous copies retain the initiating
  entity/solution checks, refresh image bindings for repeated paths and ignore results after disposal.
- The editor detaches session, project-collection and selected-model subscriptions at shutdown.
  The architecture guard rejects shell dependencies in both wagon inventory pages.
  Train composition is extracted in slice 2c below; layout persistence is centralized in slice 6 below.

**Train composition (RF-24 slice 2c):**

- The host owns one TrainsPageViewModel for TrainsPage. It reads ISolutionSession directly,
  shares the existing LocomotivesPageViewModel, WagonsPageViewModel and LayoutColumnWidthsViewModel,
  and keeps train/vehicle selection, search, train CRUD, composition order and panel expansion.
- Selection and solution replacement detach the previous train's VehiclesModified callback.
  Disposal releases session and train subscriptions without removing session-owned train property
  tracking. Vehicle callbacks preserve auto-save suppression and update the existing connection
  runtime's project snapshot; runtime ownership and operator command routing are unchanged.
- TrainsPage retains only visual layout and drag/drop coordination. Its architecture guard rejects
  MainWindowViewModel dependencies. The superseded Train partial is removed; the shell retains
  its Z21 status and journey snapshot projection (the counter projection moved in slice 5a).

**Train consist card (`#321`):**

- `TrainCardBuilder` (`SharedUI/Service/`) and `TrainCardPaginator` (`SharedUI/Service/`) stay pure and
  platform-neutral, copying edited `Solution` / `Project` / `Train` data into immutable `TrainCardSnapshot`
  records and paginating measured fragments without WinUI types, I/O, or runtime dependencies.
- `TrainCardViewModel` (`SharedUI/Desktop/ViewModel/`) reads `ISolutionSession` and captures one
  `TimeProvider` timestamp on open, without invoking `TrainsPageViewModel` editor mutations, Solution saves,
  runtime owners, or operator commands.
- `ITrainCardPrintService` (`SharedUI/Interface/`) decouples the ViewModel from the Windows-only
  `TrainCardPrintService` (`MOBAflow/Service/`, `Transient`), `TrainCardDialog` (`MOBAflow/View/`), and
  `MobaWinUiServiceCollectionExtensions` DI registrations (`TrainCardBuilder` singleton, `ITrainCardPrintService`
  and `TrainCardViewModel` transient).

**Station and platform presentation (RF-24 slice 3a):**

- The host owns one StationsPageViewModel for StationsPage, reading ISolutionSession directly.
  It owns station/platform selection, properties, CRUD and panel expansion, sharing the existing
  layout widths and settings. The Stations shell partial is removed and the architecture guard
  rejects shell dependencies in StationsPage.
- The page owns property tracking for its selected project-station and platform wrappers. Selection,
  project/solution replacement, collection removal and disposal detach previous tracking and
  collection subscriptions. A platform refresh also detaches discarded platform wrappers.
  The session still owns persistence and updates the current runtime snapshot for model edits.
- One WorkflowLibraryViewModel is registered through host DI and shared by the station workflow
  library and the other workflow surfaces. Search uses the same library state through
  every access path. The host supplies the dialog service, `IWorkflowValidator`, `IWorkflowDryRunService`
  (the Backend service that owns the runtime execution context for the test run), `IWorkflowTraceStore`,
  EventBus and logger as required constructor dependencies; the library never holds the runtime
  `ActionExecutionContext`. Workflow behavior stays in the existing editor.
- StationsPage keeps visual layout and workflow drag-start coordination, subscribing on load and
  unsubscribing on unload. Existing pixel widths and the properties star-column value are preserved.

**Journey and city presentation (RF-24 slice 3b):**

- The host owns one JourneysPageViewModel shared by JourneysPage, the shell reset command,
  EventManager status and deferred city-library loading. Its required dependencies are the
  session, command gateway, UI dispatcher, city/settings services,
  shared layout widths and logger. The Journey shell partial and city members are removed.
- The session keeps canonical project/journey selection and journey property tracking.
  The page owns journey/station CRUD, city search/loading, ItemClicked properties, selected
  station and open station-editor tracking, and panel expansion. Search and reordering replace
  the list source and reset its selection; a valid open station editor retains its properties
  and auto-save subscription even when the station is filtered out. Selecting a different station,
  closing/replacing the editor, changing journey/project/solution, refreshing station wrappers or
  disposal releases that tracking.
  A clicked journey remains the properties object when
  WinUI subsequently updates the canonical selection. Project changes publish the new items source
  before selecting its first journey through the session; journey/project/solution changes,
  station refresh and disposal detach obsolete
  station wrappers and collection subscriptions. Disposal does not remove session-owned journey tracking.
- Journey reset uses the injected IRuntimeCommandGateway. The journey runtime snapshot projection
  remains in the shell; no runtime lifecycle or routing is introduced.
  EventManagerViewModel reads IProjectContext, the existing workflow library and journey-page
  status directly. The architecture guard rejects shell dependencies in it and JourneysPage.
  Its reset-all counter binding receives the host `InPortCounterViewModel` command from navigation
  composition (slice 5a).
- Deferred city loading uses the existing ICityService and UI dispatcher, and ignores queued
  completion after disposal. JourneysPage retains visual layout/drag-drop coordination and
  load/unload subscriptions; existing width keys remain unchanged.

**Workflow presentation (RF-24 slice 4):**

- The host owns one WorkflowsPageViewModel for WorkflowsPage. Its required dependencies are the
  shared WorkflowLibraryViewModel, the settings service and a logger. It adds only the page
  presentation the library lacks: the persisted workflow-list, actions and properties panel
  expansion under the existing `Layout.WorkflowsPage` keys. The List/Graph toggle
  (`IsGraphViewActive`) and the actions column proportion are persisted under the same keys;
  `WorkflowGraphCanvasControl` is a WinUI projection of the ordered action list that subscribes to
  the shared library and forwards every edit through its commands (issue #378).
- Workflow selection, action editing and ordering, validation, dry run, trace and the properties
  editor object stay in the one WorkflowLibraryViewModel, which WorkflowsPage, StationsPage and
  EventManagerViewModel share through host DI. The Workflow shell partial, the shell's mirrored
  workflow/action selection, its unbound WorkflowsPage ItemClicked command and its workflow layout
  members are removed; no shell surface binds workflow state. Clearing the selected project already
  clears the library selection, so the shell no longer resets it separately.
- The shell disposes the shared library during shutdown through the station editor it owns;
  slice 6's final shell audit kept that single disposal there. The architecture guard rejects
  shell dependencies in WorkflowsPage, which keeps visual layout, drag-start and keyboard coordination.

**Counters and traffic monitor (RF-24 slice 5a):**

- The host owns one `InPortCounterViewModel` shared by OverviewPage (`Counters`) and the Event Manager's
  reset-all command. Its required dependencies are the session, `IRuntimeSnapshotProvider`, the decorated
  EventBus, `IRuntimeCommandGateway`, the shared `SettingsPageViewModel`, `ISettingsService` and a logger.
  It owns the feedback-point statistics, the target-lap/timer-filter settings with their persistence, the
  counter persistence error, the reset-all command and the projection of the runtime's authoritative
  counters. It rebuilds the statistics on the session's project change and on the settings page's
  feedback-count change, replacing the collection instead of mutating it, and ignores snapshots after disposal.
- `MonitorPageViewModel` no longer depends on the shell. It receives `ITrafficMonitor`, `IRuntimeSnapshotProvider`,
  the EventBus, the session, `ISettingsService`, the UI dispatcher and a logger; it owns the traffic packets
  (reloaded on `SelectedRuntimeChangedEvent`, capped at 100), the connection status derived from the runtime
  snapshot and the selected project's Z21 address, the clear command and the two persisted Monitor expansion
  flags under the existing `Layout.MonitorPage` keys. The architecture guard rejects shell dependencies in
  MonitorPage, whose code-behind keeps restoring and remembering the star values. As a host singleton resolved
  with the main window, it is created at start-up instead of on the first Monitor visit, so it follows
  `InMemorySink.LogAdded` and writes its "Monitor started" entry from then on; the page shows the same
  capped log.
- `SimulatedZ21PanelViewModel` owns the simulated Z21 column of the Monitor page (#476). It reads
  `ISelectedSimulatedZ21` anew for every refresh and click. The composition root registers each simulated transport in
  `SimulatedZ21Registry` under the event bus of its own connection, and `SelectedProjectSimulator` looks up the bus of
  the selected runtime, so the column cannot reach another project or a real Z21. It refreshes at most once per
  100 ms and only while the page is visible; with the simulator off it subscribes to nothing.
- The Counter shell partial, the shell's traffic region, its `ITrafficMonitor` dependency and the Monitor
  layout members are removed. The shell keeps the Z21 status and telemetry projection (`MainCurrent`,
  `Temperature`, `SupplyVoltage`, `VccVoltage` next to serial, firmware and hardware type) and the journey
  runtime projection. No shell surface binds the counter or monitor state, so `MainWindowLifecycleService` disposes both
  host instances once the shell confirmed shutdown and before the runtimes stop, through the callback of
  `MainWindowViewModel.PrepareForShutdownAsync`; a cancelled shutdown keeps them subscribed. MOBAsmart keeps its own counter projection in `MauiViewModel`.

**Diagnostics and system status (RF-24 slice 5b):**

- The host owns one `ProjectDiagnosticsViewModel`, exposed by the shell as `Diagnostics` because `MainWindow.xaml`
  binds the Messages pane. Its required dependencies are the session, `IProjectDiagnosticsService` and the host
  `LocomotiveTrainUsageViewModel` that `LocomotivesPage.Usage` already is. It owns the analyzed findings, the
  Z21-assignment and locomotive-usage findings, the three severity filters with their counts and summary, the
  coverage summary and the refresh command. It refreshes on construction, on the session's project change, on
  `ISolutionSession.ModelChanged`, when the pane opens and when the usage diagnostics change, expanding the pane
  for an edited usage result; disposal detaches the session and usage subscriptions and keeps the last findings.
- The host owns one `SystemStatusViewModel`, exposed by the shell as `SystemStatus` because the status bar binds
  speech health and REST status; `OverviewPage` receives it directly for the REST API, connected clients,
  synchronization rows and the solution-loaded row. Its required dependencies are the decorated EventBus, the
  session and the shared `SettingsPageViewModel`. It subscribes `PostStartupStatusEvent`, `RestApiStatusChangedEvent`
  and `MobaflowSyncDiagnosticsChangedEvent`, resets the speech health to Initializing when `SelectedSpeechProviderId`
  changes, evaluates `HasActiveProject` from the session and recomputes the solution-loaded status on the session's
  `CurrentSolutionPath` and `SelectedProject` changes. `MainWindowLifecycleService` forwards the health-check
  results to `SystemStatus.UpdateHealthStatus`.
- Startup progress (issue 428): the REST API row and the RuntimeHub host, solution sync, REST cache and hub
  broadcast rows have an `...IsPending` state that the Overview shows as a progress ring with words for what the
  row waits for. A row waits while the REST API starts (`RestApiStatusChangedEvent.IsStarting`, at most 30 s of
  progress before it reports a slow start) and while `RestApiStatusService` still sets up the synchronization
  (`MobaflowSyncDiagnostics.SyncStarting`). The host's `TimeProvider` supplies the waiting time of the REST API
  and RuntimeHub host rows. `RestApiStatusService` publishes the synchronization after its host connect attempt
  and re-checks after 1, 2, 5, 10, 10 and 10 s until the server lists the host and every successful solution and
  snapshot push, then every 30 s; a failed host connect is retried at the same pace. A solution
  upload that is still on its way keeps the re-checks going, within the same delays. A check that overlaps a
  running connect uses up no delay, and a host that just connected restarts the delays.
- The shell keeps the operating state: `RecomputeOperatingState` reads `SystemStatus.RestApiIsReachable`,
  `SpeechHealthStatus` and `IsPostStartupInitializationRunning`, one `SystemStatus.PropertyChanged` handler for
  the five REST, speech and post-startup names replaces the former partial hooks, and `OperatingStateEvaluator`
  remains the pure collaborator. The Diagnostics, HealthStatus, RestApiStatus, SyncDiagnostics and SolutionAutoSave
  shell partials and the shell's optional `IProjectDiagnosticsService` are removed; `PhotoAssignedEvent` routing
  lives in the PhotoAssignment partial. The shell disposes both host instances at shutdown after it confirmed
  shutdown; a cancelled shutdown keeps them subscribed.

**Layout persistence and final shell audit (RF-24 slice 6):**

- `LayoutPersistenceService` (`SharedUI/Desktop/Service/`) is the only path that persists the saved layout; pages still
  set their visual widths on the layout object before they save through it. It reads the shared
  `UiSettings` through `ISettingsService`, loads `LayoutColumnWidthsViewModel` on construction and reloads it
  on reset, applies a change under its existing key and persists it with one logged-failure path, offers an
  awaited save, resets the layouts while keeping the tab visibility and owns the Settings page section state
  (sort mode, expansion, usage, order).
- The locomotive, wagon, train, station, journey, workflow, monitor and track-plan page ViewModels persist their
  panel expansion through it. The page code-behinds keep the visual part: they restore the column widths on load
  (`*ColumnStarValue` stars, intentionally fixed pixels) and save them through the service on unload.
  `SettingsPageViewModel` keeps the layout reset command and its result text. Keys, defaults and the persisted
  format are unchanged.
- `SolutionPageViewModel` owns project creation and deletion (confirmation, backup) and the Solution page
  expansion; `SignalBoxPageViewModel` owns the Signal Box page expansion, the ordered editor changes (runtime
  project refresh, signal aspect through the gateway, save) and the projection of runtime signal-box state onto
  the selected plan. `MainWindowLifecycleService` receives both so they exist from start-up and disposes them,
  with the counter and monitor state, once the shell confirmed shutdown. `TrackPlanPage` binds `ISolutionSession` for its save status.
- The unused `GridColumnResizeBehavior` and its visual-tree search for the shell are removed; pages resize with
  the toolkit `GridSplitter`.
- The shell keeps solution new/open/save with the stop-trains confirmation, shutdown, the Z21 status and
  telemetry projection, the journey runtime projection, host command forwarding, the operating state and
  uploaded-photo routing. It no longer takes `ISettingsService` or the column widths.

**Main window lifecycle (RF-31 slice 5):**

- `MainWindowLifecycleService` (`MOBAflow/Service/`) is the host singleton for the work behind the main window.
  It is resolved with the window, so the counter, traffic monitor, Solution page and signal-box projection it
  receives as runtime observers exist from start-up. It starts REST API status polling after the deferred UI
  startup, pauses and resumes it on window activation, starts the speech health checks for
  `PostStartupInitializationService` and marshals their results through `IUiDispatcher` to the host
  `SystemStatusViewModel`. The composition root hands it the shell's shutdown workflow and the observers as a `ShellShutdownWorkflow`, so it
  does not depend on `MainWindowViewModel`.
- Shutdown has two steps the window orders: `ConfirmShutdownAsync` runs the shell workflow and releases the
  runtime observers through its callback (a cancelled shutdown keeps them subscribed, a failed workflow is
  logged and still closes); after the window detached its own events, `StopAsync` releases the observers again
  as a safety net and stops the REST API status service, the MOBApi process and the health checks, logging a
  failing step and running the next one.
- `MainWindow.xaml.cs` keeps window lifecycle and visuals: title bar and sizing, the navigation menu and frame,
  the page tag it reports to the shell, the Z21 status refresh command on activation, the requested theme, the
  track power icon opacity and its event subscriptions. The track power switch forwards its position to `ApplyTrackPowerSwitchCommand`; the shell
  ignores a position that already matches the runtime snapshot and otherwise executes `SetTrackPowerCommand`.

**Settings presentation (RF-24 slice 1 & #136):**

- The host owns one `SettingsPageViewModel`, shared by SettingsPage and the shell's theme and
  speech selectors. Its required dependencies are `UiSettings`, `ISettingsService`, `LayoutPersistenceService`,
  `IUiDispatcher`, logging, `IFeatureTogglePageProvider`, and `ISpeechOutput`, plus optional `IEnumerable<ISpeechProvider>`
  and `ISpeechCredentialStore` for capability discovery, local fallback selection, Windows Credential Manager Azure
  API key storage, audio cache controls, and weak diagnostic notifications. The speech test speaks through `ISpeechOutput`
  and shows its failure reason. It never depends on `MainWindowViewModel`.
- The ViewModel owns settings persistence, feature items, Piper choices and reset commands; the section
  state moved to `LayoutPersistenceService` in slice 6. SettingsPage keeps file pickers and visual ordering/reset feedback.
- `InPortCounterViewModel` reacts to actual valid feedback-count changes since slice 5a, and
  `SystemStatusViewModel` resets the speech health on a provider selection since slice 5b; the shell disposes
  both at shutdown. The architecture guard rejects shell dependencies in the extracted SettingsPage.

**One runtime per project (MOBAflow):**

- `ProjectRuntimeHost` (`Backend/Service/ProjectRuntimes/`) holds one runtime per
  project of the loaded solution; all run at the same time. `ProjectRuntimeFactory`
  builds each runtime graph (runtime service, journey and workflow execution,
  feedback counters with a per-project file, interlocking, whistle automation) on
  the connection of the project's Z21. Stateless workflow handlers, stores and
  audio are shared.
- `Z21ConnectionRegistry` owns one connection per Z21 address for the app lifetime.
  A runtime created again for the same Z21 (reloading the solution) takes over the
  open connection. When two projects use the same Z21, the earlier project in the
  solution connects; the later runtime gets a detached connection, reports the
  conflict and never connects (`Z21AssignmentDiagnostics` shows it in the project
  diagnostics). MOBAflow never searches the network for a Z21 on its own
  (`ProjectZ21EndpointSource`). MOBAsmart uses the same endpoint source with the
  project selected on the phone; switching projects changes its local Z21 connection.
- Each connection has its own `ForwardingEventBus`. Runtime handlers run on the
  publishing thread without waiting for the UI dispatcher. Only application
  delivery is dispatched to the UI thread and checks the current selection there;
  only the selected project's bus publishes to the application bus,
  so UI subscribers keep their contract and show the selected project.
  `SelectedProjectRuntime` and `SelectedProjectInterlocking` give pages and host
  services the selected project's runtime and interlocking; project updates are
  routed by project id.
- `SolutionSession` creates and discards the runtimes through `IProjectRuntimeHost`
  on solution load and new, project add and remove, and recreates a runtime when
  its project's Z21 changes. Selecting a project only selects its runtime; it never
  activates or restarts one.
- Safe switch: before the host discards a connected runtime while MOBAflow keeps
  running (solution switch, project removal, a changed Z21 assignment), the runtime
  sets every known locomotive (commanded, seen on its Z21 or listed in its project) to
  speed 0. The shell asks first ("Stop all trains?") before a new or opened solution
  when an affected runtime is connected; cancelling keeps everything running. A
  project deletion always asks "Delete Project"; when the project's runtime is
  connected, that question also says that its locomotives are set to speed 0 first.
- App close keeps trains running: `MainWindowViewModel.PrepareForShutdownAsync` shows
  no stop-trains dialog and calls `IProjectRuntimeHost.ReleaseAsync`, which disposes
  the runtimes and closes their Z21 connections (LAN_LOGOFF) without a stop command.
  Disposing `ProjectRuntimeHost` sends no stop either, and the unhandled-exception
  handler only logs, so a crash leaves the trains running as well. Control through
  MOBAflow, its REST/SignalR host and MOBAsmart ends with the process.
- Manual disconnect also stops known locomotives before logging off. Stop commands use
  DCC addresses 1–9999 and continue after individual send failures. Failed manual stops
  keep the connection available for retry; a cancelled stop still disposes its runtime.
- Remote control per project: every runtime snapshot names its project
  (`MobaRuntimeSnapshot.ProjectId`). MOBAflow pushes the snapshots of all project
  runtimes; MOBApi caches one snapshot per project. A MOBAsmart remote registers for
  one project and receives only that project's snapshots, and every remote command
  names its project. MOBApi rejects commands for a project the synchronized solution
  does not contain; MOBAflow's `ProjectRuntimeCommandRouter` runs a command in that
  project's runtime only.
- Covered by `Test/Backend/ProjectRuntimeHostTests.cs`,
  `Test/SharedUI/MainWindowViewModelShutdownTests.cs` and the project routing tests in
  `Test/MOBApi/` and `Test/MOBAflow/ProjectRuntimeCommandRouterTests.cs`.

**Editor vs runtime state (done):**

- The runtime reads master data from a **snapshot** of the editor `Project`
  (`CloneForRuntime`, JSON round-trip via `JsonOptions.Compact`), because it reads
  journeys, stations and workflows on background threads while the editor changes
  them on the UI thread. Runtime mutations never touch the editor model.
- `ActivateProjectAsync` and `UpdateProjectAsync` take that copy on the caller's thread before they
  wait for the activation lock; callers pass the editor project from the UI thread.
- The solution session refreshes the snapshot after every saved change through
  `IConnectionRuntime.UpdateProjectAsync`, without re-activation: journey progress
  (`JourneySessionState`, kept by stop id), running workflows and signal aspects are
  kept; a running workflow finishes with the snapshot it started with. Adding or
  removing journeys, stations or trains no longer restarts the project; only
  creating the project's runtime activates it. The interlocking definition still
  changes only on activation.
- Entity Ids are preserved by the round-trip, so snapshots and journey reset keep
  resolving against the Ids the editor exposes.
- Covered by `Test/Backend/MobaRuntimeServiceProjectIsolationTests.cs` and
  `Test/Backend/MobaRuntimeEventPlanTests.cs`.

### Workflow execution boundary

A workflow is a reusable ordered list of actions. An event triggers it and supplies its execution context:

```mermaid
classDiagram
    Project "1" --> "*" Workflow : library
    Journey "1" *-- "1" JourneyEventPlan
    JourneyEventPlan "1" *-- "*" JourneyEvent : event assignments
    JourneyEvent "*" --> "0..1" Workflow : WorkflowId
    Workflow "1" *-- "*" WorkflowAction : ordered Actions
    WorkflowAction --> ActionType
    WorkflowAction --> ActionExecutionContext : uses during execution
    ActionExecutionContext --> IEvent : SourceEvent
    ActionExecutionContext --> Journey : CurrentJourney
    ActionExecutionContext --> Station : CurrentStation
    ActionExecutionContext --> Platform : CurrentPlatform
```

`Workflow`, `WorkflowAction`, `JourneyEventPlan`, `JourneyEvent`, `Journey`, `Station` and `Platform`
are persisted Domain classes. `ActionExecutionContext` is an existing Backend runtime
class; `IEvent` belongs to Common. Event assignments own the workflow reference;
a workflow does not own its triggers and can be reused by multiple assignments.

- JourneyManager captures the event, correlation and journey; it resolves the current
  stop when the queued execution starts, after the previous execution finishes.
  `WorkflowExecutionCoordinator` preserves FIFO execution per journey.
- `WorkflowValidator` checks identifiers, a nonempty action list, typed payloads
  and nonnegative delays. Invalid drafts elsewhere in the library do not block a valid run.
- `WorkflowService` awaits each action in list order and its optional `DelayAfterMs`.
  The first failure or cancellation stops the sequence. Number is a display ordinal.
- Each invocation gets its own `ActionExecutionContext` container. Service dependencies
  and the active journey session remain shared intentionally. A stop change updates
  the invocation context so subsequent actions see the new stop.
- `SourceEvent` accepts any `IEvent`; current Event Manager assignments are feedback
  occurrences. This change does not introduce a catalogue or subscription UI for other events.
- Dry run plans effects in the same order without calling live handlers or waiting.
- Lifecycle/trace contracts remain compatible: `StepId` now identifies an action.
  The trace store retains at most 100 executions and 10,000 entries by default.
- WorkflowsPage edits the reusable action library; EventManagerPage assigns workflows.
  Both share `WorkflowLibraryViewModel` and authoritative project wrappers.
- Graph conditions, parallel/nested steps, retries and explicit termination are removed.
  Earlier graph definitions retain metadata but load with no actions; validation prevents
  execution until the operator recreates them. No automatic graph flattening is performed.

See [issue #132](https://github.com/ahuelsmann/MOBAflow/issues/132) and the
[specification](../../specs/002-workflow-action-sequences/spec.md).

### Automation Testbench isolation boundary

`Backend/Service/AutomationTestbench/` owns isolated virtual-time scenario execution
outside the live runtime host:

- **Shared composition, zero live I/O**: `IsolatedAutomationRuntimeFactory` reuses
  `ProjectRuntimeComposition` (extracted from `ProjectRuntimeFactory`), shared
  `WorkflowEffectPlanner` validation, `WorkflowService`, `JourneyManager`, and
  `LocomotiveWhistleAutomationService`, paired with `DeterministicAutomationWorkScheduler`
  (`IAutomationWorkScheduler`), `VirtualAutomationClock`, `AutomationProjectCapture`
  (scenario-free deep project clone), `InMemoryJourneyCheckpointStore`,
  `InPortCounterService(store: null)`, `SyntheticFeedbackSource`,
  `RecordingWorkflowEffectAdapter`, and `RecordingLocomotiveFunctionCommandGateway`.
  It never registers with `ProjectRuntimeHost`, opens Z21 sockets, reads/writes
  files, launches processes, plays audio/speech, or sends display frames.
- **Runner, trace, and comparison**: `AutomationTestbenchService` owns run lifecycle
  (`Idle`, `Validating`, `Running`, `Paused`, `Cancelling`, terminal states), joined
  cancellation/drain, `AutomationPlaybackPacer`, complete bounded-error
  `AutomationTrace` recording, and pure expected-vs-actual matching in
  `AutomationScenarioComparer`.
- **UI and guarded context transitions**: `AutomationScenarioEditingService`
  (`SharedUI/Service/`) persists scenario definitions through `ISolutionSession.History`
  while `AutomationTestbenchViewModel` keeps run state off solution change tracking
  and dispatches runner notifications via `IUiDispatcher` outside
  `UiThreadEventBusDecorator`. `IAutomationTestbenchRunGuard` /
  `AutomationTestbenchRunGuard` drains and reserves the active runner before
  `NavigationService`, `SolutionSession`, `MainWindowViewModel`, or `SolutionPage`
  commits context transitions.

See [issue #35](https://github.com/ahuelsmann/MOBAflow/issues/35), the
[specification](../../specs/010-automation-testbench/spec.md), and the
[quickstart](../../specs/010-automation-testbench/quickstart.md).

**Planned refactoring (`MainWindowViewModel` decomposition):**

- `MainWindowViewModel` is reduced to navigation, shell status and command forwarding: the page,
  counter, traffic, diagnostics and system-status ViewModels above are extracted (slices 1 to 5b of
  RF-24), and slice 6 added the one layout persistence boundary and the final shell audit.
- Every extraction updates compile-time `x:Bind` bindings in WinUI XAML, so it is verified with the
  platform UI build (not part of the cross-platform subset).

---

#### Threading and the UI-thread boundary

Z21, file I/O, timers and post-startup work can run on background threads.
The undecorated EventBus invokes subscribers synchronously on the publishing
thread. Updating WinUI-bound state from that thread can cause UI-thread violations.

Both UI hosts register `AddEventBusWithUiDispatch()` together with the backend services. The registered
`IEventBus` is the [RecordingEventBusDecorator](../../Backend/Service/Recording/RecordingEventBusDecorator.cs)
around the UI decorator and requires the recording session and mapper registry. The
[UiThreadEventBusDecorator](../../SharedUI/Service/UiThreadEventBusDecorator.cs)
forwards publication through `IUiDispatcher.InvokeOnUiLowPriority`: publication
on the UI thread invokes handlers immediately; background publication queues
them and returns. Handlers using this decorated bus update UI state directly
and must not dispatch again.

Callbacks outside the decorated bus are separate threading boundaries. Inspect
their actual execution context before changing UI-bound state; use the existing
dispatcher adapter or platform bridge where needed. Examples include raw Z21
callbacks, timers, file-load completions and health-status callbacks in
`MOBAflow/Service/MainWindowLifecycleService.cs`. Do not assume every asynchronous continuation
is a background callback, or introduce platform UI types into shared logic.

---

### 4. **Platform-Specific Layers** (`MOBAflow/`, `MOBAsmart/`, `MOBApi/`)

**Purpose:** UI rendering, platform-specific features, page and API definitions.

**MOBAflow (Windows Desktop, WinUI 3):**

```text
MOBAflow/
├── View/               # XAML Pages (MainWindow, JourneyPage, etc.)
├── ViewModel/          # WinUI-specific ViewModels
├── Service/            # WinUI Services (NavigationService, etc.)
├── Converter/          # XAML Value Converters
└── Resources/          # Styles, Brushes, Templates
```

**MOBAsmart (Android, .NET MAUI):**

```text
MOBAsmart/
├── View/               # XAML Pages (MainPage, etc.)
├── Resources/          # Styles, Colors, Fonts
├── Platforms/          # Platform-specific code (Permissions, etc.)
└── Service/            # MAUI Services
```

**MOBApi (REST API, ASP.NET Core):**

```text
MOBApi/
├── Controllers/        # REST API Controllers
├── Hubs/               # SignalR Hubs
├── ModelBinding/       # Parameter-scoped HTTP header binding
└── Service/            # API Services
```

---

## 🔄 Data Flow

### Z21 Feedback Flow

```mermaid
flowchart TD
    Z21["Z21 UDP feedback, port 21105"] --> Pipeline["IZ21 / Z21EventPipeline"]
    Pipeline --> Sources["IFeedbackSource / FeedbackSourceComposer"]
    Other["RFID / Camera / Custom IFeedbackSource"] --> Sources
    Sources -->|"FeedbackRawObservation"| Counters["InPortCounterService (UTC + Counts)"]
    Counters -->|"FeedbackCountedObservation"| Journeys["JourneyManager"]
    Counters -->|"FeedbackReceivedEvent / FeedbackStateChangedEvent"| Bus["Project-scoped EventBus"]
    Counters -->|"FeedbackSources + InPortCounters"| Snapshot["MobaRuntimeService Snapshot / RuntimeSnapshotChangedEvent"]
    Snapshot --> Bus
    Bus --> Host["ProjectRuntimeHost: all-project snapshots"]
    Bus -->|"selected project only"| UI["Application EventBus / UiThreadEventBusDecorator"]
    UI --> Projection["ViewModel snapshot projection"]
    Projection --> Views["Journey, counter, and status bindings"]
```

When a project leaves `Project.FeedbackSources` empty, `FeedbackSourceComposer` synthesizes a 1:1
`Z21OccupancyFeedbackSource` over `1..AppSettings.Counter.CountOfFeedbackPoints` bound to that project's `IZ21`
connection lease (forwarding decoded `FeedbackResult.InPort` values dynamically — any `1..160` R-BUS cap lives
strictly in the Z21 R-BUS adapter, while `Feedback.Base` and `InPortCounterService` keep `uint InPort` open
for larger address spaces such as CAN-BUS, LocoNet, and BiDiB). When explicit sources are configured,
`InPortCounterService` reconciles active instances in place by `(SourceInstanceId, ConfigFingerprint)`, stamps
`ObservedAtUtc` via `TimeProvider.GetUtcNow()`, enforces timer filtering and saturation, emits
`FeedbackCountedObservation` and unified `EventBus` events, and projects `FeedbackSourceStatusSnapshot` health
into `MobaRuntimeSnapshot.FeedbackSources`.

`MobaRuntimeService` updates `IRuntimeSnapshotProvider.Current` and publishes
`RuntimeSnapshotChangedEvent`; `IMobaRuntime` has no `SnapshotChanged` event.
[`ProjectRuntimeHost`](../../Backend/Service/ProjectRuntimes/ProjectRuntimeHost.cs)
subscribes to every project's bus and exposes all-project snapshot updates through
`IProjectRuntimeSnapshots`. Only the selected project's bus forwards feedback to
the application bus. Selecting another project publishes its current snapshot
through `SelectedProjectRuntime`. The UI decorator dispatches EventBus subscribers
to the UI thread; ViewModels apply snapshots without a second dispatch.
MOBAsmart instead reads its local runtime and combines local, remote and cached
state through the mobile components below.

The pipeline holds at most 1,024 events. Its failure paths are logged and counted on the meter
`Moba.Backend` ([`BackendTelemetry`](../../Backend/Service/BackendTelemetry.cs)):

- `moba.z21.events.rejected`: events rejected while the pipeline is full or stopped, tagged `event_type`;
- `moba.z21.events.dispatch_failed`: events whose publication failed, tagged `event_type`;
- `moba.z21.pipeline.shutdown_timeouts`: drains that exceeded their timeout during shutdown;
- `moba.runtime.fail_safe_triggered`: fail-safe states after an unexpected loss of the Z21 connection.

Watch them live with `dotnet-counters monitor --name MOBAflow --counters Moba.Backend`.

### Command Execution Flow

```mermaid
flowchart TD
    Input["User input / RelayCommand"] --> Recording["RecordingRuntimeCommandGateway"]
    Recording --> Desktop["Windows: selected-project gateway"]
    Desktop --> Runtime["Target project runtime roles"]
    Recording --> Mobile["Android: MobileRuntimeCoordinator"]
    Mobile -->|"local command route"| Local["Local runtime roles"]
    Mobile -->|"remote session route"| Remote["MOBApi queue / desktop command dispatch"]
    Remote --> Runtime
    Runtime --> Services["Z21 / journey / workflow services"]
    Local --> Services
```

Every operator command enters through `IRuntimeCommandGateway`. The host owns
recording and routing; ViewModels do not call `IMobaRuntime` directly. Hardware
commands use the target runtime's Z21 connection. On Android, locomotive commands
prefer the connected local Z21 and fall back to an active remote session; signal
aspects prefer the active remote session. Track power, counters and raw turnout
commands stay local. Workflow execution separately
passes the mandatory `WorkflowValidator` gate before effect planning (dry run) or
live action execution; ordinary connection and locomotive commands do not pass
through that workflow pipeline. Resulting runtime snapshots refresh the UI.

### Train control

[`TrainControlViewModel`](../../SharedUI/TrainControl/TrainControlViewModel.cs) binds the MOBAflow Train
Control page and the MOBAsmart Engines/Control tabs. It coordinates platform-neutral collaborators in
[`SharedUI/TrainControl`](../../SharedUI/TrainControl), which take `TimeProvider` where timing matters:

| Component | Responsibility |
| --- | --- |
| [`LocomotiveRoster`](../../SharedUI/TrainControl/LocomotiveRoster.cs) | Locomotive list source (live fleet, runtime fleet, project), in-place fleet merge, paused updates and selection restore. |
| [`SpeedController`](../../SharedUI/TrainControl/SpeedController.cs) | 75 ms drive debounce, speed ramp and the grace period in which a local drive command wins over snapshots. |
| [`FunctionPanel`](../../SharedUI/TrainControl/FunctionPanel.cs) | Function bits per address, local function grace period, snapshot merge and all-functions-off. |
| [`BrakeAndDoorState`](../../SharedUI/TrainControl/BrakeAndDoorState.cs) | Parking brake and door release rules and the timed door transition. |
| [`JourneyStationProjection`](../../SharedUI/TrainControl/JourneyStationProjection.cs) | Previous, current and next stop of the selected journey. |
| [`TelemetryProjection`](../../SharedUI/TrainControl/TelemetryProjection.cs) | Command station readings and peaks. |
| [`TrainControlSettingsStore`](../../SharedUI/TrainControl/TrainControlSettingsStore.cs) | Ramp, speed steps, series/Vmax and the per-host (WinUI/MAUI) selected locomotive. |

The ViewModel keeps the bound properties, commands and the UI-thread continuations of ramps and the
door transition; host differences stay explicit through `TrainControlViewModelOptions` and the required
[`IRuntimeRoutingState`](../../SharedUI/Interface/IRuntimeRoutingState.cs): MOBAsmart registers its
`MobileRuntimeCoordinator` for the hybrid local/remote routing, MOBAflow registers `NullRuntimeRoutingState`.

### MOBAsmart session and projection

These platform-neutral components live in [`SharedUI/Mobile`](../../SharedUI/Mobile)
and are registered as singletons by `AddMobaMobileServices` in
[`MobileServiceCollectionExtensions`](../../SharedUI/Mobile/MobileServiceCollectionExtensions.cs), the
platform-neutral part of the MOBAsmart composition. The Android app
([`MobaMauiServiceCollectionExtensions`](../../MOBAsmart/Extensions/MobaMauiServiceCollectionExtensions.cs)) adds only
its platform implementations and pages, so the portable test target resolves every shared registration:

| Component | Responsibility and owned state |
| --- | --- |
| [`MobaflowEndpointLocator`](../../SharedUI/Mobile/MobaflowEndpointLocator.cs) | Finds MOBApi on the LAN, anchored on the subnet of the selected project's Z21: startup retries, periodic rediscovery cadence and health-check delays. Remembers found and reachable addresses in the settings. |
| [`MobaflowHubSession`](../../SharedUI/Mobile/MobaflowHubSession.cs) | REST health checks, client registration cadence and SignalR connect retries/forced reconnect. Returns connection outcomes; the caller applies UI state. A failed REST check alone does not close an already connected hub. |
| [`MobileRuntimeProjection`](../../SharedUI/Mobile/MobileRuntimeProjection.cs) | Holds the latest remote fleet and signal-box snapshots, including restored cache data. Filters to the selected project and chooses/merges live remote, synchronized project, cached and local runtime data. Persists remote snapshots through `IMobileSolutionStore`; restored fleet data starts as stale. |
| [`MobileSolutionSynchronizer`](../../SharedUI/Mobile/MobileSolutionSynchronizer.cs) | Serializes initial catalog imports, tracks whether the current session's catalog was applied, and delegates push, periodic and on-demand solution refresh to `ISolutionRemoteLoader`. On-demand refresh can load the phone's cache first. |
| [`MobilePhotoUploader`](../../SharedUI/Mobile/MobilePhotoUploader.cs) | Takes a photo, uploads it to the known or discovered MOBApi endpoint and returns the result with its status text. |
| [`MobileAppLifecycle`](../../SharedUI/Mobile/MobileAppLifecycle.cs) | Android foreground-service keep-alive (syncs run in order), network-change debounce and the stopping state. Created and disposed by `MauiViewModel`. |
| [`MauiViewModel`](../../SharedUI/Mobile/MauiViewModel.cs) | Coordinates these services, owns EventBus/hub subscriptions, health-check loop and lifetime cancellation, and applies results to tabs and bound state on the UI thread. |

[`MobileSolutionStore`](../../SharedUI/Mobile/MobileSolutionStore.cs) owns mobile cache persistence;
[`MobileSolutionContext`](../../SharedUI/Mobile/MobileSolutionContext.cs) owns the phone's loaded
solution and project selection. MAUI registers it as `IProjectContext`; `SolutionRemoteLoader`
applies synchronized or cached solutions to it, and the mobile project picker updates its selection.
The desktop's `SolutionSession` is a separate owner. Projection data does not become a second editable
solution or runtime. After the initial catalog is shown, periodic refresh takes
over; session loss or a connection-toggle change resets the import flag. App
shutdown cancels ongoing work and releases the ViewModel's subscriptions;
`RuntimeHubRemoteClient` owns the underlying SignalR transport lifecycle.

---

## 📦 Dependency Injection Container

The DI container (`Microsoft.Extensions.DependencyInjection`) is the
heart of the architecture:

### Registration Structure

Selected registrations from
[MobaWinUiServiceCollectionExtensions](../../MOBAflow/Extensions/MobaWinUiServiceCollectionExtensions.cs);
its host composition also supplies the required factories and platform services:

```csharp
// Per-project runtime ownership and selected-project adapters
services.AddSingleton<IProjectRuntimeHost>(sp => sp.GetRequiredService<ProjectRuntimeHost>());
services.AddSingleton<IProjectRuntimeSnapshots>(sp => sp.GetRequiredService<ProjectRuntimeHost>());
services.AddSingleton<IMobaRuntime, SelectedProjectRuntime>();
services.AddSingleton<IInterlockingRuntime, SelectedProjectInterlocking>();

// One solution session shared by all presentation contracts
services.AddSingleton<ISolutionSession>(sp => sp.GetRequiredService<SolutionSession>());
services.AddSingleton<IProjectContext>(sp => sp.GetRequiredService<SolutionSession>());
services.AddSingleton<IJourneySelectionContext>(sp => sp.GetRequiredService<SolutionSession>());

// Operator commands use the host-owned recording gateway
services.AddSingleton<IRuntimeCommandGateway>(sp =>
    sp.GetRequiredService<RecordingRuntimeCommandGateway>());
```

Desktop pages are registered in
[`NavigationRegistration`](../../MOBAflow/Service/NavigationRegistration.cs).
External DLL discovery and plugin loading are not implemented.
`PostStartupInitializationService.InitializePluginsAsync` currently publishes
status messages only; it does not load or initialize external plugins.

### Resolution Example

The [MainWindowViewModel constructor](../../SharedUI/Desktop/ViewModel/MainWindowViewModel.cs)
receives `SettingsPageViewModel`, `TrainsPageViewModel`, `StationsPageViewModel`, `JourneysPageViewModel`,
`ProjectDiagnosticsViewModel`, `SystemStatusViewModel`, `ISolutionSession`, `IRuntimeSnapshotProvider`,
`IConnectionRuntime` and `IRuntimeCommandGateway`, together with its other shell and platform services;
`ITrafficMonitor` goes to `MonitorPageViewModel`. Neither receives the mutable `Solution` or a complete
`IMobaRuntime`. The runtime roles resolve to selected-project adapters on Windows;
MOBAsmart composes one local runtime and its local/remote command coordinator.

---

## 🛡️ Error Handling & Robustness

### Event bus (`IEventBus`)

- Handlers run sequentially per publish; one failing handler does **not** cancel
  the others.
- Failures are logged at **error** level; when a debugger is attached, an extra
  `Debug.WriteLine` aids local diagnosis (see `Common/Events/IEventBus.cs`).

### Recorder isolation boundary

- Live capture occurs in `RecordingEventBusDecorator` before UI dispatch and persists only explicitly mapped payloads.
- Explicit WinUI, MOBAsmart, RuntimeHub, and REST-fallback commands pass through `IRuntimeCommandGateway`; `RecordingRuntimeCommandGateway` records sanitized correlated request/outcome entries around the concrete local or mobile gateway.
- Command failures retain only the bounded outcome `failed` or `cancelled`; exception messages, stack traces, paths, endpoints, credentials, and raw payloads never cross the recording boundary.
- Locomotive information queries record display-only requests and outcomes. All-functions-off records one operator request even when the mobile coordinator sends 32 individual function commands.
- Replay never publishes recorded events to the root EventBus and never calls `IMobaRuntime` or `IZ21`.
- `RecordingReplayService` schedules journal entries against a freshly constructed, in-memory `IsolatedReplayRuntime`.
- The isolated runtime factory does not receive the production service provider or any external-effect adapter.
- A separate read-only safety gate blocks play, step, and seek while the production runtime reports an active Z21 connection and rechecks before each application.
- Pause cancels the current scheduled wait; seek and reset rebuild isolated state from position zero without changing production state.

### Graceful Degradation

```text
If Z21 Connection Fails:
  • App still starts
  • UI shows "Disconnected" status
  • Commands are disabled
  • No actions can execute
```

### Logging Strategy

```text
Critical: App won't start
  └─ DI setup failure
  └─ Configuration corruption

Error: Feature won't work
  └─ Z21 connection lost

Warning: Unexpected but recoverable
  └─ Missing configuration value

Info: Normal operations
  └─ Z21 connected
  └─ Command executed

Debug: Diagnostic info
  └─ Property changed
  └─ Event fired
  └─ Service method called
```

---

## 🔗 Layer Communication

### How Layers Interact

```text
User Input (UI Layer)
  ↓
ViewModel Command (Presentation Layer)
  ↓
Service Method (Backend Layer)
  ↓
Domain Model Logic (Domain Layer)
  ↓
External Integration (Z21 UDP)
  ↓
Result back up the stack
  ↓
Observable Property Update
  ↓
UI Re-renders
```

### Runtime command path

Every operator command from a ViewModel (track power, fail-safe acknowledgement,
locomotive drive and functions, signals, turnouts, counters, journey reset) goes
through one port, `IRuntimeCommandGateway`:

```text
ViewModel ──► IRuntimeCommandGateway
                 MOBAflow:  RecordingRuntimeCommandGateway ─► LocalRuntimeCommandGateway ─► runtime
                 MOBAsmart: RecordingRuntimeCommandGateway ─► MobileRuntimeCoordinator ─► local Z21 or MOBAflow
```

- The hosts create and register the gateway; ViewModels receive it in their
  constructor and never create one.
- ViewModels read state through `IRuntimeSnapshotProvider`, run lifecycle and
  connection steps (start, activate project, connect, disconnect) through
  `IConnectionRuntime`, and use `ITrafficMonitor` for diagnostics. The command
  roles `ILocomotiveRuntime` and `ILayoutControlRuntime` and the complete
  `IMobaRuntime` are reserved for hosts, gateways and runtime services.
- The signal-box editor sends signal id and aspect. Because the runtime
  executes a copy of the project, a persisted signal-box change first refreshes
  the runtime's project snapshot (`IConnectionRuntime.UpdateProjectAsync`);
  journeys and workflows keep running. Editor changes run in call order, so an
  aspect never overtakes a configuration update.
- `Test/Architecture/RuntimeCommandPathArchitectureTests.cs` fails when a
  ViewModel uses a command role or creates a gateway.
- Fail-safe acknowledgement and all functions off record requests that can be
  applied to isolated replay state, plus display-only outcomes. Locomotive info
  requests and outcomes are display-only. MOBAsmart injects the recording gateway
  for throttle and signal commands; the coordinator selects their local or remote route.

### Notification mechanisms

Each kind of change has one owner mechanism:

| Change | Mechanism | Example |
| --- | --- | --- |
| Runtime events (something happened: feedback, connection, track power) | `IEventBus` events in `Common/Events` and `Backend/Events` | `FeedbackReceivedEvent` |
| Runtime state (what is true now) | Immutable snapshots read from `IRuntimeSnapshotProvider.Current`; changes are announced on the EventBus | `MobaRuntimeSnapshot`, `RuntimeSnapshotChangedEvent` |
| Component events (inside one service or control and its direct owner) | Plain C# `event` | `InPortCounterService.SnapshotChanged` |
| UI binding | `INotifyPropertyChanged` through CommunityToolkit observable properties | ViewModel properties |

New code uses the mechanism of the row its change belongs to. A C# event stays
between a component and its direct owner, for example `InPortCounterService`
and `MobaRuntimeService`.

---

## 📊 Technology Decisions

- **UI:** WinUI 3 (MOBAflow), .NET MAUI (MOBAsmart)
  - **Why:** Native look & feel, platform-specific features
- **API:** ASP.NET Core REST + SignalR (MOBApi)
  - **Why:** Lightweight REST + real-time hub
- **MVVM:** CommunityToolkit.Mvvm
  - **Why:** Source generators, zero-reflection overhead
- **DI:** Microsoft.Extensions.DependencyInjection
  - **Why:** Standard .NET DI, no external dependencies
- **Logging:** Serilog
  - **Why:** Structured, extensible, file + in-memory sinks
- **Z21 Protocol:** UDP (direct)
  - **Why:** Low latency, no external dependencies
- **Testing:** NUnit
  - **Why:** Simple, focused unit tests

---

## MOBAsmart / MOBAflow runtime sync

MOBAsmart and MOBAflow coordinate through MOBApi (solution catalog, RuntimeHub snapshots,
remote commands). Z21 LAN broadcasts do not replace this layer because they carry DCC-level
state only. See [Z21-MOBAFLOW-SYNC.md](Z21-MOBAFLOW-SYNC.md) for the full decision record,
slim snapshot profile, and observability endpoints.

---

## Architecture Decision Records

- [ADR-0001: Modularization and Swappable Component Boundaries](adr/ADR-0001-modularization-and-component-boundaries.md) — four-tier modularization decision record (`*.Base` contract projects vs neutral role interfaces vs internal seams), explicit DI and `Null*` registration rules, exclusion of dynamic assembly plugins, candidate evaluation, and roadmap for [#141](https://github.com/ahuelsmann/MOBAflow/issues/141), [#142](https://github.com/ahuelsmann/MOBAflow/issues/142), [#140](https://github.com/ahuelsmann/MOBAflow/issues/140), [#136](https://github.com/ahuelsmann/MOBAflow/issues/136), and [#137](https://github.com/ahuelsmann/MOBAflow/issues/137).
- [Z21 Broadcast vs. MOBAflow Sync](Z21-MOBAFLOW-SYNC.md) — decision record keeping `MOBApi` solution/snapshot/command sync alongside direct Z21 UDP broadcasts.

---

## 🚀 Future Extensibility

The architecture supports:

- ✅ **New UI Platforms** - Just implement UI layer above SharedUI
- ✅ **New Services** - Add to Backend, register in DI
- ✅ **Protocol Upgrades** - Encapsulated in IZ21
- ✅ **Configuration Expansion** - AppSettings extensible
- ✅ **Domain Evolution** - Models can change independently

---

**Last Updated:** 2026-10-13 (runtime flows and mobile responsibilities checked against current source)
