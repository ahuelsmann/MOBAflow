# Quickstart and Validation: Automation Testbench

**Source Issue**: #35
**Status**: Phase 2 (`T005–T015`), Phase 3 (`T016–T027`, US1), Phase 4 (`T028–T037`, US2), Phase 5 (`T038–T046`, US3), Phase 6 US4 (`T047–T061`), and Final Phase local validation, CI regression fixes, and documentation (`T062`, `T063`, `T065–T067`, `T069`) completed (67 of 70 tasks). Manual app-launch visual/Narrator inspection (`T064`), post-push GitHub CI/Sonar confirmation (`T068`), and retiring `plans/issue-35-automation-testbench.md` after manual acceptance (`T070`) remain open; issue `#35` remains open.

## Final Phase evidence (`T062`, `T063`, `T065–T067`, `T069` — CI fixes, full suites & docs)

Resolved two CI regressions on `github/main` plus one Windows navigation-toggle test gap, updated operator/architecture/changelog documentation, and verified full portable and Windows suites:

1. **Neutral SharedUI isolation (`SolutionArchitectureTests.HostProjects_DoNotUseTheOtherHostsSharedUiTypes`)**: removed the `Moba.SharedUI.Desktop` (`SolutionHistoryEdits`) dependency from `SharedUI/Service/AutomationScenarioEditingService.cs` by recording scenario add/delete collection edits directly via `ISolutionSession.History` scopes (`RecordScenarioListEdit`).
2. **Windows `CA1508` analyzer gate (`MOBAflow/View/MainWindow.xaml.cs`)**: replaced `peer?.RaiseNotificationEvent(...)` in `OnHistoryAnnouncementRaised` with `TryGetAutomationPeer(MainNavigation)` preserving runtime null-safety for unloaded peers without baseline suppression (`0` `CA1508` diagnostics in `MainWindow.xaml.cs`).
3. **Always-available navigation test alignment (`Test/MOBAflow/RestApiStatusServiceTests.cs`)**: included `"automationtestbench"` in `alwaysAvailablePageTags` matching `NavigationRegistration.cs` (`FeatureToggleKey: null`).
4. **Documentation & API review (`T065`, `T066`)**: documented **Automation Testbench** operator controls/isolation in `docs/wiki/MOBAFLOW-USER-GUIDE.md`, isolated runtime ownership and `IAutomationTestbenchRunGuard` boundaries in `docs/developer/ARCHITECTURE.md`, added the `#35` `[Unreleased]` entry in `CHANGELOG.md`, and verified public XML documentation on `AutomationTestbenchService` and `AutomationTestbenchViewModel`.

Local verification on branch `feat/35-final-polish-and-ci` (from `github/main` `48c9d4087`):

- Full portable Release `net10.0` test suite (`dotnet test Test/Test.csproj -c Release -f net10.0 -m:1 -p:UseSharedCompilation=false`): **4,179 passed, 0 failed, 0 skipped** (`SustainedRefresh_MeetsAcceptanceThresholds` explicit-skipped by category; includes `SolutionArchitectureTests`, `SolutionHistoryCoverageTests`, `AutomationScenarioEditingTests`).
- Named consumer build (`dotnet build MOBApi/MOBApi.csproj -c Release -m:1 -p:UseSharedCompilation=false`): **0 warnings, 0 errors**.
- Full Windows Release `net10.0-windows10.0.22621.0` test suite (`dotnet test Test/Test.csproj -c Release -f net10.0-windows10.0.22621.0 -p:IncludeMobaSmartTests=false -m:1 -p:UseSharedCompilation=false`): **4,232 passed, 0 failed, 0 skipped** (`SustainedRefresh_MeetsAcceptanceThresholds` explicit-skipped by category).
- `MOBAflow/MOBAflow.csproj` `FastDebug` compile (`-p:Platform=x64 -p:BuildMOBApiDependency=false -p:CopyMOBApiToOutput=false`): **0 warnings, 0 errors**.
- `MOBAflow/MOBAflow.csproj` Release `x64` host build (`dotnet build MOBAflow/MOBAflow.csproj -c Release -p:Platform=x64 -m:1 -p:UseSharedCompilation=false`): **0 warnings, 0 errors**.
- Portable Release `net10.0` analyzer rebuild (`Test/Test.csproj -m:1 -t:Rebuild -p:MobaAnalyzerGate=true -p:UseSharedCompilation=false`): **0 errors**, `Test-AnalyzerBaseline.ps1` matches **3,119 diagnostics in 1,130 groups** (exit 0).
- Windows Release `net10.0-windows10.0.22621.0` analyzer rebuild (`Test/Test.csproj -m:1 -t:Rebuild -p:MobaAnalyzerGate=true -p:UseSharedCompilation=false`): **0 errors**, `Test-AnalyzerBaseline.ps1` matches **2,387 diagnostics in 964 groups** (exit 0; `MOBAflow/View/MainWindow.xaml.cs` at `0` `CA1508`).
- Documentation, governance, mutation lane, line-ending, and formatting checks:
  - `./scripts/Test-DocumentationLinks.ps1`: **709 internal link(s) checked, passed**.
  - `python -B scripts/Test-DocumentationConsistency.py`: **10 tests OK**.
  - `./scripts/Test-SpecKitGovernance.ps1 -Mode PullRequest -BaseRef github/main`: **passed**.
  - `./scripts/Test-MutationLaneCoverage.ps1`: **364 test files registered, passed**.
  - `./scripts/Test-LineEndings.ps1`: **2,084 text files checked; 0 normalized, passed**; `./scripts/Test-LineEndings.ps1 -Path <9 changed files> -Fix` and re-check (`-Path <9 changed files>`): **9 text files checked; 0 normalized, passed**; `./scripts/Test-LineEndings.ps1 -Staged`: **passed**.
  - `sonar analyze secrets` across all 9 changed files: **0 issues found**.
  - `dotnet format whitespace --folder . --verify-no-changes --exclude .nuget MOBAdisplay/esp32`: **passed**.

### FR-001–FR-020 / SC-001–SC-006 Evidence & Remaining Gates (`T069`)

- **FR-001–FR-003 / FR-019 (Scenario definitions, validation, CRUD, deep duplicate, schema v4)**: verified by `AutomationScenarioDefinitionTests`, `AutomationScenarioSerializationTests`, `AutomationScenarioValidationTests`, `AutomationScenarioEditingTests`, and `SolutionHistoryCoverageTests`.
- **FR-004–FR-010 / SC-001 (Isolated zero-I/O composition, explicit seeding, shared production evaluators)**: verified by `AutomationScenarioIsolationTests`, `AutomationScenarioFeedbackTests`, `AutomationTestbenchIsolationArchitectureTests`, `RuntimeCommandPathArchitectureTests`, and `SolutionArchitectureTests`.
- **FR-011–FR-015 / SC-002 / SC-003 (Virtual clock, owned scheduler, controls, 10-run repeatability, joined cancel/restart, guarded transitions)**: verified by `VirtualAutomationClockTests`, `AutomationWorkSchedulerTests`, `AutomationScenarioRunnerTests`, `AutomationScenarioDeterminismTests`, `AutomationScenarioDisposalTests`, `AutomationTestbenchTransitionTests`, and `AutomationTestbenchNavigationTests`.
- **FR-016–FR-018 / SC-004 (Pure partial/ordered comparisons, complete safe trace, first mismatch, safe error categories)**: verified by `AutomationScenarioComparisonTests`, `AutomationScenarioOrderedComparisonTests`, and `AutomationScenarioTraceTests`.
- **FR-020 / SC-005 / SC-006 (WinUI page, DI registration, documentation, and remaining manual/CI gates)**: automated VM/DI/navigation checks pass in `AutomationTestbenchViewModelTests`, `MobaWinUiServiceCollectionExtensionsTests`, `NavigationItemFactoryTests`, `NavigationDriftTests`, and `RestApiStatusServiceTests`.
- **Remaining open gates (not claimed complete)**:
  - `T064`: Manual app-launch inspection of `MOBAflow.exe` (Light/Dark/High Contrast, keyboard/focus, Narrator, DPI scaling, live visual create-run-inspect-cancel/departure) awaits explicit app-launch authorization.
  - `T068`: Remote GitHub `.github/workflows/quality.yml` required checks and SonarCloud verification on pushed `main` for `#35` (zero OPEN/CONFIRMED issues).
  - `T070`: Retiring `plans/issue-35-automation-testbench.md` after manual acceptance.

## Phase 6 Slice 6 evidence (`T050`, `T055–T061` — US4b guarded transitions, `AutomationTestbenchPage`, DI & navigation)

Implemented narrow `IAutomationTestbenchRunGuard` / `AutomationTestbenchRunGuard` (`SharedUI/Interface/IAutomationTestbenchRunGuard.cs`, `SharedUI/Service/AutomationTestbenchRunGuard.cs`) backed directly by `AutomationTestbenchService.BeginTransitionDrainAsync()` (holding a transition reservation across context commits so `PlayAsync`/`SingleStepAsync`/`RestartAsync` cannot slip in between drain completion and UI commit, while marshalling `DrainFailed` onto `IUiDispatcher`), awaited before context mutations in `NavigationService` (`MOBAflow/Service/NavigationService.cs`: `NavigateToPageAsync` and `GoBackAsync` before history push/pop and `Frame.Content` replacement), `SolutionSession` (`SharedUI/Desktop/Service/SolutionSession.cs`: `NewSolutionAsync`, `LoadSolutionAsync`, `LoadSolutionFromPathAsync` after read and before clear/apply holding the reservation through UI-thread `ApplyLoadedSolution`, `SelectProjectAsync` revalidating project membership after drain, plus synchronous bypass rejection on `SelectedProject`, `AddProject`, `RemoveProject`, and Undo/Redo), `MainWindowViewModel` / `MainWindowViewModel.Solution.cs` (`SelectProjectAsync`, `NewSolutionAsync`, `LoadSolutionAsync`, `PrepareForShutdownAsync`, and UI-dispatched `TransitionErrorMessage`), and `SolutionPageViewModel` / `SolutionPage.xaml` / `SolutionPage.xaml.cs` (`Mode=OneWay` list binding with guarded `SelectProjectCommand`, `AddProjectAsync`, and `DeleteProjectAsync` preserving `SelectedJourney` and `Projects` if selection clearing rejects). Added `SharedUI/ViewModel/AutomationTestbenchViewModel.Editor.cs` (only parsing time windows for kinds that display them, plus ordered-slot reordering via `MoveOrderedSlotUp`/`MoveOrderedSlotDown`), owner-scoped `Activate(object)`/`DeactivateAsync(object)` in `AutomationTestbenchViewModel` so unloading an earlier transient page cannot deactivate a newer page, `MOBAflow/View/AutomationTestbenchPage.xaml`, and `MOBAflow/View/AutomationTestbenchPage.xaml.cs` (active WinUI 3 XAML page with `"Isolated test run"` and `"Synthetic input"` English banners, `ContentControl.IsEnabled` lock preventing keyboard edits during active runs, scenario CRUD, all initial state/input/expectation editors including absence forbidden-count override and custom ordered-slot sequence controls, playback controls with `Alt+P/U/S/C/R` accelerators, `InfoBar` errors, `ThemeResource` brushes, first mismatch, all comparison outcomes, isolated snapshots, and full chronological trace), registered transient page + singleton VM/private service/run guard + `NavigationCategory.Monitoring` (`Order=30`, `FeatureToggleKey=null`) in `NavigationRegistration.cs` and `MobaWinUiServiceCollectionExtensions.cs`, and kept `MOBAdemo`, `docs/wiki/PAGE-OVERVIEW.md`, and `NavigationDriftTests` synchronized.

Local verification on branch `feat/35-us4b-guard-and-page` (rebased onto `60b3350c3`):

- Portable Release `net10.0` US4 + transition + navigation/architecture/MOBAdemo filtered suite (`AutomationTestbench`, `AutomationScenario`, `SolutionSessionTests`, `SolutionHistoryCoverageTests`, `RuntimeCommandPathArchitectureTests`, `NavigationDriftTests`, `MainWindowViewModelShutdownTests`, `Moba.Test.MOBAdemo`): **360 passed, 0 failed, 0 skipped** (including `AutomationTestbenchTransitionTests` delayed/failed drain, transition-reservation blocking between drain and UI commit, `IUiDispatcher` marshalling for `DrainFailed`, delete selection-clear rejection guard, stale project membership rejection in `SelectProjectAsync`, owner-scoped deactivation guard, hidden time-window isolation, ordered-slot sequence reordering, absence forbidden-count override, synchronous bypass across selection/add/delete/New/Load/shutdown, and end-to-end `AutomationTestbenchViewModel` create-edit-run-inspect-restart with zero run-triggered saves).
- Windows Release `net10.0-windows10.0.22621.0` WinUI/navigation/session filtered suite (`AutomationTestbench`, `MobaWinUiServiceCollectionExtensionsTests`, `NavigationService`, `SolutionSessionTests`, `NavigationItemFactoryTests`): **79 passed, 0 failed, 0 skipped** (including `AutomationTestbenchNavigationTests` delayed/failed drain headlessly via `INavigationFrameHost`, `MobaWinUiServiceCollectionExtensionsTests` lifetime/resolution checks, and `NavigationItemFactoryTests` Monitoring visibility with always-available `AutomationTestbench`).
- `MOBAflow/MOBAflow.csproj` Release `x64` build: **0 warnings, 0 errors**.
- `MutationTest/SharedUI/SharedUI.MutationTests.csproj` Release build and `MutationTest/Backend/Backend.MutationTests.csproj` Release build: **0 warnings, 0 errors**; `MOBAsmart/MOBAsmart.csproj` (`net10.0-android`, `FastDebug`) build: **0 warnings, 0 errors**; `./scripts/Test-MutationLaneCoverage.ps1`: **364 test files registered** across all lanes (`shared-ui`: 112, `win-ui`: 32).
- `MOBAdemo/app` lint (`eslint .`), Vitest unit suite (**30 files, 224 passed, 0 failed**), and `./MOBAdemo/build.ps1` + `./MOBAdemo/Test-BundleBudget.ps1`: **passed** (**96,714 of 200,000 Brotli bytes**).
- Portable Release `net10.0` analyzer rebuild (`-m:1 -t:Rebuild -p:MobaAnalyzerGate=true -p:UseSharedCompilation=false`): **0 errors**, strict baseline matches **3,119 diagnostics in 1,130 groups**.
- Windows Release `net10.0-windows10.0.22621.0` analyzer rebuild (`-m:1 -t:Rebuild -p:MobaAnalyzerGate=true -p:UseSharedCompilation=false`): **0 errors**, **0 new or increased diagnostics in `#35` US4b files** (only the single reduced `CA2007` count `2 -> 1` in `MOBAflow/Service/NavigationService.cs` refreshed in `quality/analyzer-baseline.windows.json`; baseline script reports 1 pre-existing `CA1508` mismatch in untouched `MOBAflow/View/MainWindow.xaml.cs` from base `60b3350c3`).
- Final Phase (`T062–T070`), including full portable/Windows test suites, `docs/wiki/MOBAFLOW-USER-GUIDE.md` / `docs/developer/ARCHITECTURE.md` / `CHANGELOG.md`, and manual visual/Narrator/theme inspection after explicit app-launch authorization (`T064`), remains pending; issue `#35` remains open.

## Phase 6 Slice 5 evidence (`T047–T049`, `T051–T054` — US4a Domain persistence, scenario editing, ViewModel)

Implemented optional `Project.AutomationScenarios` (`List<AutomationScenario> = []`) in `Domain/Project.cs`, scenario-free project capture (`clonedProject.AutomationScenarios.Clear()`) in `Backend/Service/AutomationTestbench/AutomationProjectCapture.cs`, explicit schema v4 definition variants in `MOBAflow/Build/Schemas/solution.schema.json` (`automationScenario`, `automationInitialState`, `automationCounterSeed`, `journeyInitialState`, `feedback` synthetic input, and `effect` / `invocation` / `state` / `absence` / `orderedGroup` expectation variants with `additionalProperties: false` and no run/history fields), `AutomationScenarioViewModel` (`SharedUI/ViewModel/AutomationScenarioViewModel.cs`) and `AutomationScenarioEditingService` (`SharedUI/Service/AutomationScenarioEditingService.cs`) with deep duplication (renewing owned IDs, remapping `OrderedGroupExpectation.SlotExpectationIds`, preserving project references, unique copy naming, explicit initial-state reconciliation, and `ISolutionSession.History` CRUD/edit integration via `ProjectViewModel.AutomationScenarios` and `SolutionSession` tracking + `#137` `SolutionHistoryCoverageTests` registration), and `AutomationTestbenchViewModel` (`SharedUI/ViewModel/AutomationTestbenchViewModel.cs`) injecting only `ISolutionSession`, `IDialogService`, `IUiDispatcher`, and `AutomationTestbenchService` with edit locking during `Validating`/`Running`/`Paused`/`Cancelling`, recoverable control errors, private run projection isolated from `SolutionSession` saves/history, and `IUiDispatcher` runner notification marshalling outside the decorated `EventBus` with joined disposal + generation filtering.

Local verification on branch `feat/35-us4a-persistence-and-vm`:

- Focused Release `net10.0` US4a tests (`AutomationScenarioSerializationTests`, `AutomationScenarioEditingTests`, `AutomationTestbenchViewModelTests`): **16 passed, 0 failed, 0 skipped** (missing/empty `automationScenarios`, temp-directory schema v4 solution roundtrip including `ulong.MaxValue` counter seeds without run state validated directly against `MOBAflow/Build/Schemas/solution.schema.json` plus rejection of `runId` and unknown discriminators, deep duplication with renewed owned IDs/remapped group references/preserved project IDs/isolated lists, undoable CRUD, single-step nested child mutations, rollback on throwing/ID-mutating/invalid-name mutations, suppressed duplicate `Refresh()` saves, read-only `Scenarios` projection, direct-setter and direct-service run-lock guards before UI dispatch flushes, name-uniqueness enforcement, explicit initial-state reconciliation, edit locking across `Validating`/`Running`/`Paused`/`Cancelling`, all 7 terminal run categories, recoverable invalid controls, `IUiDispatcher` notification dispatch + delayed-drain wait + failed-drain ownership retention + sync `Dispose()` followed by `DisposeAsync()` drain completion + stale mid-flight control-continuation and late-generation callback rejection after joined disposal, and zero run-triggered saves).
- Combined Release `net10.0` automation + history + session + architecture suite (`AutomationTestbench`, `AutomationScenario`, `SolutionHistoryCoverageTests`, `SolutionSessionTests`, `RuntimeCommandPathArchitectureTests`): **131 passed, 0 failed, 0 skipped** (exact US4a+History+Session filter: **127 passed, 0 failed, 0 skipped**; including `0` uncovered / `0` stale / `0` missing-test entries in `SolutionHistoryCoverageTests`).
- Portable Release `net10.0` analyzer rebuild (`-m:1 -t:Rebuild -p:MobaAnalyzerGate=true -p:UseSharedCompilation=false`): **0 errors**, strict baseline matches **3,119 diagnostics in 1,130 groups** (only the two expected `Domain/Project.cs` `CA1002` and `CA2227` collection-property counts updated `10 -> 11` in `quality/analyzer-baseline.json` and `quality/analyzer-baseline.android.json` matching the existing 10 `List<T>` properties on `Project`; zero new diagnostics in `SharedUI` or `Test`).
- Windows Release `net10.0-windows10.0.22621.0` analyzer rebuild (`-m:1 -t:Rebuild -p:MobaAnalyzerGate=true -p:UseSharedCompilation=false`): **0 errors**, strict baseline matches **2,388 diagnostics in 964 groups**.
- Mutation builds (`SharedUI.MutationTests.csproj`, `Domain.MutationTests.csproj` in Release): **0 warnings, 0 errors**; `./scripts/Test-MutationLaneCoverage.ps1`: **362 test files registered** across all lanes (`domain`: 27, `shared-ui`: 111).
- Line-ending, whitespace format, and Spec Kit governance checks (`./scripts/Test-LineEndings.ps1`, `dotnet format whitespace --folder . --verify-no-changes --exclude .nuget MOBAdisplay/esp32`, `./scripts/Test-SpecKitGovernance.ps1 -Mode PullRequest`): **passed**.

## Phase 5 Slice 4 evidence (`T038–T046` — US3 comparison, run results, complete safe trace)

Implemented `AutomationScenarioComparer` (pure typed predicate/window/state matching across legal selected fields, inclusive virtual-time windows, whole-trace fallback, single-evaluation `Initial`/`Final` snapshots, actual-change `Transition` matching ignoring repeated snapshots and `FeedbackAccepted`, `Exact`/`Range`/`Absence`, safe expected/observed mismatch summaries, and all-match disjoint `OrderedGroupExpectation` evaluation with vacuous zero-match slots), extracted `AutomationRunResult.cs` (`AutomationRunStatus`, `AutomationComparisonOutcome`, `AutomationComparisonResult`, `AutomationRunResult`) with completion integration in `AutomationTestbenchService.cs` (retaining all comparison outcomes and first mismatch in saved expectation order while preserving precedence for `InvalidScenario`, `ExecutionFailed`, `Cancelled`, `TestbenchError`, `CompletedWithoutExpectations`, `Passed`, and `Mismatch`), and completed `AutomationTrace` attribution (bytes-authoritative Z21 `LAN_X_SET_LOCO_DRIVE` decoding with locomotive resolution, per-work-token step isolation, per-contributor whistle tuples, `Normalize()` / `EqualsNormalized(...)`, lexical path redaction including drive-relative `C:file`, and explicit capture-failure signaling in `AutomationTraceRecorder`).

Local verification on branch `feat/35-us3-comparer-and-trace`:

- Focused Release `net10.0` US3 tests (`AutomationScenarioComparisonTests`, `AutomationScenarioOrderedComparisonTests`, `AutomationScenarioTraceTests`): **27 passed, 0 failed, 0 skipped** (wildcard fields and unrelated effects, inclusive and open-ended virtual windows, default exact-1/range/exceeded-max counts, absence with intersected windows, bytes-authoritative command decoding overriding stale metadata + unique locomotive resolution vs shared-address ambiguity rejection, compound `(InPort, LocomotiveId)` coalesced-whistle matching, no fabricated fallback whistle contributors, ordered `A(2),B(1)` rejecting `A,B,A`/passing `A,A,B`, vacuous zero-match slots, disjoint-slot enforcement vs independent reuse, snapshot vs actual-transition counting, end-to-end `AutomationTestbenchService` first-mismatch with expected/observed field summaries + `FirstRelatedSequence` + full-outcome retention, all 7 terminal categories, secret/argument/path-filter/wall-clock/step-exception redaction, interleaved delayed-workflow isolation without cross-journey attribution leakage, `Normalize()` equality, and explicit capture-failure rejection even without workflow invocation).
- Combined Release `net10.0` US1 + US2 + US3 + scheduler + architecture + production workflow/whistle regressions (`AutomationTestbench`, `AutomationScenario`, `AutomationWorkScheduler`, `VirtualAutomationClock`, `WorkflowSequence`, `WorkflowExecution`, `LocomotiveWhistle`): **138 passed, 0 failed, 0 skipped**.
- Portable Release `net10.0` analyzer rebuild (`-m:1 -t:Rebuild -p:MobaAnalyzerGate=true -p:UseSharedCompilation=false`): **0 errors**, strict baseline matches **3,117 diagnostics in 1,130 groups** (zero new or increased diagnostics).
- Windows Release `net10.0-windows10.0.22621.0` analyzer rebuild (`-m:1 -t:Rebuild -p:MobaAnalyzerGate=true -p:UseSharedCompilation=false`): **0 errors**, strict baseline matches **2,388 diagnostics in 964 groups** (zero new or increased diagnostics).
- Mutation builds (`Backend.MutationTests.csproj`, `Common.MutationTests.csproj` in Release): **0 warnings, 0 errors**; `./scripts/Test-MutationLaneCoverage.ps1`: **359 test files registered** across all lanes (`backend`: 89).

## Phase 4 Slice 3 evidence (`T028–T037` — US2 playback controls, determinism, disposal)

Implemented `AutomationPlaybackPacer` (wall-time speed scaling outside the runtime graph with `Pause`/`Cancel` wait interruption), `DeterministicAutomationWorkScheduler.GetNextInstantTicks` and `ProcessInstantAsync` (3-phase same-time instant progression: due timers/continuations -> ordered inputs with immediate descendants -> remaining same-time microtasks), `IsolatedAutomationRuntime` joined cancellation/drain-failure ownership retention + whistle contributor tracking in `RecordingLocomotiveFunctionCommandGateway`, and stateful `AutomationTestbenchService` control transitions (`Idle`, `Validating`, `Running`, `Paused`, `Cancelling`, terminal states; `PlayAsync`, `PauseAsync`, `SingleStepAsync`, `CancelAsync`, `RestartAsync`, `SetPlaybackSpeed`, `CancelIfActiveAsync`).

Local verification on branch `feat/35-us2-playback-controls`:

- Focused Release `net10.0` US2 tests (`AutomationScenarioRunnerTests`, `AutomationScenarioDeterminismTests`, `AutomationScenarioDisposalTests`, `VirtualAutomationClockTests`): **27 passed, 0 failed, 0 skipped** (state transitions, invalid control preservation, startup factory failure recovery, throwing `StateChanged` subscriber resilience, strict `Paused` before resumed `Running` ordering, session-scoped `PlayAsync` cancellation isolation, atomic finalization cutoff rejecting late `CancelAsync`, immediate pause interruption, single-step instant boundaries, synchronous resume inside `Paused` notification, chunked oversized pacer delays, overlapping repeated Cancel, 10-run/10-speed normalized trace & snapshot identity with equal-time inputs, source-local FIFO, independent journeys, stop-change announcements, delayed coalesced whistle rule/input contributors, delayed trigger isolation across pulse OFF/ON, function-off cleanup on cancel, failed-drain ownership retention, and fresh restart).
- Combined Release `net10.0` US1 + US2 + scheduler + production workflow/whistle regressions (`AutomationTestbench`, `AutomationScenario`, `AutomationWorkScheduler`, `VirtualAutomationClock`, `WorkflowSequence`, `WorkflowExecution`, `LocomotiveWhistle`): **111 passed, 0 failed, 0 skipped** (plus `AutomationTestbenchIsolationArchitectureTests`: **1 passed, 0 failed**).
- Portable Release `net10.0` analyzer rebuild (`-m:1 -t:Rebuild -p:MobaAnalyzerGate=true -p:UseSharedCompilation=false`): **0 errors**, strict baseline matches **3,117 diagnostics in 1,130 groups** (zero new or increased diagnostics).
- Windows Release `net10.0-windows10.0.22621.0` analyzer rebuild (`-m:1 -t:Rebuild -p:MobaAnalyzerGate=true -p:UseSharedCompilation=false`): **0 errors**, strict baseline matches **2,388 diagnostics in 964 groups** (zero new or increased diagnostics).
- Mutation builds (`Backend.MutationTests.csproj`, `Common.MutationTests.csproj` in Release): **0 warnings, 0 errors**; `./scripts/Test-MutationLaneCoverage.ps1`: **356 test files registered** across all lanes (`backend`: 86).

## Phase 3 Slice 2 evidence (`T016–T027` — US1 headless isolated runtime)

Implemented `AutomationScenarioValidator`, `ProjectRuntimeComposition` (extracted shared child graph builder cleanly used by both `ProjectRuntimeFactory` and `IsolatedAutomationRuntimeFactory`), `AutomationProjectCapture`, `InMemoryJourneyCheckpointStore`, `SyntheticFeedbackSource`, `RecordingWorkflowEffectAdapter`, `RecordingLocomotiveFunctionCommandGateway`, `IsolatedAutomationRuntime`, `AutomationTrace` (`AutomationPrivateEventBus`, `IsolatedWorkflowTraceStore`, `AutomationTraceRecorder`), and `AutomationTestbenchService`.

Local verification on branch `feat/35-slice-2-isolated-runtime`:

- Focused Release `net10.0` US1 tests (`AutomationScenarioValidationTests`, `AutomationScenarioIsolationTests`, `AutomationScenarioFeedbackTests`): **24 passed, 0 failed, 0 skipped** (validates target enforcement, project-relative definitions, runnable workflow rules, zero live Z21/bus/counter/recorder mutations on success/failure/cancel, all 7 action families + whistle without file probes, script argument/path redaction, `10 -> 12` count target, timer-filter raw whistle preservation, saturation, second-stop index `1` -> context index `2`, and empty-journey fallback).
- Full portable Release `net10.0` test suite (`Test/Test.csproj -p:TargetFrameworks=net10.0 -f net10.0 --configuration Release --no-restore`): **3,843 passed, 0 failed, 0 skipped** (`SustainedRefresh_MeetsAcceptanceThresholds` explicit-skipped by category).
- Portable Release analyzer rebuild (`-m:1 -t:Rebuild -p:MobaAnalyzerGate=true -p:UseSharedCompilation=false`): **0 errors**, strict baseline matches **3,132 diagnostics in 1,133 groups** (zero new or increased diagnostics).
- `MOBAflow/MOBAflow.csproj` `FastDebug` compile (`-p:BuildMOBApiDependency=false -p:CopyMOBApiToOutput=false`): **0 warnings, 0 errors**.

## Phase 2 Slice 1 evidence (`T005–T015`)

Implemented `Domain/Automation/{AutomationScenario,AutomationInitialState,SyntheticInput,AutomationExpectation}.cs`, `Backend/Interface/IAutomationWorkScheduler.cs`, `Backend/Service/AutomationScheduling/{AutomationWorkHandle,ProductionAutomationWorkScheduler}.cs`, `Backend/Service/AutomationTestbench/{VirtualAutomationClock,DeterministicAutomationWorkScheduler}.cs`, and owned scheduler integration in `WorkflowExecutionCoordinator`, `WorkflowService`, `JourneyManager`, `JourneyManagerFactory`, and `LocomotiveWhistleAutomationService`.

Local verification on branch `feat/35-slice-1-domain-scheduler`:

- Focused Release `net10.0` tests (`AutomationScenarioDefinitionTests`, `AutomationWorkSchedulerTests`): **10 passed, 0 failed, 0 skipped**.
- Full portable Release `net10.0` test suite (`Test/Test.csproj -p:TargetFrameworks=net10.0 -f net10.0 --configuration Release`): **3,819 passed, 0 failed, 0 skipped** (`SustainedRefresh_MeetsAcceptanceThresholds` explicit-skipped by category).
- Portable Release analyzer rebuild (`-m:1 -t:Rebuild -p:MobaAnalyzerGate=true -p:UseSharedCompilation=false`): **0 errors**, strict baseline matches **3,132 diagnostics in 1,133 groups** (only the 4 removed `Backend` diagnostics updated in `quality/analyzer-baseline.json` and `quality/analyzer-baseline.android.json`).
- `MOBAflow/MOBAflow.csproj` `FastDebug` compile (`-p:BuildMOBApiDependency=false -p:CopyMOBApiToOutput=false`): **0 errors, 0 warnings**.
- `./scripts/Test-MutationLaneCoverage.ps1`: **321 test files registered** across all lanes (`domain`: 26, `backend`: 76).

## Current main synchronization (2026-10-16)

Merge `7f67c990` integrates main `fb63e8fde5f6aa299a3f3478560e7277f8661a90` (#301, typed runtime hub contract) after the
earlier conflict-free merge `93b34020` of main `6888b0d9` (#300, RF-28 slices 1 and 2). Both merges preserve history and
were conflict-free; RF-28's `TrackPlan.Editor` project and #301's `RuntimeHubContract` are taken unchanged. Against main
the PR still changes the same 19 foundation, test and document files. Its only baseline changes remain the
WorkflowActionHandlers reductions in the portable and Android baselines. Both review corrections below are retained.
Local evidence on merge `7f67c990`, in this order:

- Android Release `MOBAsmart` `-t:Rebuild -m:1` analyzer graph: 0 errors, all 11 SARIF files rewritten (including
  `TrackPlan.Editor`); the strict guard matches 1,522 diagnostics in 556 groups. This is an analyzer/compile check,
  not a Release AAB, device or hardware acceptance.
- Portable Release `-t:Rebuild -m:1`: 0 errors, 13 fresh SARIF files; guard matches 3,248 diagnostics in 1,133 groups.
- Windows Release `--no-incremental`: 0 errors, 4 fresh SARIF files; guard matches 2,471 diagnostics in 947 groups, with
  no PR288 change to the Windows baseline.
- The focused fixtures below plus whistle, Z21, journey, every `*ArchitectureTests` fixture and the in-process typed hub
  boundary fixtures `RuntimeCommandAdmissionTests` and `SolutionControllerTests`: **289 tests passed, 0 failures, 0 skips**
  on both Release `net10.0` and `net10.0-windows10.0.22621.0`; both review-correction tests ran explicitly (8 of 8 cases
  on each target). Process-starting `MobApiProcessTests` and `RuntimeHubLiveE2ETests` were not run.

The same analyzer counts were measured on the `6888b0d9` merge. Current-head CI and SonarCloud results are pending after
the push and are not claimed here.
The two sections below are the earlier, superseded evidence for main `6e7c6116`.

## Main synchronization (2026-10-15)

PR #288 retains its published foundation commit `7e7c26bb` and the earlier merge `4371fc2f` of main `d4d3d2b1`, then
merges main `6e7c6116551b3abae547aa7499d3a861e0f2ca85` (#281, #267, #296, #295) without rewriting history.
Both merges were conflict-free. Against main the code and test diff is still the original foundation; the only baseline
changes are the effect-boundary reductions CA1062 12 to 8, CA1848 12 to 3 and CA1873 6 to 0 for WorkflowActionHandlers,
now applied to both the portable and the Android baseline.
No additional product behavior or backlog task is introduced by synchronization.

Local evidence on the merged tree (SDK 10.0.402 with installed workloads; no workload-resolver workaround was needed):

- Portable Release analyzer rebuild: baseline matches 3,320 diagnostics in 1,154 groups (main 3,339/1,155 minus those reductions).
- Windows Release analyzer build with `--no-incremental`: 2,493 diagnostics in 953 groups, unchanged from main.
- The focused fixtures below plus every `*ArchitectureTests` fixture: **232 tests passed, 0 failures, 0 skips** on both
  Release `net10.0` and `net10.0-windows10.0.22621.0`.
- Named Backend, SharedUI and MOBApi Debug builds had 0 warnings/errors; MOBAflow compiled in the Windows Release test graph.
  MOBAsmart compiled with `-c FastDebug` (0 errors, 45 existing warnings). This is a compile check, not a Release AAB.

Android analyzer baseline: the manual-only Android job reads the whole `artifacts/analyzers/Release` root, which includes
Backend `net10.0`, but `quality/analyzer-baseline.android.json` still held the pre-change counts 12/12/6. A fresh
`MOBAsmart/MOBAsmart.csproj -f net10.0-android -c Release -t:Rebuild -m:1 -p:MobaAnalyzerGate=true` build (0 errors, empty
SARIF root) made the strict guard report exactly those three decreases and no other mismatch. Only those reductions were
applied (CA1062 12 to 8, CA1848 12 to 3, CA1873 group removed); the guard then matched 1,577 diagnostics in 573 groups.
This is an analyzer/compile check, not a Release AAB, device or hardware acceptance.
Current-head CI/Sonar evidence is recorded in the PR after execution; old green checks are not reused.

## Review corrections (2026-10-15)

An independent review of `6dad974e` found that the filtered-counter whistle regression drove a mocked `IZ21` and published
a separate bus event by hand, so it did not connect the counter, raw feedback and whistle. It now feeds two real R-Bus
activations (with a release between them) through `FakeUdpClientWrapper` and `Z21` into one shared `EventBus`.
`InPortCounterService` and `LocomotiveWhistleAutomationService` share a `ManualTimeProvider`: the count stays 1 under the
timer filter, both raw `FeedbackReceivedEvent`s reach the bus, and each activation produces its own whistle on/off pair.
The planner no longer attaches a context-free announcement request; announcements, like journey-stop transitions, have a
null plan `Request` because station, index and rendered text exist only in the owning invocation. Handlers and the
production adapter are unchanged.

Fresh local evidence for the corrected tree, in this order:

- Android Release `-t:Rebuild -m:1` analyzer graph: 0 errors, 11 SARIF files; guard matches 1,577 diagnostics in 573 groups.
- Portable Release rebuild: guard matches 3,320 diagnostics in 1,154 groups. The first build found CA2000 and NUnit2045 in
  the new test; both were fixed in source, not accepted into the baseline.
- Windows Release `--no-incremental` build: guard matches 2,493 diagnostics in 953 groups.
- Focused whistle, Z21, counter, planner, handler, workflow, DI, end-to-end and architecture fixtures:
  **261 tests passed, 0 failures, 0 skips** on both Release `net10.0` and `net10.0-windows10.0.22621.0`.
  Backend, SharedUI, MOBApi and MOBAflow compiled in these Release graphs.

## Foundation slice evidence (2026-10-14/15)

Dedicated branch `codex/issue-35-automation-testbench`, base `7c1d92422c0cbf675fddc03a8979990957733d15`.
GitHub #241 and #245 are merged; all 16 requirements-quality checklist items are checked. No extension hooks exist.
T001-T004 and T009-T010 cover revalidation, production characterization and the shared effect boundary.
T005-T008 model contracts remain a separate foundation slice before any executable private graph.

Existing handlers now send typed, validated execution requests through `IWorkflowEffectAdapter`.
`ProductionWorkflowEffectAdapter` owns file probes, process/audio/speech and Z21 output. Pure signal/template resolution
and journey stop transitions remain shared; the announcement handler builds its request from the invocation context. Serialized plans exclude executable requests and script formatting omits
arguments/paths. This does not implement the future safe trace or an isolated factory.

Final local verification on 2026-10-15: portable Release run discovered/executed **169 tests, 0 failures, 0 skips**.
The complete portable Release analyzer build passed; the strict baseline matches 3,324 diagnostics in 1,152 groups.
Only three proven reductions in WorkflowActionHandlers were updated (CA1062 12 to 8, CA1848 12 to 3, CA1873 6 to 0);
there are no new/increased accepted diagnostics, rule changes or threshold changes. Existing diagnostics remain tracked.
Current-head CI/Sonar results are recorded in the draft PR and remain separate from this local evidence.
The 46-test pre-change anchor run passed. The new isolation tests first failed compilation on the absent adapter contract.
Named Debug builds of `SharedUI/SharedUI.csproj` and `MOBApi/MOBApi.csproj` passed with zero warnings/errors.
The initial SDK workload resolver failed with MSB4242 (missing .NET 10.0.402 workload manifests). Portable checks used
`MSBuildEnableWorkloadResolver=false` for that process only. This is not Windows or Android validation.

| Production boundary | Executed fixture mapping |
| --- | --- |
| Shared payloads, effect requests, missing audio/script files, signal mapping and unconfigured display | WorkflowEffectPlannerTests, WorkflowActionHandlersTests, ActionExecutorTests, MultiplexerCommandResolverTests |
| Ordered/awaited actions, stop-change context and cancellation | WorkflowSequenceExecutionTests, WorkflowServiceTests, WorkflowExecutionCoordinatorTests |
| Source-local FIFO, context built after predecessor, other journey remains independent | WorkflowExecutionCoordinatorTests, JourneyEventPlanTests, JourneyEventPlanAcceptanceTests |
| Seeds/persistence/filtering and independent counts | InPortCounterServiceTests, PersistentInPortCounterTests |
| Real R-Bus receive path: filtered count with raw feedback and whistle per activation; coalescing/function-off | LocomotiveWhistleAutomationServiceTests |
| Real DI override/idempotence and fake Z21 transport chain | MobaBackendServiceCollectionExtensionsTests, WorkflowExecutionEndToEndTests |

The full focused filter is reproducible from the repository root:

```powershell
$env:MSBuildEnableWorkloadResolver = 'false'
$fixtures = @('WorkflowActionHandlersTests', 'WorkflowEffectPlannerTests', 'WorkflowSequenceExecutionTests',
    'WorkflowExecutionCoordinatorTests', 'LocomotiveWhistleAutomationServiceTests', 'ActionExecutorTests',
    'WorkflowServiceTests', 'JourneyEventPlan', 'InPortCounterServiceTests', 'PersistentInPortCounterTests',
    'MultiplexerCommandResolverTests', 'WorkflowExecutionEndToEndTests', 'MobaBackendServiceCollectionExtensionsTests')
$filter = ($fixtures | ForEach-Object { "FullyQualifiedName~$_" }) -join '|'
dotnet test Test/Test.csproj -p:TargetFrameworks=net10.0 -f net10.0 --filter $filter -v minimal
dotnet build SharedUI/SharedUI.csproj -v minimal
dotnet build MOBApi/MOBApi.csproj -v minimal
```

Use only test-owned definitions and fakes. No real/shipped/example solution was read, generated or edited.
No app/device/process-script execution was used for these tests. Complete private-runtime zero-I/O acceptance,
deterministic scheduling/joined disposal and authorized manual UI acceptance remain open; the focused Windows run and
desktop compilation are recorded in the main synchronization above. Each implementation PR stays draft until current-head
CI/Sonar and an independent review pass; ready marking and merge go only through the central serial merge queue.

## Planning-only structural checks

Work in the dedicated task worktree for the relevant slice (currently codex/issue-35-automation-testbench). Read AGENTS.md/applicable guidance with required
pre-read secrets scans. Use global.json for SDK selection. No app launch, hardware action or example solution is required.

For this documentation-only change: scan changed files, review diff/relative links and run the repository line-ending and
Spec Kit governance checks. PowerShell example from the worktree root:

```powershell
$featureDocs = @(git diff --name-only --diff-filter=ACMRT)
$featureDocs += @(git ls-files --others --exclude-standard -- specs/010-automation-testbench)
$featureDocs = @($featureDocs | Sort-Object -Unique)
foreach ($featureDoc in $featureDocs) { sonar analyze secrets $featureDoc }
./scripts/Test-LineEndings.ps1 -Path $featureDocs -Fix
./scripts/Test-LineEndings.ps1 -Path $featureDocs
./scripts/Test-SpecKitGovernance.ps1 -Mode PullRequest -ChangedFiles $featureDocs
```

Do not continue past a detected secret or interpret an unavailable scanner as a pass. Before committing, stage only this
feature's changed documents and run Test-LineEndings.ps1 -Staged. After commit, governance can compare against the recorded
integration base 39312ca93413eef13fa6d7bb8360d5bf5fdda4ae. Draft PR readiness requires current-head SonarCloud and zero
OPEN/CONFIRMED PR issues. Local Sonar code analysis is forbidden.

## After implementation tasks and consistency analysis

Use temporary test-owned project definitions, not the maintainer's real/example solution. New fixture names below are
proposed; do not run them before implementation or claim a zero-test filtered run as success.
Existing regression anchors are listed in [plan.md](plan.md).

```powershell
dotnet build MOBApi/MOBApi.csproj
dotnet test Test/Test.csproj -p:TargetFrameworks=net10.0 -f net10.0
dotnet restore MOBAflow/MOBAflow.csproj
dotnet build MOBAflow/MOBAflow.csproj -c FastDebug --no-restore -p:BuildMOBApiDependency=false -p:CopyMOBApiToOutput=false
dotnet test Test/Test.csproj -f net10.0-windows10.0.22621.0 -p:IncludeMobaSmartTests=false
```

These are future runtime/persistence/host-slice checks, not required for this planning PR.
For changed host integration, additionally build MOBAflow with normal dependencies and use Release/analyzer checks from
GitHub quality CI; FastDebug is only a compile check. Select named consumers for the actual slice and report failures/skips.
Focused filters must use an implemented fixture and discover/execute its intended cases.

## Acceptance scenarios

| Test-owned setup / action | Expected evidence / proposed fixture |
| --- | --- |
| One active journey, enabled InPort 1/count 12 target; seed 10; two accepted pulses | Count 12 and one invocation; inactive/disabled variants count normally without invoking. AutomationScenarioRunnerTests |
| Rapid pulse within counter filter; matching whistle rule | No second count/journey invocation; raw pulse still triggers/extends whistle. AutomationScenarioRunnerTests |
| All seven action families plus whistle; valid missing audio/script paths | Typed intents only; zero transport/file/probe/process/speaker/display calls. AutomationScenarioIsolationTests |
| Malformed action payload or stale target/stop ID | Rejected before effects or shared execution failure, distinct from missing external resource. AutomationScenarioValidationTests |
| Unselected journey explicitly active; omit another journey's initial state | Active journey reacts normally; omission invalid; selection never filters matching workflows. AutomationScenarioValidationTests |
| Second stop seeded at index 1; empty journey | Context index 2, no fake arrival; empty identity/index null with production fallback context 1. AutomationScenarioRunnerTests |
| Two same-time inputs, concurrent journeys, delays and whistle coalescing; ten runs at varied speed | Same state, normalized trace and results; explicit input order; source FIFO; no global serialization. AutomationScenarioDeterminismTests |
| Pause, then step through delayed action scheduling another delay | No wall-time progression; exactly next instant and all due descendants; future work remains. AutomationScenarioRunnerTests |
| Cancel during delay/pause/active whistle; restart | Cleanup joined, zero post-completion effects/timers; fresh state on restart. AutomationScenarioRunnerTests |
| Subscriber/detached-work fault or trace-capacity failure | Safe retained error/partial evidence, never Passed. AutomationScenarioRunnerTests |
| Positive predicate with one match plus unrelated outputs, duplicate match, inclusive range and absence | Default exact 1; duplicate fails; range/zero semantics as saved. AutomationScenarioComparisonTests |
| Ordered A(2),B(1): A,B,A versus A,A,B; zero slot and overlapping slot predicates | First fails, second passes; zero contributes no position; overlap cannot reuse an entry. AutomationScenarioComparisonTests |
| Secret-like script arguments, sensitive absolute paths and thrown exception | No raw arguments/hash/absolute path/exception in any generated output. AutomationScenarioIsolationTests |
| CRUD/deep duplicate/save/reopen in temporary directory | Definitions preserved; renewed owned IDs; no restored run state; no real/sample file touched. AutomationScenarioSerializationTests |
| Definition edits versus frequent runner notifications | Normal definition save behavior; zero run-triggered saves. AutomationTestbenchViewModelTests |
| Delayed/failed drain during navigation/back/select/add/delete/New/Load/shutdown | Old context/history retained until successful drain; direct setter cannot bypass it. AutomationTestbenchTransitionTests |

These scenarios map to FR-001 through FR-020 and SC-001 through SC-006, not executed outcomes. Include existing production
regressions for missing files, independent journeys, counters/persistence, host routing/disposal and architecture commands.
Acceptance cannot be satisfied by sorting traces, equality of whole live snapshots or mocks that omit an effect category.

## Authorized desktop acceptance

Only after explicit approval to launch MOBAflow: use test-owned definitions without a device connection. Create a scenario,
run/pause/step/cancel/restart, inspect first mismatch/full trace and confirm departure waits. Check Light/Dark/High Contrast,
keyboard, focus, Narrator, scaling and English isolated/synthetic labels. Builds/tests do not authorize launching the app.
No hardware power/movement, flashing, Android deployment or public release is part of #35's MVP validation.

## Next phase

Review [plan.md](plan.md), [data-model.md](data-model.md), [contracts](contracts/isolated-runtime.md) and [tasks.md](tasks.md).
Design #241 and backlog/analysis #245 are merged. Continue with the open foundation tasks before private graph execution;
the first effect-boundary slice does not satisfy runner, comparison, persistence or desktop acceptance.
CI/Sonar and future manual acceptance remain separate gates; this guide never claims them from document checks.
