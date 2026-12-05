# Tasks: Shared Solution-Wide Undo/Redo Across All Pages

**GitHub Issue**: #137

**Spec Kit**: Required

**Input**: Design documents from [`specs/025-solution-undo-redo/`](spec.md) (`spec.md`, `plan.md`, `quickstart.md`) and [`ADR-0001`](../../docs/developer/adr/ADR-0001-modularization-and-component-boundaries.md).

## Phase 1: Core `ISolutionHistoryService` & `SolutionSession` Integration (Slice 1)

**Delivery split (P1 review of 2026-12-04, tasks counted with tests against the `<= 400` changed-line budget of `AGENTS.md`)**: Slice 1 ships as four stacked slices: `1a` (history core: `ISolutionHistoryService`, record/undo/redo, bounds, owners, DI registration; branch `feat/137-slice-1a-history-core`), `1a2` (coalescing, failing step keeps its place, GC tests; branch `feat/137-slice-1a2-history-scopes`), `1a3` (transaction scopes, rollback, AggregateException-safe composite replay, leaked-scope handling; branch `feat/137-slice-1a3-history-scopes`) and `1b` (`SolutionSession` integration; branch `feat/137-slice-1b-session`). Known limit: a leaked top-level scope (never disposed, no outer scope) keeps collecting later edits until `Clear()`; scopes must be used with `using`. Status per task is tracked below.

- [x] T001 Inspect `SharedUI/Desktop/Service/SolutionSession.cs`, `SharedUI/Interface/ISolutionSession.cs`, `MOBAflow/Extensions/MobaWinUiServiceCollectionExtensions.cs`, `Test/Helpers/TestSolutionSessions.cs`, and `Test/Architecture/SolutionArchitectureTests.cs` on latest `github/main`
- [x] T002 [P] [US1] [US2] Add failing unit tests in `Test/SharedUI/SolutionHistoryServiceTests.cs` for bounded `100`-step capacity and eviction, `WeakReference`-verified GC release on eviction/clear/redo-discard, new-edit redo discard, `CoalesceKey` text-edit merging, nested `BeginScope` folding, uncommitted scope rollback, `IsApplyingHistory` `finally` reset on callback exceptions, and missing-target skip with `StatusMessage` (`FR-001`, `FR-002`, `FR-003`, `FR-011`)
- [x] T003 [P] [US4] Add failing integration tests in `Test/SharedUI/SolutionSessionHistoryTests.cs` verifying page/project/journey switch preservation, history clear on `NewSolutionAsync`/`LoadSolutionFromPathAsync`, preservation on failed load or cancelled `New`, `NonPersistentProperties` exclusion, single runtime refresh (`IProjectRuntimeHost.UpdateAsync`/`ReplaceAsync`) + single `SaveSolutionInternalAsync` on replay, zero Z21 hardware sends via fake `IZ21`, and unchanged persistent `InPort` counts via `FileInPortCounterStore` (`FR-004`, `FR-005`, `FR-009`, `FR-010`)
- [x] T004 [US1] [US2] Implement `SharedUI/Interface/ISolutionHistoryService.cs` (`ISolutionHistoryScope`, `HistoryRecordResult`) and `SharedUI/Service/SolutionHistoryService.cs` as an in-house, zero-dependency `net10.0` bounded journal with `MaxCapacity = 100` (`FR-001`, `FR-002`, `FR-003`, `FR-011`)
- [x] T005 [US1] [US4] (DI registration of `ISolutionHistoryService`: done in `1a`) Integrate `ISolutionHistoryService` into `SharedUI/Interface/ISolutionSession.cs`, `SharedUI/Desktop/Service/SolutionSession.cs` (`TrackChanges`, coalescing, `SolutionReplacing` clear, `IsApplyingHistory` + `SuppressAutoSave` replay finalization), `MOBAflow/Extensions/MobaWinUiServiceCollectionExtensions.cs`, and `Test/Helpers/TestSolutionSessions.cs` (`FR-004`, `FR-005`, `FR-009`, `FR-010`)
- [x] T006 Validate Slice 1 by running portable `net10.0` tests (`SolutionHistoryServiceTests`, `SolutionSessionHistoryTests`, `SolutionSessionTests`, `SolutionArchitectureTests`) and `dotnet build SharedUI/SharedUI.csproj -c Release -p:MobaAnalyzerGate=true` (`Refs #137`, `SC-002`, `SC-003`, `SC-005`)

**Checkpoint**: Slice 1 merges cleanly (`Refs #137`, `<= 25` files / `<= 400` lines) with the bounded in-house history core and `SolutionSession` runtime/save isolation proven in automated tests.

---

## Phase 2: Shell Undo/Redo Commands, Focus-Safe Shortcuts & Toolbar UI (Slice 2)

- [x] T007 [P] [US2] Add unit tests in `Test/SharedUI/MainWindowViewModelHistoryTests.cs`, `Test/SharedUI/SolutionShortcutGuardTests.cs` and `Test/Architecture/MainWindowHistoryXamlTests.cs` (the generic `AccessibleNameArchitectureTests` button scan already covers the new buttons) for shell `UndoCommand`/`RedoCommand`/`CanUndo`/`CanRedo`, step-description tooltips, `HistoryStatusMessage` display/dismissal, `AggregateException` handling, shortcut yielding to text inputs, text-edit commit and the XAML contract (`FR-007`, `FR-008`, `FR-018`)
- [x] T008 [US1] [US2] Implement `SharedUI/Desktop/Service/SolutionShortcutGuard.cs`, `SharedUI/Desktop/Service/SolutionHistoryCommandRunner.cs` and `SharedUI/Desktop/ViewModel/MainWindowViewModel.History.cs` (`UndoCommand`, `RedoCommand`, `CanUndo`, `CanRedo`, `UndoTooltip`, `RedoTooltip`, `HistoryStatusMessage`, `DismissHistoryStatusCommand`, `TryHandleHistoryShortcut`, `NotifyFocusChanged`, `NotifyTextInputCommitted`), `Z21AssignmentViewModel` `BeginScope`, and `ISolutionHistoryService.SubscriberFailed` (`FR-007`, `FR-008`, `FR-012`, `FR-018`)
- [x] T009 [US1] [US2] Update `MOBAflow/View/MainWindow.xaml`, `MainWindow.xaml.cs` (region Undo/Redo) with Undo/Redo `AppBarButton`s (Fluent icons, tooltips, shortcut hint) and `RootGrid` accelerators (not on the buttons), a closable `Polite` history `InfoBar`, the Narrator announcement and focus/Enter commit handling (`FR-006`, `FR-007`, `FR-008`)
- [x] T010 Validate Slice 2 by running portable `net10.0` tests, Windows `net10.0-windows10.0.22621.0` tests, `MOBAflow` Release build, analyzer baselines, line endings and doc links (`Refs #137`, `SC-004`, `SC-006`). Manual check still open (no app launch allowed in the slice): `Ctrl+Z` inside a focused `TextBox` and `NumberBox` leaves solution history untouched, outside it undoes, and Narrator reads the announcement.

**Slice 2 requirements from the slice 1 reviews (status)**: `UndoCommand`/`RedoCommand` catch `AggregateException` (done, `SolutionHistoryCommandRunner`); `EventManagerViewModel` still has a private stack and no shared-history call, so its catch moves to T016 (reuse the runner); FR-006 text inputs call `CommitCoalescing()` on commit (done centrally in `MainWindow.xaml.cs` via focus and Enter, covering all text inputs); Z21 assign is one step (done, `BeginScope`); swallowed subscriber exceptions are observable through `SubscriberFailed` (done).

**Checkpoint**: Slice 2 merges cleanly (`Refs #137`, `<= 25` files / `<= 400` lines) with accessible shell Undo/Redo buttons, dynamic tooltips, and TextBox-safe `Ctrl+Z`/`Ctrl+Y`.

---

## Phase 3A0: Tracking Foundation for the Entire Document (Slice 3A0, new after the 2026-12-05 coverage audit)

- [x] T026 [P] [US1] Add failing tests: `Solution.Name` edit, edits on a non-selected project/journey/locomotive, a workflow added after project selection, `PlatformViewModel` and `WorkflowActionViewModel` property edits are undoable (`FR-005`, `FR-016`)
- [x] T027 [US1] Attach history tracking when wrappers are created or loaded instead of when a page selects them (`SolutionSession`, `SolutionViewModel`, `ProjectViewModel`, nested wrappers); detach on release; remove the per-page `TrackChanges` calls in the page ViewModels that become redundant (`FR-016`)
- [x] T028 [US1] Add the `FR-017` coverage guard in `Test/SharedUI/SolutionHistoryCoverageTests.cs` with a registry of covered members and documented exclusions; warn-only (reports uncovered members) until Slice 5
- [x] T029 Validate Slice 3A0 (`Refs #137`)

**Slice 3A0 design note (implemented)**: Goal: recording no longer depends on UI selection (`FR-016`). Files: `SolutionSession.Tracking.cs` (new), `SolutionSession.cs`, the five page ViewModels (per-page `TrackChanges`/`UntrackChanges` removed), `SolutionHistoryCoverageTests.cs` and `SolutionSessionHistoryTests.Tracking.cs` (new), adapted page tests. Approach: the session walks the wrapper tree (`SolutionViewModel` -> projects -> journeys/stations/platforms, workflows/actions, trains, locomotives, wagons) when it is created and watches every wrapper collection; a wrapper that enters a collection is attached, one that leaves (or is dropped by a reset) is detached, so rows added later and nested wrappers are covered and a load or `Refresh()` re-attaches automatically. Selection only attaches (never detaches), which also covers a project assigned directly. Commands and editor-only state (`ICommand` properties, `IsPickerSelected`, canvas position, validation text, colors) are excluded from tracking. Risks: every tracked property change saves, so read-only UI notifications must stay off the persisted path (colors excluded); edits on any wrapper now autosave, so page tests that expected "deselected means no save" were inverted. Tests: `SolutionSessionHistoryTests.Tracking.cs` (name, non-selected rows, late workflow, nested wrappers, removal, new solution, UI-only assignments) and the `FR-017` registry guard (warn-only). Known gaps for later slices: adding/removing rows is not yet a step (3A1/3A2/3B1), `VehicleItemViewModel` consist rows (3A1), workflow action targets have no model accessor so `IsTargetInSolution` accepts them (3B1). Derived members are not steps: `StationViewModel.Position` and `WorkflowActionViewModel.Number` (renumbered on every list change; `PlatformViewModel.Number` stays data). An action edit also raises `WorkflowViewModel.Actions`, so it saves twice; 3B1 removes this when it moves the workflow editor to scopes. A project or journey assigned outside the solution tree is attached while selected and released on deselect.

**Order of the remaining slices** (each `<= 400` lines / `<= 25` files): 3A0 -> 3A1 (T011/T012: locomotives, whistle rules, wagons, trains and consist add/remove/reorder) -> 3A2 (T013: stations/platforms, journeys and stops, `AddProject`/`RemoveProject`, Z21 removal, `EntityTemplates.xaml`) -> 3B1 (T015/T016: workflows and actions, Event Manager unification incl. `AggregateException` via `SolutionHistoryCommandRunner`) -> 3B2 (T017: signal box, matrix, timetable) -> 4 (T019/T020: `4a` editor service recording, `4b` binder/page and `UndoRedoService<T>` retirement) -> 5 (T023-T025 plus switching the `FR-017` guard to a hard failure). Step descriptions should include the entity name ("Rename locomotive BR 110") from 3A1 on.

## Phase 3A: Rolling Stock, Trains, Stations, Journeys & Project Properties (Slice 3A, split into 3A1/3A2)

- [ ] T011 [P] [US1] [US2] Add failing unit tests in `Test/SharedUI/RollingStockAndJourneyHistoryTests.cs` covering compound `AddProject`/`RemoveProject`, `Z21AssignmentViewModel`, `LocomotivesPage` (add/delete/duplicate/photo/whistle rules), `WagonsPage`, `TrainsPage` (consist add/remove/reorder), `StationsPage` (station/platform add/delete), `JourneysPage` (stop add/delete/reorder/city add), and `LostFocus` text-edit commit (`FR-006`, `FR-012`)
- [ ] T012 [US1] [US2] Wire atomic `BeginScope` transactions and wrapper/selection synchronization across `SolutionPageViewModel`, `Z21AssignmentViewModel`, `LocomotivesPageViewModel`, `LocomotiveManagementViewModel`, and `WagonsPageViewModel` (`FR-012`)
- [ ] T013 [US1] [US2] Wire atomic `BeginScope` transactions and wrapper/selection synchronization across `TrainsPageViewModel`, `StationsPageViewModel`, and `JourneysPageViewModel`, and update `MOBAflow/Resources/EntityTemplates.xaml` (`StationTemplate` `Name` binding) to commit on `LostFocus` (`FR-006`, `FR-012`)
- [ ] T014 Validate Slice 3A by running affected portable `net10.0` and Windows `net10.0-windows10.0.22621.0` tests plus `MOBAflow` FastDebug build (`Refs #137`, `SC-001`, `SC-004`)

**Checkpoint**: Slice 3A merges cleanly (`Refs #137`, `<= 25` files / `<= 400` lines) with all rolling-stock, train, station, journey, and project edits unified under `ISolutionHistoryService`.

---

## Phase 3B: Workflows, Event Manager Unification, Signal Box, Matrix & Timetable (Slice 3B)

- [ ] T015 [P] [US1] [US3] Extend `Test/SharedUI/EventManagerEventPlanTests.cs` and add failing `Test/SharedUI/MultiPageUndoRedoAcceptanceTests.cs` (portable `net10.0`) covering cross-page Undo/Redo across `Locomotives`, `Journeys`, `EventManager` (retaining history across `SelectedJourney` switches), `WorkflowLibrary`, `SignalBox`, and `Timetable`, plus Windows-target `MatrixPageViewModel` history tests (`FR-012`, `FR-013`, `SC-001`)
- [ ] T016 [US3] Remove private `_undo`/`_redo` JSON stacks from `SharedUI/Desktop/ViewModel/EventManagerViewModel.cs`, delegate `EventManagerViewModel` and `MOBAflow/View/EventManagerPage.xaml` Undo/Redo commands to `ISolutionHistoryService`, preserve `CountText` commit-on-lost-focus/Enter behavior, and catch `AggregateException` via `SolutionHistoryCommandRunner` (`FR-006`, `FR-013`, `FR-018`)
- [ ] T017 [US1] [US2] Wire `BeginScope` and shared history synchronization into `WorkflowLibraryViewModel`, `SignalBoxPageViewModel` / `SignalBoxPlanViewModel` / `SignalBoxPropertiesViewModel`, `MatrixPageViewModel` (aligning `MOBAflow/Controls/Matrix/View5x5.xaml` `Name` to `LostFocus`), and `TimetablePageViewModel` (definitions and policy only, excluding runtime arrival projections) (`FR-006`, `FR-010`, `FR-012`)
- [ ] T018 Validate Slice 3B by running `EventManagerEventPlanTests`, `MultiPageUndoRedoAcceptanceTests`, `WorkflowLibraryViewModelTests`, `SignalBoxPageViewModelTests`, `TimetablePageViewModelTests`, and Windows `net10.0-windows10.0.22621.0` tests (`Refs #137`, `SC-001`, `SC-006`)

**Checkpoint**: Slice 3B merges cleanly (`Refs #137`, `<= 25` files / `<= 400` lines) with `EventManagerViewModel`'s private history stack deleted and cross-page Undo/Redo verified.

---

## Phase 4: `TrackPlan` Editor Integration — Final Code Slice (Slice 4)

- [ ] T019 [P] [US3] Add failing tests in `Test/TrackPlanRenderer/` and extend `Test/SharedUI/MultiPageUndoRedoAcceptanceTests.cs` verifying `TrackPlanEditorService` mutations (place, grouped move/drag gesture, rotate, disconnect, delete, feedback InPort assign) participate in `ISolutionHistoryService` alongside Locomotive/Journey/EventManager edits, and update `Test/TrackPlanRenderer/TrackLayoutArchitectureTests*.cs` for `UndoRedoService<T>` retirement (`FR-014`, `FR-015`)
- [ ] T020 [US3] Integrate `TrackPlanEditorService`, `TrackPlanViewModel`, `MOBAflow/Service/TrackPlanSolutionBinder.cs`, and `MOBAflow/View/TrackPlanPage.xaml(.cs)` with `ISolutionHistoryService` (ensuring focus-safe `Ctrl+Z`/`Ctrl+Y` without double execution with `MainWindow`), and remove `TrackPlan.Editor/UndoRedoService.cs` and its DI registration in `MobaWinUiServiceCollectionExtensions.cs` (`FR-008`, `FR-014`). Existing debt to fix here: `TrackPlanPage.HandlePageKeyDownAsync` (`MOBAflow/View/TrackPlanPage.xaml.cs`, about line 364) treats `Ctrl+Shift+Z` as `Ctrl+Z` (undo) instead of redo, and the page accelerators on `TrackPlanPage` and the shell accelerators on `RootGrid` must keep exactly one owner per key press
- [ ] T021 Validate Slice 4 by running portable `net10.0`, Windows `net10.0-windows10.0.22621.0`, and `TrackPlan` architecture/acceptance tests plus `MOBAflow` FastDebug build (`Refs #137`, `SC-001`, `SC-006`)
- [ ] T022 Run `./scripts/Test-AnalyzerBaseline.ps1`, `./scripts/Test-MutationLaneCoverage.ps1`, Stryker.NET on active `shared-ui` lane, and `dotnet format whitespace` across all changed files (`SC-006`)

**Checkpoint**: Slice 4 merges cleanly (`Refs #137`, `<= 25` files / `<= 400` lines) with `TrackPlan` unified into `ISolutionHistoryService` and zero competing undo/redo stacks remaining.

---

## Phase 5: Documentation, Governance Cleanup & Closure (Slice 5)

- [ ] T023 Update `docs/developer/ARCHITECTURE.md` (Section 4 #9b & `TrackPlan.Editor` history status), `docs/developer/PROJECT-REFERENCE.md`, `docs/wiki/MOBAFLOW-USER-GUIDE.md`, and `MOBAflow/ViewModel/HelpTopics.cs` (if shortcuts changed), and delete completed preparation file `plans/issue-137-solution-history.md`
- [ ] T024 Run `./scripts/Test-SpecKitGovernance.ps1 -Mode PullRequest -BaseRef github/main`, `./scripts/Test-LineEndings.ps1`, `./scripts/Test-DocumentationLinks.ps1`, `python -B scripts/Test-DocumentationConsistency.py`, full portable/Windows/Android build & test suites, and deterministic secrets scan across all changed files
- [ ] T025 Complete independent cross-family review (`P1` + `P2`/`P3`), merge onto `main` (`Closes #137`), and verify GitHub CI (`quality.yml`) and SonarCloud quality gate on `main` with `0` OPEN or CONFIRMED Sonar issues (`SC-006`)

## Dependencies and Execution Order

- **Phase 1 (`T001`–`T006`, Slice 1)** establishes `ISolutionHistoryService`, `SolutionHistoryService`, and `SolutionSession` integration and precedes Phase 2 (`T007`–`T010`).
- **Phase 2 (`T007`–`T010`, Slice 2)** adds shell toolbar Undo/Redo controls and focus-safe `Ctrl+Z`/`Ctrl+Y` and precedes Phase 3A/3B.
- **Phase 3A (`T011`–`T014`)** and **Phase 3B (`T015`–`T018`)** integrate all remaining solution-editing pages and retire `EventManagerViewModel`'s local stack before Phase 4 (`T019`–`T022`).
- **Phase 4 (`T019`–`T022`, Slice 4)** integrates `TrackPlan` as the final v1 code slice and retires `TrackPlan.Editor/UndoRedoService.cs`.
- **Phase 5 (`T023`–`T025`, Slice 5)** updates documentation, deletes `plans/issue-137-solution-history.md`, runs final validation, and closes `#137`.
- Within every implementation slice, failing NUnit tests precede production edits (`T002`/`T003` before `T004`/`T005`; `T007` before `T008`/`T009`; `T011` before `T012`/`T013`; `T015` before `T016`/`T017`; `T019` before `T020`).
