# Feature Specification: Shared Solution-Wide Undo/Redo Across All Pages

**Feature Directory**: `025-solution-undo-redo`

**Source Issue**: #137

**Created**: 2026-12-03

**Status**: Draft — ready for sliced implementation

**Spec Kit**: Required

**Input**: Unify all editable `solution.json` data across `MOBAflow` pages under one bounded, transactional, in-house Undo/Redo history service (`ISolutionHistoryService`) owned by `SolutionSession`, retiring the isolated `EventManagerViewModel` and `TrackPlan.Editor` stacks while keeping runtime `InPort` counters, Z21 hardware commands, live train control, and application/UI settings strictly out of history. Incorporates the maintainer's binding COO decisions of 2026-11-23 on `#137` and supersedes pre-`RF-23`/`RF-24` assumptions in `plans/issue-137-solution-history.md`.

## Governance and Traceability *(mandatory)*

**GitHub Issue**: #137

**Related Work**:
- [#33](https://github.com/ahuelsmann/MOBAflow/issues/33): Vehicle maintenance tracking (`VehicleUsage`) — closed; `VehicleUsage` was removed in `004-remove-maintenance` and MUST NOT be reintroduced.
- [#130](https://github.com/ahuelsmann/MOBAflow/issues/130): Event Manager density and Workflow 2.0 authoring (closed 2026-11-16; its local `EventManagerViewModel` JSON history is folded into `#137`).
- [#139](https://github.com/ahuelsmann/MOBAflow/issues/139) / [`specs/006-persistent-inport-counters`](../006-persistent-inport-counters/spec.md): Persistent per-project `InPort` runtime counters stored outside `solution.json` and excluded from Undo/Redo.
- [#191](https://github.com/ahuelsmann/MOBAflow/issues/191) (`RF-23`) / [`specs/008-project-runtimes`](../008-project-runtimes/spec.md): Per-project `IProjectRuntimeHost` boundary (completed and closed on `main`).
- [#219](https://github.com/ahuelsmann/MOBAflow/issues/219) (`RF-24`): Page extraction and shell decoupling (`SolutionSession`, `LocomotivesPageViewModel`, `WagonsPageViewModel`, `TrainsPageViewModel`, `StationsPageViewModel`, `JourneysPageViewModel`, `WorkflowLibraryViewModel`, `EventManagerViewModel`, `SignalBoxPageViewModel`, `TimetablePageViewModel`; completed and closed on `main`).
- [#304](https://github.com/ahuelsmann/MOBAflow/issues/304) / [`specs/016-solution-save-concurrency`](../016-solution-save-concurrency/spec.md): Serialized snapshot save pipeline in `SolutionSession`.
- [#141](https://github.com/ahuelsmann/MOBAflow/issues/141) / [ADR-0001](../../docs/developer/adr/ADR-0001-modularization-and-component-boundaries.md): Section 4 #9b (`ISolutionHistoryService` inside `SharedUI` coordinated with `SolutionSession`).

**Affected Platforms**: `SharedUI` (`SharedUI/Interface/ISolutionHistoryService.cs`, `SharedUI/Service/SolutionHistoryService.cs`, `SharedUI/Desktop/Service/`, `SharedUI/Desktop/ViewModel/`, `SharedUI/ViewModel/`), `MOBAflow` (main toolbar, global `Ctrl+Z`/`Ctrl+Y` focus-aware accelerators, `EntityTemplates.xaml`, `View5x5.xaml`, `EventManagerPage.xaml`, `TrackPlanPage.xaml(.cs)`, `TrackPlanSolutionBinder.cs`, `MatrixPageViewModel.cs`), `TrackPlan.Editor` (retire `UndoRedoService<T>` in Slice 4), and `Test`. `Domain`, `Contracts`, `Common`, `Backend`, `MOBApi`, and `MOBAsmart` require zero history-library dependencies; `MOBAsmart` remains a remote runtime controller without desktop solution editing.

**Binding Maintainer Decisions (COO, 2026-11-23 on `#137`)**:
1. **In-house implementation, zero external dependency**: Build `ISolutionHistoryService` / `SolutionHistoryService` in-house inside `SharedUI` (`net10.0`) with zero new NuGet packages (`DefaultUnDo`, `GuiLabs.Undo`, and `Memento` are explicitly rejected).
2. **`TrackPlan` included in v1 as the final code slice**: Integrate `TrackPlanEditorService` / `TrackPlanPage` into the shared history in Slice 4, retiring `TrackPlan.Editor/UndoRedoService<T>`.
3. **Text edits count as one step per commit / lost focus**: Persisted text properties commit once on `LostFocus` / explicit `Commit` (or coalesce per active edit token) rather than pushing one history step per keystroke.
4. **Missing undo/redo target skipped with a message**: If an undo or redo step targets an entity or container that no longer exists, skip the invalid step safely without corrupting model state and show a concise user-facing status message.
5. **Bounded history limit = 100 steps**: Keep at most `100` undoable steps per loaded solution, evicting oldest entries and clearing references to released objects immediately.
6. **`Ctrl+Z` / `Ctrl+Y` inside a focused text input only affects that text box**: Global `Ctrl+Z` / `Ctrl+Y` shortcuts MUST NOT execute solution-level Undo/Redo while focus is inside a `TextBox` (or `NumberBox` / `PasswordBox` / `RichEditBox`), preventing double-undo.
7. **Undo/Redo covers the ENTIRE `solution.json` (maintainer, 2026-12-05)**: "Please remember the shared Undo/Redo buttons in our command bar. The undo/redo system must cover changes to the ENTIRE solution.json." Every user edit of persisted content (property edits, add/remove/reorder of collection items, track-plan and signal-box edits) MUST be undoable through the shared history and the command-bar buttons; an edit surface that is not recorded is a defect, not an accepted gap. The coverage audit of 2026-12-05 (below) found that the Slice 1 mechanism records only property edits on the *selected* wrapper, so Slices 3A0-4 are required to reach the whole document (`FR-016`, `FR-017`).

**Out of Scope**:
- Persisting Undo/Redo history across application restarts or inside `solution.json` (history is in-memory per active `SolutionSession` only).
- Adding a visual Undo/Redo history dropdown list beyond one-step Undo/Redo buttons with descriptive labels/tooltips in v1.
- Undo/Redo for runtime state (`InPort` counters, live Z21 connection or track power, train speeds/functions, active journeys, `Monitor` logs, `Recorder` sessions) or application/UI settings (`AppSettings`, `UiSettings`, `LayoutSettings` in `appsettings.json` / `layout.json`).
- Desktop photo file deletion/restoration on disk (`PhotoStorageService` files are not deleted by history undo; photo path properties on `Locomotive`/`Wagon` restore cleanly when the file remains on disk).
- Reintroducing `VehicleUsage` ([#33](https://github.com/ahuelsmann/MOBAflow/issues/33), removed in `004-remove-maintenance`) or `Workflow 2.0` graph models (`#130`).

**Sensitive Data**: None. History operates strictly on in-memory `solution.json` model definitions and never records credentials, tokens, or hardware keys.

**Data and API Effects**:
- `Domain/Solution.cs` / `Solution.CurrentSchemaVersion`: Zero schema changes (`solution.json` format remains unchanged).
- `SharedUI/Interface/`: Adds `ISolutionHistoryService`, `HistoryRecordResult`, and `ISolutionHistoryScope` (or `IDisposable` transaction scope with `Complete()` / rollback-on-dispose) and exposes `ISolutionHistoryService History { get; }` (or coordinates via constructor DI) on `ISolutionSession`.
- `SharedUI/Service/`: Adds `SolutionHistoryService` (bounded 100-step in-house command/change-entry journal).
- `SharedUI/Desktop/ViewModel/EventManagerViewModel.cs` (Slice 3B) & `TrackPlan.Editor/UndoRedoService.cs` + `TrackPlanEditorService.cs` (Slice 4): Competing local undo/redo stacks are removed cleanly without legacy shims.

## Complete Solution Coverage & Exclusion Matrix

Every persisted `solution.json` surface in `Domain/Solution.cs` and `Domain/Project.cs` is assigned to a specific slice; every runtime/host-only surface is explicitly excluded:

| Surface / Entity | Model / ViewModel Seam | History Operations Covered | Target Slice |
| --- | --- | --- | --- |
| Solution name & Projects | `SolutionSession`, `SolutionViewModel`, `SolutionPageViewModel` | Solution name edit; `AddProject`, `RemoveProject` (single undoable step restoring `Project.Id` & contents) | Slice 1, 3A |
| Project & Z21 assignment | `ProjectViewModel`, `Z21AssignmentViewModel` | Project `Name`, `Z21IpAddress`/`Z21Port`/`Z21SerialNumber` grouped assignment & removal | Slice 1, 3A |
| Locomotives & Whistle Rules | `LocomotivesPageViewModel`, `LocomotiveViewModel`, `LocomotiveManagementViewModel` | Property edits (on commit/lost-focus), add, delete, duplicate, photo path assignment, function symbols/colors/labels, `LocomotiveWhistleRules` add/delete/edit | Slice 1, 3A |
| Passenger & Goods Wagons | `WagonsPageViewModel`, `PassengerWagonViewModel`, `GoodsWagonViewModel` | Property edits, add, delete, photo path assignment | Slice 1, 3A |
| Trains & Consists | `TrainsPageViewModel`, `TrainViewModel`, `VehicleItemViewModel` | Train property edits, add/delete train, add/remove/reorder consist vehicles | Slice 1, 3A |
| Stations & Platforms | `StationsPageViewModel`, `StationViewModel`, `PlatformViewModel` | Station & platform property edits, add/delete stations & platforms | Slice 1, 3A |
| Journeys & Stops | `JourneysPageViewModel`, `JourneyViewModel`, `CityViewModel` | Journey property edits, add/delete/reorder stops, add station from city library | Slice 1, 3A |
| Workflows & Actions | `WorkflowLibraryViewModel`, `WorkflowViewModel`, `WorkflowActionViewModel` | Create/duplicate/delete workflow, add/delete/reorder/edit actions and payloads, auto-layout node coordinates | Slice 1, 3B |
| Event Manager (`JourneyEventPlan`) | `EventManagerViewModel`, `JourneyEventViewModel` | Add, delete, duplicate, reorder/drag-drop, workflow/stop assignment, enabled/InPort/count commit (`CountText`); private `_undo`/`_redo` removed | Slice 3B |
| Signal Box (`SignalBoxPlan`) | `SignalBoxPageViewModel`, `SignalBoxPlanViewModel`, `SignalBoxPropertiesViewModel` | Add/delete/move/edit `SbElement` definitions and properties (`Grid`, addresses, signal articles); runtime aspect commands excluded | Slice 3B |
| Matrices (`5x5`) | `MatrixPageViewModel`, `ViewModel5x5` | Add, delete, rename (`LostFocus`), LED pixel/color definition edits | Slice 3B |
| Timetable Definitions & Policy | `TimetablePageViewModel`, `TimetableService`, `TimetablePolicy` | Persisted service/call definition & policy edits; runtime arrival/delay projections excluded | Slice 3B |
| Track Plan (`TrackPlanDocument`) | `TrackPlanEditorService`, `TrackPlanViewModel`, `TrackPlanSolutionBinder` | Place, drag-move gesture (grouped), snap, rotate, disconnect, delete, assign feedback InPort; `UndoRedoService<T>` retired | Slice 4 |
| Interlocking definition (`Project.Interlocking`: turnouts, signals, blocks, connections, bindings) | none today (read-only view in `InterlockingControlViewModel`; no editor writes it) | No user edit path exists. Any editor added later MUST record through `ISolutionHistoryService` (`FR-016`); the coverage guard (`FR-017`) fails until it is registered | Guard in Slice 5; editor slice TBD |
| *Excluded: Runtime Counters* | `InPortCounterService`, `FileInPortCounterStore` | Never recorded, never altered by Undo/Redo (`#139`) | Excluded |
| *Excluded: Live Operations & Hardware* | `TrainControlViewModel`, `IMobaRuntime`, `IZ21`, `ActionExecutor` | Live speeds, DCC/Z21 sends, workflow execution, signal aspects, diagnostics, recorder/monitor | Excluded |
| *Excluded: App & UI Preferences* | `AppSettings`, `UiSettings`, `LayoutPersistenceService`, View state | Theme, language (`#140`), panel widths/expansion, `IsSelected`, `SearchText`, `FilterText` | Excluded |

### Coverage Audit (2026-12-05, state of `main` after Slice 1)

"Recorded" means: an edit is pushed to `ISolutionHistoryService` today. Slice 1 records only property edits (`SolutionSession.TrackChanges`) on wrappers that a page attached explicitly; no add/remove/reorder of any collection is recorded anywhere.

| `solution.json` area | Recorded today | Not recorded today | Slice |
| --- | --- | --- | --- |
| `Solution.Name` | - | Edit (`SolutionViewModel` is never attached to `TrackChanges`; the `IsTargetInSolution` branch for it is unused) | 3A0 |
| `Solution.Projects` add/remove | - | `AddProject`, `RemoveProject` (`SolutionSession`) | 3A2 |
| `Project.Name`, `Z21` (IP, port, serial) | Property edits of the *selected* project; Z21 assign is one step since Slice 2 (`BeginScope`) | Z21 removal/clear, non-selected project edits | 3A0, 3A2 |
| `Locomotives` | Property edits of the selected locomotive (`LocomotivesPageViewModel`), photo path via the same wrapper | Add, delete, duplicate; function configuration (nested); non-selected rows | 3A0, 3A1 |
| `LocomotiveWhistleRules` | - | Add, delete, edit | 3A1 |
| `PassengerWagons`, `GoodsWagons` | Property edits of the selected wagon | Add, delete, photo for non-selected | 3A0, 3A1 |
| `Trains` + consist | Property edits of every train of the selected project (attached on project selection) | Add, delete, consist add/remove/reorder (`TrainViewModel`) | 3A1 |
| `Stations` + `Platforms` | Property edits of the selected station | Platform property edits (`PlatformViewModel`), add/delete station and platform | 3A0, 3A2 |
| `Journeys` + stops | Property edits of the selected journey | Stop add/delete/reorder, city import, add/delete journey | 3A2 |
| `Journey.EventPlan` (Event Manager) | Private JSON stack in `EventManagerViewModel`, NOT in the shared history | Everything in the shared history | 3B1 |
| `Workflows` + actions | Workflow property edits for workflows present at project selection | Create/duplicate/delete workflow (a new workflow is not attached until the project is reselected), action add/delete/reorder/edit and payload (`WorkflowActionViewModel` never attached), node layout | 3B1 |
| `SignalBoxPlan` | - | All (`SignalBoxPageViewModel`, `SignalBoxCanvasControl` mutate the model directly) | 3B2 |
| `Matrices` (5x5) | - | All (`MatrixPageViewModel`, `View5x5`) | 3B2 |
| `TimetableServices`, `TimetablePolicy` | - | All (`TimetablePageViewModel`) | 3B2 |
| `TrackPlan` | Private `UndoRedoService<T>` stack in `TrackPlan.Editor`, NOT in the shared history | Everything in the shared history | 4 |
| `Interlocking` | n/a | No edit path exists | Guard in 5 |

**Spec deltas from this audit**: the matrix above already assigns every area except `Interlocking` to a slice, so no area was excluded by the spec. Two things were missing and are added: (1) the mechanism gap (selection-bound tracking, nested wrappers, new rows) as `FR-016` and the new slice `3A0`; (2) a regression guard that keeps the document fully covered as the domain grows (`FR-017`). Slice 3A and 3B are split further (3A0/3A1/3A2, 3B1/3B2) to stay within the `<= 400` line budget.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Cross-page Undo and Redo for Solution edits (Priority: P1)

An operator edits rolling stock, journeys, workflows, event-plan items, signal boxes, or track plans across multiple pages in any order. Clicking Undo in the main shell toolbar (or pressing `Ctrl+Z` outside a text box) reverses each edit in exact reverse chronological order across pages; Redo (`Ctrl+Y`) reapplies undone edits, and a new edit after Undo discards the redo branch.

**Why this priority**: This is the core user promise of `#137`: one predictable history for the entire opened `solution.json` instead of isolated page silos.

**Independent Test**: Mutate a locomotive name, modify a journey property, and insert/delete a journey event; invoke Undo 3 times and verify every entity reverts in exact reverse order with consistent `HasUnsavedChanges` and single auto-save per replay; invoke Redo 3 times and verify restoration.

**Acceptance Scenarios**:

1. **Given** an open solution with a locomotive `"BR 110"`, a journey `"Main Line"`, and a journey event on `InPort 1`, **When** the operator renames the locomotive to `"BR 140"`, changes a journey property, and deletes the event, **Then** invoking Undo 3 times restores the event, restores the journey property, and renames the locomotive back to `"BR 110"`.
2. **Given** 3 steps have been undone, **When** the operator invokes Redo twice, **Then** the first two undone steps are reapplied in chronological order and `CanRedo` remains `true` for the third step.
3. **Given** 2 steps have been undone (`CanRedo == true`), **When** the operator performs a new persisted edit (such as adding a station or changing a train name), **Then** the redo stack is cleared immediately (`CanRedo == false`) and evicted redo entries release object references.
4. **Given** the operator switches between `Locomotives`, `Journeys`, `EventManager`, `Workflows`, and `TrackPlan` pages or changes `SelectedProject` / `SelectedJourney` within the same solution, **When** inspecting `CanUndo` and `CanRedo`, **Then** the shared history remains intact across all page and selection switches.

---

### User Story 2 - Grouped gestures, text-edit commit coalescing, and TextBox shortcut isolation (Priority: P1)

An operator types a multi-character name into a `TextBox`, presses `Ctrl+Z` while still editing text, or completes a multi-change gesture (such as dragging a connected track group, assigning a Z21 endpoint, or importing/adding a station with platforms). Typing inside a focused `TextBox` uses native text undo without invoking solution history; committing/losing focus records one solution step; multi-mutation gestures fold into a single Undo/Redo step.

**Why this priority**: Keystroke-by-keystroke history and double-undo `Ctrl+Z` bugs make Undo unusable in desktop editors, and ungrouped drag/compound actions fragment the history stack.

**Independent Test**: Verify via `SolutionHistoryService` coalescing/transaction tests and `MainWindow` keyboard focus-guard tests that focused `TextBox`/`NumberBox` inputs bypass global Undo/Redo, committed text edits produce 1 step, and nested/grouped scopes collapse to 1 step and roll back cleanly on failure.

**Acceptance Scenarios**:

1. **Given** focus is inside any `TextBox`, `NumberBox`, `PasswordBox`, or `RichEditBox` (e.g., editing a locomotive name or `InPort` count), **When** the user presses `Ctrl+Z` or `Ctrl+Y`, **Then** the shell keyboard shortcut yields to the focused control's native text Undo/Redo and does **not** invoke `ISolutionHistoryService.Undo()` or `Redo()`.
2. **Given** the operator types `"Express 01"` into a `TextBox` and moves focus away (or commits `CountText` with `Enter`/`LostFocus`), **When** the edit commits, **Then** exactly **1** history entry is recorded (`UndoCount` increases by 1), and a single global Undo reverts the field back to its prior value.
3. **Given** an operation opens a history transaction scope (`BeginScope("Move track group")` or `"Assign Z21"` or `"Add station from city"`), modifies multiple properties or collections, and commits, **When** the operator executes Undo once, **Then** all grouped changes revert atomically in reverse order.
4. **Given** a compound operation opens a history scope, mutates the first field, and throws or cancels before committing, **When** the scope is disposed without `Complete()`, **Then** all partial in-memory mutations in that scope are rolled back and zero history entries are added.

---

### User Story 3 - Unify competing Event Manager and Track Plan stacks (Priority: P2)

An operator works in the `EventManager` page and the `TrackPlan` editor (the final v1 slice). Both pages record their edits into the shared `ISolutionHistoryService`, and their toolbar Undo/Redo controls reflect and mutate the single solution history without maintaining private undo/redo stacks.

**Why this priority**: Eliminates competing histories (`EventManagerViewModel` private JSON stacks and `TrackPlan.Editor/UndoRedoService<T>`) so users no longer experience confusing page-local vs global undo behavior.

**Independent Test**: Execute an edit on `LocomotivesPage`, an edit in `EventManagerViewModel`, and an edit in `TrackPlanEditorService`; verify all three appear sequentially in the single `ISolutionHistoryService` stack and undo/redo cleanly in reverse/forward order, while `EventManagerViewModel` and `TrackPlanEditorService` retain zero private stacks.

**Acceptance Scenarios**:

1. **Given** the operator adds an event in `EventManagerViewModel` and then renames a workflow in `WorkflowLibraryViewModel`, **When** the operator switches `SelectedJourney` and clicks Undo twice, **Then** the workflow rename is undone first and the event addition in the original journey is undone second (`EventManagerViewModel` no longer clears history on journey switch).
2. **Given** Slice 4 (`TrackPlan` integration) is complete and the operator places or drags track segments on `TrackPlanPage`, **When** the operator clicks Undo in either `TrackPlanPage` or the shell toolbar (or switches to another page and presses `Ctrl+Z`), **Then** the track-plan edit undoes via `ISolutionHistoryService` and `TrackPlanSolutionBinder` persists the restored `Project.TrackPlan`.

---

### User Story 4 - Solution lifecycle, runtime isolation, and missing-target resilience (Priority: P1)

An operator loads a new or existing solution (or encounters a failed load), runs trains on a connected Z21 with active `InPort` counters, or triggers Undo/Redo after a target entity has been removed. History separates cleanly across solution replacements, preserves intact state on cancelled/failed loads, never alters runtime counters or sends hardware commands, and skips stale targets with an informative message.

**Why this priority**: Prevents catastrophic data loss, accidental DCC/turnout commands during Undo, and silent corruption when persisted runtime counters or external changes coexist.

**Independent Test**: Run `SolutionSessionHistoryTests` with fake `ISolutionIoService`, fake `IProjectRuntimeHost` / `IZ21`, and `InPortCounterService`; verify load-error preservation, replacement clearing, zero Z21 hardware sends during Undo/Redo, unchanged `InPort` counters, bounded 100-step eviction, and graceful skip + status message when a target entity is missing.

**Acceptance Scenarios**:

1. **Given** the current solution has 5 undoable edits and `InPort 1` has persistent runtime count `14`, **When** the operator undoes and redoes 3 edits while connected to a fake Z21 runtime, **Then** the runtime snapshot updates definitions (`IProjectRuntimeHost.UpdateAsync` / `ReplaceAsync`), zero Z21 DCC/turnout/signal/workflow commands are sent, and `InPort 1` remains `14`.
2. **Given** the current solution has 3 undoable edits, **When** `LoadSolutionFromPathAsync` fails with an I/O error or the user cancels `NewSolutionAsync` at the unsaved-changes prompt, **Then** the current solution and all 3 undoable history steps remain intact.
3. **Given** the current solution has 3 undoable edits, **When** a different solution loads successfully or `NewSolutionAsync` creates a new solution, **Then** all undo and redo entries from the prior solution are cleared and released.
4. **Given** an undo step references an entity or collection item that no longer exists (e.g., deleted outside history or invalidated by external state), **When** `Undo()` executes, **Then** the service skips that step without throwing, leaves the model consistent, updates `CanUndo`/`CanRedo`, and sets a non-empty user-facing `StatusMessage` explaining that the step was skipped because its target no longer exists.

### Edge Cases

- **History limit overflow (`> 100` steps)**: Recording step `101` evicts step `1` from the bottom of the undo buffer, clears its stored references so GC can reclaim large payloads (`MatrixImage`, `TrackPlanDocument`), and keeps `UndoCount == 100`.
- **Reentrant `PropertyChanged` / `CollectionChanged` during Undo/Redo**: While `IsApplyingHistory == true`, `SolutionSession` and ViewModels MUST NOT record history entries for property or collection mutations caused by Undo/Redo replay, and MUST restore `IsApplyingHistory = false` in `finally` even if a subscriber throws.
- **Auto-save loop prevention & consistent save**: During Undo/Redo replay, `SolutionSession` suppresses intermediate per-property saves inside multi-step scopes and executes exactly one `SaveSolutionInternalAsync()` and runtime definition refresh after the step finishes (or leaves `HasUnsavedChanges == true` cleanly when no file path is assigned yet). Load and save actions themselves are never recorded as history steps.
- **Exception during command / Undo / Redo**: If a callback throws mid-replay, `IsApplyingHistory` resets in `finally`, the failed transition does not leave partial silent corruption or record a bogus reverse entry, and a clear status/error message is surfaced.
- **Wrapper replacement & `Selected*` synchronization**: When Undo/Redo restores a deleted entity (e.g., `Locomotive`, `Train`, `Station`, `Journey`, `Workflow`, `JourneyEvent`) or restores a snapshot section (`TrackPlanDocument`, `JourneyEventPlan`), stable domain `Guid` IDs are preserved and ViewModel collections/selections/bindings refresh cleanly so stale wrappers never linger selected.
- **External / remote updates (`RestApiSolutionSyncService` / future inbound sync)**: `RestApiSolutionSyncService` only pushes `Solution` outbound to `MOBApi`. Any external/untracked mutation that removes or replaces a target referenced by an existing history entry triggers the missing-target skip-with-message policy rather than blindly restoring an outdated whole-solution JSON snapshot over newer state.
- **Non-persistent and UI-only properties**: `NonPersistentProperties` (`IsSelected`, `IsExpanded`, `IsHighlighted`, `IsCurrentStation`, `CurrentStation`, `CurrentPos`), `SearchText`, `FilterText`, `LayoutSettings`, `UiSettings`, and `AppSettings` MUST never enter `ISolutionHistoryService`.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: `SharedUI/Interface/ISolutionHistoryService.cs` and `SharedUI/Service/SolutionHistoryService.cs` MUST implement an in-house, platform-neutral, zero-external-dependency Undo/Redo history service (`net10.0`, no WinUI/MAUI types, no third-party history NuGet packages) enforcing a bounded capacity of `MaxCapacity = 100` steps (configurable for tests, default `100`).
- **FR-002**: `ISolutionHistoryService` MUST expose `CanUndo`, `CanRedo`, `UndoCount`, `RedoCount`, `UndoDescription`, `RedoDescription`, `IsApplyingHistory`, `StatusMessage` (clears on next successful record/action or explicit dismiss), and `HistoryChanged`, plus operations `Record(...)`, `BeginScope(string description)` (nested scopes collapse into one user step on outer `Complete()`, empty scopes record nothing, uncompleted disposed scopes roll back partial changes), `Undo()`, `Redo()`, and `Clear()`.
- **FR-003**: Evicting entries past `100` steps, discarding the redo branch upon a new user edit after Undo, and calling `Clear()` MUST explicitly null/release stored references so deleted models and closures become eligible for garbage collection.
- **FR-004**: `SolutionSession` (`SharedUI/Desktop/Service/SolutionSession.cs`) MUST coordinate one shared `ISolutionHistoryService` per loaded `Solution`:
  - Preserves history across page navigation and `SelectedProject` / `SelectedJourney` switches within the same `Solution`.
  - Clears history on successful solution replacement (`SolutionReplacing` during `NewSolutionAsync` and `ApplyLoadedSolution`), and preserves existing history if load fails or `NewSolutionAsync` is cancelled.
  - Never records load, save, or `SuppressAutoSave()` initialization mutations as user steps.
- **FR-005**: `SolutionSession` MUST capture pre-edit property values via a `ConditionalWeakTable` property-value snapshot on `TrackChanges`-attached wrappers (`ProjectViewModel`, `LocomotiveViewModel`, `TrainViewModel`, `WorkflowViewModel`, `JourneyViewModel`, `StationViewModel`, `WagonViewModel`, excluding `NonPersistentProperties` and UI-only `*SearchText`/`*FilterText` properties) when `!IsApplyingHistory && !IsAutoSaveSuppressed`, and MUST coalesce consecutive edits to the same `(owner, propertyName)` committed under a coalescing key or via `LostFocus` so text inputs produce at most one history step per commit/lost-focus. Direct-save and non-`TrackChanges` editing paths (`SolutionPageViewModel`, `Z21AssignmentViewModel`, `LocomotiveManagementViewModel`, `WorkflowLibraryViewModel`, `SignalBoxPageViewModel`, `TimetablePageViewModel`, `MatrixPageViewModel`, `EventManagerViewModel`, `TrackPlanEditorService`) do not flow through `TrackChanges` and MUST record mutations via explicit `BeginScope(...)` / `Record(...)` calls.
- **FR-006**: Persisted model text inputs in XAML (`MOBAflow/Resources/EntityTemplates.xaml` e.g. `StationTemplate` line 88, `MOBAflow/Controls/Matrix/View5x5.xaml` line 17, and `EventManagerPage.xaml` `CountText` commit-on-lost-focus/Enter) MUST commit edits per lost-focus / explicit commit rather than creating one history step per keystroke.
- **FR-007**: `MainWindowViewModel` MUST expose shell `UndoCommand`, `RedoCommand`, `CanUndo`, `CanRedo`, descriptive `UndoTooltip` / `RedoTooltip` (e.g., `"Undo: Rename locomotive"`, `"Redo: Delete event"`), and a closable `Polite` status/warning notification (`HistoryStatusMessage`) when an undo/redo step is skipped due to a missing target.
- **FR-008**: `MOBAflow/View/MainWindow.xaml` MUST provide keyboard-accessible, `AutomationProperties.Name`-labeled Undo and Redo `AppBarButton`s in the top `CommandBar` (preserving `AccessibleNameArchitectureTests` compliance in Light, Dark, and HighContrast themes) and global `Ctrl+Z` / `Ctrl+Y` shortcuts that explicitly inspect `FocusManager.GetFocusedElement(XamlRoot)` and yield without executing global Undo/Redo whenever focus is inside a `TextBox`, `NumberBox`, `PasswordBox`, or `RichEditBox`.
- **FR-009**: Undo and Redo replay MUST execute under `IsApplyingHistory = true` (restored in `finally`), MUST suppress intermediate auto-save calls within a grouped step, and upon completion MUST:
  1. Refresh affected ViewModel wrappers, collections, selections, and validation/diagnostics cleanly.
  2. Refresh runtime project snapshots (`_projectRuntimes.UpdateAsync` or `ReplaceAsync` when Z21 endpoint changed) **without** sending any Z21 hardware/DCC/turnout/signal commands or triggering workflow executions.
  3. Trigger a single consistent `ModelChanged` / `SaveSolutionInternalAsync()` cycle without recording the replay itself.
- **FR-010**: Persisted `InPort` runtime counters (`IInPortCounterStore`), Z21 live state, live locomotive speeds/functions, `Timetable` runtime arrival projections, `AppSettings`, `UiSettings` (`#140`), and `LayoutSettings` MUST remain strictly outside `ISolutionHistoryService` and unaffected by Undo/Redo.
- **FR-011**: If an undo or redo step targets an entity or collection slot that no longer exists when replayed, `SolutionHistoryService` MUST pop and discard that invalid entry (releasing its references without pushing it onto the opposite stack), never throw or corrupt the solution, update `CanUndo`/`CanRedo`/`UndoCount`/`RedoCount` consistently, and publish a concise user-facing message via `StatusMessage` (`FR-007`).
- **FR-012**: All solution-editing ViewModels and pages listed in the Complete Solution Coverage Matrix (`SolutionPageViewModel`, `Z21AssignmentViewModel`, `LocomotivesPageViewModel`, `LocomotiveManagementViewModel`, `WagonsPageViewModel`, `TrainsPageViewModel`, `StationsPageViewModel`, `JourneysPageViewModel`, `WorkflowLibraryViewModel`, `EventManagerViewModel`, `SignalBoxPageViewModel` / `SignalBoxPlanViewModel` / `SignalBoxPropertiesViewModel`, `MatrixPageViewModel`, `TimetablePageViewModel`) MUST participate in `ISolutionHistoryService` with compound actions (add, delete, duplicate, reorder, drag-drop, city import, Z21 assign) wrapped in single atomic scopes.
- **FR-013**: `EventManagerViewModel` MUST remove its private `_undo` / `_redo` JSON stacks (Slice 3B) and delegate `UndoCommand` / `RedoCommand` / `CanUndo` / `CanRedo` to the shared `ISolutionHistoryService`, preserving `EventManagerPage.xaml` toolbar buttons synced with the shared history.
- **FR-014**: In Slice 4 (final v1 code slice), `TrackPlanEditorService`, `TrackPlanViewModel`, `TrackPlanSolutionBinder`, and `TrackPlanPage.xaml(.cs)` MUST integrate into `ISolutionHistoryService` (capturing segment placement, grouped pointer drag/move gestures, snap, rotation, disconnect, delete, and feedback InPort assignment as shared history steps); `TrackPlan.Editor/UndoRedoService.cs` and its DI registration MUST be retired cleanly without leaving a competing history stack, and `Test/TrackPlanRenderer/TrackLayoutArchitectureTests*.cs` MUST be updated in the same slice.
- **FR-015**: Automated architecture/unit/acceptance tests MUST enforce zero third-party history packages, bounded `100`-step eviction, cross-page Undo/Redo (including `TrackPlan`), zero Z21 hardware commands during replay, unchanged `InPort` counters, `TextBox` shortcut isolation, and clean rollback on failed compound scopes.

- **FR-016**: Recording MUST NOT depend on UI selection or on which page was opened last. Every wrapper of a persisted entity (including `SolutionViewModel`, rows that are added after the project was selected, and nested wrappers such as `PlatformViewModel` and `WorkflowActionViewModel`) is attached to history tracking when it is created or loaded and detached when it is released; every add, remove, duplicate and reorder of a persisted collection records one step (`BeginScope` for compound actions). Together with `FR-012`, `FR-013` and `FR-014` this makes the whole `solution.json` undoable (maintainer decision 7).
- **FR-017**: A coverage guard test walks the persisted object graph of `Solution` by reflection (`Domain` types reachable from `Solution`, public settable properties and collections, honoring `[JsonIgnore]`) and requires each member to be registered either with a covered history path (name of a test that mutates it and observes `CanUndo`) or with a documented exclusion (`FR-010`, `NonPersistentProperties`). Adding a persisted property or collection without registering it fails the build, so the whole-document guarantee cannot erode silently. The registry is filled slice by slice; Slice 5 turns it from warn-only into a hard failure.
- **FR-018**: Shell Undo/Redo (Slice 2): `UndoCommand` / `RedoCommand` and the keyboard accelerators run through `SolutionHistoryCommandRunner`, which converts `AggregateException` (the history restored the model or reset itself) and subscriber failures into a status message instead of an unhandled exception; successful steps are announced to screen readers (`AutomationNotificationKind.ActionCompleted`) and skipped or failed steps through the `Polite` history `InfoBar`. `SolutionHistoryService` reports subscriber exceptions through `SubscriberFailed` (logged by `SolutionSession`) instead of swallowing them silently.

### Key Entities

- **`ISolutionHistoryService`** (`SharedUI/Interface`): Platform-neutral contract owning the bounded Undo/Redo stack (`MaxCapacity = 100`), transaction scopes, coalescing, `IsApplyingHistory` guard, `StatusMessage`, and `HistoryChanged` notification.
- **`SolutionHistoryEntry` / `ISolutionHistoryStep`** (`SharedUI/Service`): Internal in-house command/journal record pairing `Description`, optional `CoalesceKey`, `Undo()` and `Redo()` delegates (or target-aware property/collection records), and target-existence / skip semantics, cleared on eviction or discard.
- **`ISolutionHistoryScope`** (`SharedUI/Interface`): `IDisposable` transaction handle returned by `BeginScope(string description)` that commits one merged step on `Complete()` or rolls back recorded sub-steps if disposed uncommitted.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: Multi-page acceptance tests demonstrate editing across `Locomotives`, `Journeys`, `EventManager`, `Workflows`, and `TrackPlan`, followed by full reverse-order Undo and forward-order Redo through one shared `ISolutionHistoryService`, with `EventManagerViewModel` and `TrackPlanEditorService` holding zero private undo/redo stacks.
- **SC-002**: History capacity and memory-release tests verify eviction at `101` steps (`UndoCount == 100`), redo discard on post-undo edit, and `WeakReference`-verified GC eligibility of evicted/cleared large payloads.
- **SC-003**: Runtime safety tests using fake `IZ21` / `IProjectRuntimeHost` and `FileInPortCounterStore` prove `0` Z21 commands, `0` executed workflows, and `0` modifications to persisted `InPort` counts across any Undo/Redo sequence.
- **SC-004**: Coalescing, transaction, failure, and focus-guard tests prove `1` step per committed text edit, `1` step per grouped drag/compound action, atomic rollback on uncommitted scope exception, skip-with-message on missing targets, and zero global Undo/Redo execution when `TextBox`/`NumberBox` focus handles `Ctrl+Z`/`Ctrl+Y`.
- **SC-005**: Solution lifecycle tests confirm `100%` history preservation across page/project/journey selection and failed/cancelled loads, and `100%` history clearing on successful New/Open solution replacement.
- **SC-006**: Portable (`net10.0`), Windows (`net10.0-windows10.0.22621.0`), and Android (`net10.0-android` FastDebug) builds, analyzer baselines, architecture tests (`SolutionArchitectureTests`, `AccessibleNameArchitectureTests`), Stryker active mutation lanes, and SonarCloud (`0` OPEN/CONFIRMED issues) pass without launching executables or hardware.

## Assumptions

- **Revised delivery plan (2026-12-05, after the coverage audit)**: Slice 2 shell UI (this slice) -> 3A0 tracking foundation independent of selection incl. `SolutionViewModel`, nested wrappers and `FR-017` guard (warn-only) -> 3A1 rolling stock and trains collections -> 3A2 stations/platforms, journeys, projects, Z21 removal -> 3B1 workflows/actions and Event Manager unification -> 3B2 signal box, matrix, timetable -> 4 track plan (`4a` editor service recording, `4b` binder/page and `UndoRedoService<T>` retirement) -> 5 docs, hard guard, closure. Event Manager and Track Plan keep their private stacks and page-local buttons until 3B1 and 4; their page-level `Ctrl+Z` accelerator (`TrackPlanPage`) stays closer to the focus than the shell one, so a key press never runs two undos.
- Original plan (superseded where it differs): Delivery is split into five small Master-Merge slices (`<= 25` files / `<= 400` changed lines per slice per `AGENTS.md`, splitting Slice 3 into `3A` and `3B` — and further splitting if any sub-slice approaches `25` files / `400` lines):
  - **Slice 1**: `ISolutionHistoryService` / `SolutionHistoryService` core + `SolutionSession` integration + unit & runtime-safety tests.
  - **Slice 2**: Shell `MainWindowViewModel` commands, `MainWindow.xaml` Undo/Redo toolbar buttons, `Ctrl+Z`/`Ctrl+Y` focus-safe shortcuts, and skipped-target banner.
  - **Slice 3 (`3A` & `3B`)**: Entity/collection page ViewModels + `EntityTemplates.xaml`/`View5x5.xaml` `LostFocus` alignment (`3A`), plus `WorkflowLibraryViewModel`, `EventManagerViewModel` local stack removal, `SignalBox`, `Matrix`, and `Timetable` (`3B`).
  - **Slice 4**: `TrackPlan` editor integration (`TrackPlanEditorService`, `TrackPlanViewModel`, `TrackPlanSolutionBinder`, `TrackPlanPage`) + `UndoRedoService<T>` retirement.
  - **Slice 5**: Developer/user docs (`ARCHITECTURE.md`, `PROJECT-REFERENCE.md`, `MOBAFLOW-USER-GUIDE.md`), `plans/issue-137-solution-history.md` deletion, full validation, and closing `#137`.
- Standalone preparation file `plans/issue-137-solution-history.md` links to `specs/025-solution-undo-redo` now and is deleted in Slice 5 when closing `#137`.
