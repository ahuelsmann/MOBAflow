# Implementation Plan: Shared Solution-Wide Undo/Redo Across All Pages

**Branch**: `docs/137-speckit-solution-undo-redo` | **Date**: 2026-12-03 | **Spec**: [spec.md](spec.md)

**GitHub Issue**: #137

**Spec Kit**: Required

**Status**: Draft — ready for sliced implementation

**Risk Class**: `H` (High — Slice 1 modifies `SolutionSession` runtime-refresh coordination via `IProjectRuntimeHost.UpdateAsync`/`ReplaceAsync` and carries the zero-Z21-hardware-commands guarantee; Slice 4 integrates `TrackPlan` editor history across `SharedUI`, `MOBAflow`, and `TrackPlan.Editor`)

**Input**: Feature specification from [`specs/025-solution-undo-redo/spec.md`](spec.md) and architectural boundaries in [`ADR-0001`](../../docs/developer/adr/ADR-0001-modularization-and-component-boundaries.md) §4 #9b.

## Summary

Introduce an in-house, zero-dependency `ISolutionHistoryService` / `SolutionHistoryService` (`SharedUI/Interface` + `SharedUI/Service`, `net10.0`) coordinated by `SolutionSession` (`SharedUI/Desktop/Service/SolutionSession.cs`) so every persisted edit to `solution.json` across all desktop pages shares a single bounded (`100`-step) Undo/Redo history. Deliver in five Master-Merge slices (`1`, `2`, `3A`/`3B`, `4`, `5`, each strictly `<= 25` files / `<= 400` changed lines): (1) core `ISolutionHistoryService` + `SolutionSession` property-change/lifecycle/runtime-isolation hooks + unit tests, (2) shell toolbar Undo/Redo buttons, step-description tooltips, missing-target banner, and focus-safe `Ctrl+Z`/`Ctrl+Y` shortcuts in `MainWindow`, (3) entity/collection page ViewModels (`3A`: `Solution`, `Z21Assignment`, `Locomotives`, `Wagons`, `Trains`, `Stations`, `Journeys` + `EntityTemplates.xaml` `LostFocus`; `3B`: `WorkflowLibrary`, `EventManager` local-stack removal, `SignalBox`, `Matrix`, `Timetable`), (4) `TrackPlan` editor integration (`TrackPlanEditorService`, `TrackPlanViewModel`, `TrackPlanSolutionBinder`, `TrackPlanPage`) retiring `TrackPlan.Editor/UndoRedoService<T>`, and (5) developer/user documentation, `plans/issue-137-solution-history.md` deletion, and final quality-gate closure of `#137`.

## Technical Context

**Language/Version**: .NET 10 / C# 14 (`global.json` SDK)

**Primary Dependencies**: Existing `CommunityToolkit.Mvvm`, `Microsoft.Extensions.Logging.Abstractions`, `System.Text.Json`. **Zero new NuGet packages** (binding COO decision #1: no `DefaultUnDo`, `GuiLabs.Undo`, or `Memento`).

**Storage/Protocols**:
- `solution.json` (`Domain/Solution.cs`, `CurrentSchemaVersion = 4`): unchanged; history is strictly in-memory per active solution session.
- `InPort` counters (`IInPortCounterStore` / `FileInPortCounterStore`): stored outside `solution.json` and strictly untouched by Undo/Redo.
- `UiSettings` / `AppSettings` / `LayoutPersistenceService`: excluded from Undo/Redo.

**Testing**: NUnit (`Test/SharedUI/`, `Test/TrackPlanRenderer/`, `Test/MOBAflow/`, `Test/Architecture/`), fake `ISolutionIoService`, fake `IProjectRuntimeHost` / `IZ21`, `WeakReference` memory-release checks, and Stryker.NET (`shared-ui` active lane).

**Target Platforms**: `SharedUI` (`net10.0`), `MOBAflow` (`net10.0-windows10.0.22621.0`), `TrackPlan.Editor` (`net10.0`), `Test` (`net10.0` + Windows). `MOBAsmart` and `MOBApi` remain unaffected by desktop editing history.

**Affected Layers**: `SharedUI/Interface`, `SharedUI/Service`, `SharedUI/Desktop/Service`, `SharedUI/Desktop/ViewModel`, `SharedUI/ViewModel`, `MOBAflow` (`Extensions`, `Service`, `View`, `Resources`, `Controls`, `ViewModel`), `TrackPlan.Editor`, `Test`, and `docs/`.

**Performance Goals**: O(1) bounded deque push/evict (`MaxCapacity = 100`), zero allocation/serialization on non-persistent UI property changes (`NonPersistentProperties`), and single deferred runtime refresh + single `SaveSolutionInternalAsync()` per Undo/Redo step.

**Data and API Effects**:
- Adds `ISolutionHistoryService` / `ISolutionHistoryScope` (`SharedUI/Interface/ISolutionHistoryService.cs`) and `SolutionHistoryService` (`SharedUI/Service/SolutionHistoryService.cs`), exposed on `ISolutionSession` (`ISolutionHistoryService History { get; }`) and registered in `MobaWinUiServiceCollectionExtensions`.
- Removes `EventManagerViewModel` private `_undo` / `_redo` stacks (Slice 3B) and `TrackPlan.Editor/UndoRedoService.cs` + its DI/constructor usage (Slice 4) cleanly without legacy shims.

**Scale/Scope**: Five Master-Merge slices (`1`, `2`, `3A`/`3B`, `4`, `5`; further sub-sliced if any delta approaches `25` files or `400` lines per `AGENTS.md`).

## Constitution Check

*GATE: Verified against `.specify/memory/constitution.md`, `AGENTS.md`, and `ADR-0001`.*

- [x] Layer and platform boundaries are preserved (`SharedUI/Interface` and `SharedUI/Service` stay in `SolutionArchitectureTests.neutralSharedUiFolders` with zero WinUI/MAUI types; `Domain` and `Backend` add zero UI/history dependencies).
- [x] EventBus UI-thread marshalling remains centralized in `UiThreadEventBusDecorator`.
- [x] Async save and runtime refresh (`SaveSolutionInternalAsync`, `_projectRuntimes.UpdateAsync` / `ReplaceAsync`) run cleanly without sync-over-async (`.Result` / `.Wait()`).
- [x] UI Undo/Redo commands bind through `MainWindowViewModel` / page ViewModels, expose explicit `AutomationProperties.Name` and `ToolTipService.ToolTip`, and honor `ThemeResource` across `Light`, `Dark`, and `HighContrast`.
- [x] All user-facing status/tooltip strings and code comments are English (ready for `#140` localization keys).
- [x] Competing local histories (`EventManagerViewModel`, `TrackPlan.Editor/UndoRedoService<T>`) are removed cleanly in Slices 3B and 4 without leaving compatibility shims.
- [x] Regression tests cover bounded 100-step eviction, GC reference release, coalescing, uncommitted scope rollback, missing-target skip-with-message, cross-page Undo/Redo, solution-load failure preservation, zero Z21 hardware sends, and `InPort` counter isolation.
- [x] Validation commands follow `AGENTS.md` across portable `net10.0`, Windows `net10.0-windows10.0.22621.0`, and Android `net10.0-android` targets.
- [x] Reuses `ISolutionSession` (`TrackChanges`, `SuppressAutoSave`, `SolutionReplacing`, `SolutionLoaded`, `SaveSolutionInternalAsync`), `IProjectRuntimeHost`, `TrainViewModel` / `LocomotiveViewModel` / `ProjectViewModel` wrappers, and `TrackPlanSolutionBinder`.
- [x] Both `spec.md` and `plan.md` reference `#137`.
- [x] Spec Kit artifacts live under `specs/025-solution-undo-redo/`; `plans/issue-137-solution-history.md` links here and is deleted upon `#137` completion.
- [x] Changed files pass local secrets scanning before commit.
- [x] SonarCloud runs exclusively via GitHub CI on `main` (`0` OPEN/CONFIRMED issues).

## Project Structure

### Documentation (this feature)

```text
specs/025-solution-undo-redo/
|-- spec.md
|-- plan.md
|-- quickstart.md
`-- tasks.md
```

### Source Code Layout

```text
SharedUI/
|-- Interface/
|   |-- ISolutionHistoryService.cs           # Bounded history contract, ISolutionHistoryScope, StatusMessage, HistoryChanged
|   `-- ISolutionSession.cs                  # Exposes ISolutionHistoryService History { get; }
|-- Service/
|   `-- SolutionHistoryService.cs            # In-house 100-step circular/deque journal, coalescing, skip-missing-target
`-- Desktop/
    |-- Service/
    |   |-- SolutionSession.cs               # Property-change capture, SuppressAutoSave/IsApplyingHistory coordination, lifecycle clear
    |   `-- TrackPlanEditorService.cs        # Slice 4: records TrackPlan commands into ISolutionHistoryService (retires UndoRedoService<T>)
    `-- ViewModel/
        |-- MainWindowViewModel.History.cs   # Slice 2: UndoCommand, RedoCommand, UndoTooltip/RedoTooltip, HistoryStatusMessage, shortcut + commit entry points
        |-- ../Service/SolutionShortcutGuard.cs          # Slice 2: platform-neutral "focused element owns Ctrl+Z" check
        |-- ../Service/SolutionHistoryCommandRunner.cs   # Slice 2: AggregateException-safe Undo/Redo (reused by EventManager in 3B1)
        |-- EventManagerViewModel.cs         # Slice 3B: removes private _undo/_redo JSON stacks; delegates to ISolutionHistoryService
        |-- TrackPlanViewModel.cs            # Slice 4: delegates Undo/Redo/CanUndo/CanRedo to shared history
        `-- {SolutionPage,Z21Assignment,LocomotivesPage,LocomotiveManagement,WagonsPage,TrainsPage,StationsPage,JourneysPage,WorkflowLibrary,SignalBox*,TimetablePage}ViewModel.cs

MOBAflow/
|-- Extensions/MobaWinUiServiceCollectionExtensions.cs  # Registers SolutionHistoryService; removes UndoRedoService<T> in Slice 4
|-- Resources/EntityTemplates.xaml                       # Slice 3A: StationTemplate Name LostFocus alignment
|-- Controls/Matrix/View5x5.xaml                         # Slice 3B: Matrix Name LostFocus alignment
|-- Service/TrackPlanSolutionBinder.cs                   # Slice 4: mirrors Undo/Redo TrackPlan restorations to Project.TrackPlan
`-- View/
    |-- MainWindow.xaml(.cs)  # Slice 2: Undo/Redo AppBarButtons + accelerators, Polite history InfoBar, Narrator announcement, focus commit
    |-- EventManagerPage.xaml                # Slice 3B: binds Undo/Redo buttons to shared history
    `-- TrackPlanPage.xaml(.cs)              # Slice 4: delegates toolbar/accelerators to shared history without double-execution

TrackPlan.Editor/
`-- UndoRedoService.cs                       # Slice 4: retired once TrackPlanEditorService uses ISolutionHistoryService

Test/
|-- SharedUI/
|   |-- SolutionHistoryServiceTests.cs       # Slice 1: bounded 100-step, GC, coalescing, nested scopes, rollback, missing-target skip
|   |-- SolutionSessionHistoryTests.cs       # Slice 1: lifecycle, load failure, zero Z21 commands, InPort counter isolation
|   |-- MainWindowViewModelHistoryTests.cs   # Slice 2: shell commands, tooltips, AggregateException, shortcut wiring, text-edit commit
|   |-- SolutionShortcutGuardTests.cs        # Slice 2: text inputs keep Ctrl+Z
|   |-- SolutionSessionHistoryTests.Z21Scope.cs  # Slice 2: Z21 assign is one step
|   |-- EventManagerEventPlanTests.cs        # Slice 3B: cross-journey/cross-page Undo/Redo without local stack
|   `-- MultiPageUndoRedoAcceptanceTests.cs  # Slice 3B/4: Locomotive -> Journey -> EventManager -> TrackPlan end-to-end
|-- TrackPlanRenderer/
|   `-- TrackLayoutArchitectureTests*.cs     # Slice 4: updated for shared history integration
`-- Architecture/
    |-- AccessibleNameArchitectureTests.cs   # existing generic button-name scan covers the new buttons
    `-- MainWindowHistoryXamlTests.cs        # Slice 2: names, help text, icons, accelerators, polite InfoBar
```

### Key Design Decisions

1. **In-House Hybrid Journal & Command Scope Architecture (`ISolutionHistoryService`)**:
   - **Why hybrid**: Pure hand-written commands would duplicate boilerplate for simple properties on `TrackChanges`-attached wrappers, while whole-`Solution` JSON snapshots break object/selection identity and risk clobbering state. Recording property changes on `TrackChanges`-attached wrappers (`ProjectViewModel`, `LocomotiveViewModel`, `TrainViewModel`, `WorkflowViewModel`, `JourneyViewModel`, `StationViewModel`, `WagonViewModel`) uses a per-wrapper `ConditionalWeakTable<object, Dictionary<string, object?>>` previous-value snapshot initialized on attach and refreshed on change/replay. Direct-save and non-`TrackChanges` editing paths (`SolutionPageViewModel`, `Z21AssignmentViewModel`, `LocomotiveManagementViewModel`, `WorkflowLibraryViewModel`, `SignalBoxPageViewModel`, `TimetablePageViewModel`, `MatrixPageViewModel`, `EventManagerViewModel`, `TrackPlanEditorService`) do not flow through `TrackChanges` and MUST record changes through explicit `BeginScope(description)` / `Record(...)` scopes, which also wrap structural collection mutations (add, remove, duplicate, reorder, city import, Z21 assign, `TrackPlanDocument` commands) into single atomic steps.
   - **Bounded 100-step eviction & reference release**: `SolutionHistoryService` stores at most `100` undo steps (`MaxCapacity = 100`) in a two-ended deque/ring. Evicting the oldest undo entry, discarding the redo stack on new user edit, or calling `Clear()` explicitly clears entry references so closures and large objects (`MatrixImage`, `TrackPlanDocument`) are garbage-collected (`WeakReference` test).
   - **Text-edit coalescing (`CoalesceKey`) + `LostFocus`**: Persisted `TextBox` fields (`EntityTemplates.xaml` `StationTemplate`, `View5x5.xaml`, `EventManagerPage.xaml` `CountText`) commit on `LostFocus` / explicit commit (`CommitCountCommand`) rather than `PropertyChanged`, and consecutive property entries with matching `CoalesceKey` (e.g., `(owner, propertyName)`) merge cleanly when unsealed, sealing automatically when any different property, scope, navigation, or `CommitActiveCoalescing()` runs.

2. **`SolutionSession` Replay, Auto-Save & Runtime Safety Sequence**:
   - **Guard ordering**: `Undo()` / `Redo()` sets `IsApplyingHistory = true` (inside `try { ... } finally { ... }`) and enters `SuppressAutoSave()` on `SolutionSession` during replay so nested `PropertyChanged` notifications never record duplicate history entries or trigger intermediate auto-saves.
   - **Deterministic post-replay finalization**: Once replay completes on the UI thread, `SolutionSession` refreshes affected runtime snapshots (`_projectRuntimes.UpdateAsync(project.Model)` or `ReplaceAsync` when `Z21IpAddress`/`Z21Port` changed) without sending any Z21 hardware commands or firing workflow actions, notifies `ModelChanged` once, and invokes one `SaveSolutionInternalAsync()` (or keeps `HasUnsavedChanges = true` cleanly when unsaved).
   - **Lifecycle boundaries**: `SolutionReplacing` (triggered by successful load or `NewSolutionAsync`) clears `ISolutionHistoryService`. Failed `LoadSolutionFromPathAsync` / cancelled `NewSolutionAsync` / cancelled file pickers never invoke `SolutionReplacing` and preserve both the current solution and its entire history.

3. **Focus-Safe `Ctrl+Z` / `Ctrl+Y` & Accessible Toolbar UI (`MainWindow`)**:
   - **TextBox isolation**: Because `SharedUI/Desktop/Service/` remains free of WinUI framework types, `MainWindow` code-behind inspects `FocusManager.GetFocusedElement(XamlRoot)` to classify whether focus is inside a text-editing control (`TextBox`, `NumberBox`, `PasswordBox`, `RichEditBox`) and passes that neutral boolean/enum flag to `SolutionShortcutGuard.ShouldHandleGlobalHistoryShortcut(...)` in `SharedUI/Desktop/Service/`, skipping global Undo/Redo whenever text input has focus.
   - **Shell Toolbar & Notifications**: Add Undo and Redo `AppBarButton`s to `MainWindow.xaml` `CommandBar` with explicit `AutomationProperties.Name`, dynamic step-description tooltips (`"Undo: {Description}"`), and a dedicated closable `Polite` `InfoBar` (separate from the `Assertive` Z21 Fail-Safe `OperatingStateInfoBar`) to show `StatusMessage` when an undo/redo step is skipped due to a missing target.

4. **Slice Breakdown (Master-Merge Rule: `<= 25` files / `<= 400` lines each)**:
   - **Slice 1 — Core `ISolutionHistoryService` & `SolutionSession` Integration (`Risk H`)**: Implement `ISolutionHistoryService`, `SolutionHistoryService` (100-step bound, coalescing, nested scopes, rollback on uncommitted dispose, skip-and-discard missing target + message, reference clearing), integrate with `SolutionSession` (`ConditionalWeakTable` property snapshots on `TrackChanges`-attached wrappers, runtime refresh via `IProjectRuntimeHost.UpdateAsync`/`ReplaceAsync`, zero hardware commands) + DI (`MobaWinUiServiceCollectionExtensions`, `TestSolutionSessions`), and add `SolutionHistoryServiceTests` + `SolutionSessionHistoryTests`.
   - **Slice 2 — Shell Commands, Focus-Safe Shortcuts & Toolbar UI (`Risk M`)**: Add `UndoCommand` / `RedoCommand` / tooltips / `HistoryStatusMessage` to `MainWindowViewModel`, add `SolutionShortcutGuard`, add Undo/Redo `AppBarButton`s + closable `Polite` history `InfoBar` + `Ctrl+Z`/`Ctrl+Y` handling in `MainWindow.xaml(.cs)`, and add `MainWindowViewModelHistoryTests` + `AccessibleNameArchitectureTests` assertions.
   - **Slice 2 decisions (implemented)**: (a) Accelerators live on `RootGrid` (`Ctrl+Z`; `Ctrl+Y` and `Ctrl+Shift+Z` for Redo), never on the buttons: on an invokable control `Handled = false` makes WinUI invoke the button, which would run Undo/Redo from inside a text box. The buttons only show the hint through `KeyboardAcceleratorTextOverride`, which also keeps the shortcut visible in the overflow menu. The `Invoked` handler sets `Handled` from `MainWindowViewModel.TryHandleHistoryShortcut` with the focused element (`false` only when yielding; an empty history still swallows the key); a `TextBox`, `NumberBox`, `PasswordBox`, `RichEditBox` or `AutoSuggestBox` (matched by type name along the base chain, so SharedUI stays free of WinUI types) leaves `Handled = false` and keeps its native text undo. (b) Text commit: `FocusManager.GotFocus` / `LostFocus` and Enter call `CommitCoalescing()` when a text input is involved; both directions are used because the binding update and the focus event are not ordered. This covers all text inputs app-wide without touching each XAML template, so FR-006 template edits in 3A/3B only change binding triggers. (c) The tooltip and `AutomationProperties.HelpText` carry the step description ("Undo: Edit Name"); `AutomationProperties.Name` stays the stable "Undo"/"Redo". (d) Narrator: success is announced with `RaiseNotificationEvent(ActionCompleted)`; a skipped or failed step is announced once, by the `Polite` `InfoBar` only. (e) Z21 assign is wrapped in `BeginScope("Assign Z21")` (one step). (f) `EventManagerViewModel` has no shared-history call yet (private stack), so its `AggregateException` handling moves to 3B1 together with the delegation; it reuses `SolutionHistoryCommandRunner`. (g) Known gap until 3A: step descriptions are "Edit <PropertyName>" without the entity name.
   - **Slice 3 (`3A0`, `3A1`, `3A2`, `3B1`, `3B2`) — Page ViewModels & Event Manager Unification (`Risk M`)**: see the revised delivery plan in `spec.md` (coverage audit of 2026-12-05); each sub-slice stays `<= 400` lines / `<= 25` files. Original scope:
     - `3A`: Wire compound `BeginScope` / explicit `Record` transactions and wrapper refresh into `SolutionPageViewModel`, `Z21AssignmentViewModel`, `LocomotivesPageViewModel`, `LocomotiveManagementViewModel`, `WagonsPageViewModel`, `TrainsPageViewModel`, `StationsPageViewModel`, `JourneysPageViewModel`, and align `EntityTemplates.xaml` (`StationTemplate` `LostFocus`), with page Undo/Redo unit tests.
     - `3B`: Wire explicit `BeginScope` / `Record` transactions into `WorkflowLibraryViewModel`, `SignalBox*ViewModel`, `MatrixPageViewModel` (`View5x5.xaml` `LostFocus`), `TimetablePageViewModel`, **remove `EventManagerViewModel`'s private `_undo`/`_redo` JSON stacks**, bind `EventManagerPage.xaml` Undo/Redo to shared history, and add cross-page `EventManagerEventPlanTests` + `MultiPageUndoRedoAcceptanceTests`.
   - **Slice 4 — `TrackPlan` Editor Integration (`Risk H`)**: Integrate `TrackPlanEditorService`, `TrackPlanViewModel`, `TrackPlanSolutionBinder`, and `TrackPlanPage.xaml(.cs)` with `ISolutionHistoryService`; retire `TrackPlan.Editor/UndoRedoService.cs` and update `MobaWinUiServiceCollectionExtensions` + `Test/TrackPlanRenderer/TrackLayoutArchitectureTests*.cs`; extend `MultiPageUndoRedoAcceptanceTests` with `TrackPlan` steps.
   - **Slice 5 — Docs, Governance Cleanup & Closure (`Risk L`)**: Update `docs/developer/ARCHITECTURE.md`, `docs/developer/PROJECT-REFERENCE.md`, and `docs/wiki/MOBAFLOW-USER-GUIDE.md`, delete `plans/issue-137-solution-history.md`, run full validation suites, and merge with `Closes #137`.

## Validation Strategy

- **Automated tests**:
  - `Test/SharedUI/SolutionHistoryServiceTests.cs` (bounded 100-step eviction, `WeakReference` GC release, coalescing, nested scopes, uncommitted scope rollback, reentrant guard, missing-target skip + status message).
  - `Test/SharedUI/SolutionSessionHistoryTests.cs` (solution load/new clear vs load failure/cancel preservation, project/journey switch preservation, single auto-save on replay, zero Z21 sends via fake `IZ21` / `IProjectRuntimeHost`, persistent `InPort` counter isolation via `FileInPortCounterStore`).
  - `Test/SharedUI/MainWindowViewModelHistoryTests.cs` & `Test/Architecture/AccessibleNameArchitectureTests.cs` (`TextBox` focus guard, toolbar buttons & accessible names).
  - `Test/SharedUI/EventManagerEventPlanTests.cs`, page tests, `Test/SharedUI/MultiPageUndoRedoAcceptanceTests.cs`, and `Test/TrackPlanRenderer/TrackLayoutArchitectureTests*.cs`.
- **Builds**:
  - `dotnet build SharedUI/SharedUI.csproj -c Release -p:MobaAnalyzerGate=true`
  - `dotnet build TrackPlan.Editor/TrackPlan.Editor.csproj -c Release -p:MobaAnalyzerGate=true`
  - `dotnet build MOBAflow/MOBAflow.csproj -c FastDebug -p:BuildMOBApiDependency=false -p:CopyMOBApiToOutput=false`
  - `dotnet build MOBAsmart/MOBAsmart.csproj -f net10.0-android -c FastDebug`
- **Regression & mutation checks**:
  - `dotnet test Test/Test.csproj -p:TargetFrameworks=net10.0 -f net10.0`
  - `dotnet test Test/Test.csproj -f net10.0-windows10.0.22621.0`
  - `./scripts/Test-AnalyzerBaseline.ps1`, `./scripts/Test-MutationLaneCoverage.ps1`, and affected Stryker lane (`shared-ui`).
- **Manual checks (only with explicit user launch approval)**:
  - Verify `MainWindow` Undo/Redo buttons & dynamic tooltips, `Ctrl+Z`/`Ctrl+Y` inside vs outside `TextBox`, Light/Dark/HighContrast rendering, and TrackPlan drag/undo in `MOBAflow.exe`.
- **Secrets & Doc gates**:
  - Deterministic secrets scan, `./scripts/Test-LineEndings.ps1`, `./scripts/Test-DocumentationLinks.ps1`, `python -B scripts/Test-DocumentationConsistency.py`, and `./scripts/Test-SpecKitGovernance.ps1`.
- **Sonar gates**:
  - Post-merge GitHub CI (`quality.yml`) and SonarCloud `branch=main` verified at `0` OPEN/CONFIRMED issues.
- **Issue traceability**: Slices use `Refs #137` until Slice 5 deletes `plans/issue-137-solution-history.md` and merges with `Closes #137`.

## Complexity Tracking

No Constitution Check violations. Keeping `ISolutionHistoryService` / `SolutionHistoryService` inside existing `SharedUI` (`Interface/` + `Service/`) avoids creating a new `.csproj`, adds zero NuGet dependencies, and follows `ADR-0001` §4 #9b cleanly.
