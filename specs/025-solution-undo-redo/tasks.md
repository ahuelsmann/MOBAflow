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

- [ ] T007 [P] [US2] Add failing unit tests in `Test/SharedUI/MainWindowViewModelHistoryTests.cs` and update `Test/Architecture/AccessibleNameArchitectureTests.cs` to verify shell `UndoCommand`/`RedoCommand`/`CanUndo`/`CanRedo`, step-description tooltips, `HistoryStatusMessage` display/dismissal, `SolutionShortcutGuard` yielding to `TextBox`/`NumberBox`/`PasswordBox`/`RichEditBox` focus, and explicit `AutomationProperties.Name` on shell Undo/Redo toolbar buttons (`FR-007`, `FR-008`)
- [ ] T008 [US1] [US2] Implement `SharedUI/Desktop/Service/SolutionShortcutGuard.cs` and add `UndoCommand`, `RedoCommand`, `CanUndo`, `CanRedo`, `UndoTooltip`, `RedoTooltip`, `HistoryStatusMessage`, and `DismissHistoryStatusCommand` to `SharedUI/Desktop/ViewModel/MainWindowViewModel.cs` (`FR-007`, `FR-008`)
- [ ] T009 [US1] [US2] Update `MOBAflow/View/MainWindow.xaml` and `MOBAflow/View/MainWindow.xaml.cs` with Undo/Redo `AppBarButton`s in the top `CommandBar`, a closable `Polite` history `InfoBar` for skipped-target messages, and focus-guarded `Ctrl+Z`/`Ctrl+Y` shortcut handling (`FR-007`, `FR-008`)
- [ ] T010 Validate Slice 2 by running portable `net10.0` tests (`MainWindowViewModelHistoryTests`, `AccessibleNameArchitectureTests`), Windows `net10.0-windows10.0.22621.0` tests, and `MOBAflow` FastDebug compile (`Refs #137`, `SC-004`, `SC-006`)

**Slice 2 requirements from the slice 1 reviews**: `UndoCommand`/`RedoCommand` and `EventManagerViewModel` must catch `AggregateException` from `Undo()`/`Redo()` (the history is consistent afterwards and `StatusMessage` is set); FR-006 text inputs must call `ISolutionHistoryService.CommitCoalescing()` on commit; a Z21 assign (IP, port, serial) is still three separate undo steps until slice 3A wraps it in `BeginScope` (FR-012).

**Checkpoint**: Slice 2 merges cleanly (`Refs #137`, `<= 25` files / `<= 400` lines) with accessible shell Undo/Redo buttons, dynamic tooltips, and TextBox-safe `Ctrl+Z`/`Ctrl+Y`.

---

## Phase 3A: Rolling Stock, Trains, Stations, Journeys & Project Properties (Slice 3A)

- [ ] T011 [P] [US1] [US2] Add failing unit tests in `Test/SharedUI/RollingStockAndJourneyHistoryTests.cs` covering compound `AddProject`/`RemoveProject`, `Z21AssignmentViewModel`, `LocomotivesPage` (add/delete/duplicate/photo/whistle rules), `WagonsPage`, `TrainsPage` (consist add/remove/reorder), `StationsPage` (station/platform add/delete), `JourneysPage` (stop add/delete/reorder/city add), and `LostFocus` text-edit commit (`FR-006`, `FR-012`)
- [ ] T012 [US1] [US2] Wire atomic `BeginScope` transactions and wrapper/selection synchronization across `SolutionPageViewModel`, `Z21AssignmentViewModel`, `LocomotivesPageViewModel`, `LocomotiveManagementViewModel`, and `WagonsPageViewModel` (`FR-012`)
- [ ] T013 [US1] [US2] Wire atomic `BeginScope` transactions and wrapper/selection synchronization across `TrainsPageViewModel`, `StationsPageViewModel`, and `JourneysPageViewModel`, and update `MOBAflow/Resources/EntityTemplates.xaml` (`StationTemplate` `Name` binding) to commit on `LostFocus` (`FR-006`, `FR-012`)
- [ ] T014 Validate Slice 3A by running affected portable `net10.0` and Windows `net10.0-windows10.0.22621.0` tests plus `MOBAflow` FastDebug build (`Refs #137`, `SC-001`, `SC-004`)

**Checkpoint**: Slice 3A merges cleanly (`Refs #137`, `<= 25` files / `<= 400` lines) with all rolling-stock, train, station, journey, and project edits unified under `ISolutionHistoryService`.

---

## Phase 3B: Workflows, Event Manager Unification, Signal Box, Matrix & Timetable (Slice 3B)

- [ ] T015 [P] [US1] [US3] Extend `Test/SharedUI/EventManagerEventPlanTests.cs` and add failing `Test/SharedUI/MultiPageUndoRedoAcceptanceTests.cs` (portable `net10.0`) covering cross-page Undo/Redo across `Locomotives`, `Journeys`, `EventManager` (retaining history across `SelectedJourney` switches), `WorkflowLibrary`, `SignalBox`, and `Timetable`, plus Windows-target `MatrixPageViewModel` history tests (`FR-012`, `FR-013`, `SC-001`)
- [ ] T016 [US3] Remove private `_undo`/`_redo` JSON stacks from `SharedUI/Desktop/ViewModel/EventManagerViewModel.cs`, delegate `EventManagerViewModel` and `MOBAflow/View/EventManagerPage.xaml` Undo/Redo commands to `ISolutionHistoryService`, and preserve `CountText` commit-on-lost-focus/Enter behavior (`FR-006`, `FR-013`)
- [ ] T017 [US1] [US2] Wire `BeginScope` and shared history synchronization into `WorkflowLibraryViewModel`, `SignalBoxPageViewModel` / `SignalBoxPlanViewModel` / `SignalBoxPropertiesViewModel`, `MatrixPageViewModel` (aligning `MOBAflow/Controls/Matrix/View5x5.xaml` `Name` to `LostFocus`), and `TimetablePageViewModel` (definitions and policy only, excluding runtime arrival projections) (`FR-006`, `FR-010`, `FR-012`)
- [ ] T018 Validate Slice 3B by running `EventManagerEventPlanTests`, `MultiPageUndoRedoAcceptanceTests`, `WorkflowLibraryViewModelTests`, `SignalBoxPageViewModelTests`, `TimetablePageViewModelTests`, and Windows `net10.0-windows10.0.22621.0` tests (`Refs #137`, `SC-001`, `SC-006`)

**Checkpoint**: Slice 3B merges cleanly (`Refs #137`, `<= 25` files / `<= 400` lines) with `EventManagerViewModel`'s private history stack deleted and cross-page Undo/Redo verified.

---

## Phase 4: `TrackPlan` Editor Integration — Final Code Slice (Slice 4)

- [ ] T019 [P] [US3] Add failing tests in `Test/TrackPlanRenderer/` and extend `Test/SharedUI/MultiPageUndoRedoAcceptanceTests.cs` verifying `TrackPlanEditorService` mutations (place, grouped move/drag gesture, rotate, disconnect, delete, feedback InPort assign) participate in `ISolutionHistoryService` alongside Locomotive/Journey/EventManager edits, and update `Test/TrackPlanRenderer/TrackLayoutArchitectureTests*.cs` for `UndoRedoService<T>` retirement (`FR-014`, `FR-015`)
- [ ] T020 [US3] Integrate `TrackPlanEditorService`, `TrackPlanViewModel`, `MOBAflow/Service/TrackPlanSolutionBinder.cs`, and `MOBAflow/View/TrackPlanPage.xaml(.cs)` with `ISolutionHistoryService` (ensuring focus-safe `Ctrl+Z`/`Ctrl+Y` without double execution with `MainWindow`), and remove `TrackPlan.Editor/UndoRedoService.cs` and its DI registration in `MobaWinUiServiceCollectionExtensions.cs` (`FR-008`, `FR-014`)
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
