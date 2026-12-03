# Tasks: Modular Feedback Types via Shared InPort, Counter, and Timestamp Contract

**GitHub Issue**: #142

**Spec Kit**: Required

**Input**: Design documents from [`specs/023-modular-feedback-types/`](spec.md) (`spec.md`, `plan.md`, `quickstart.md`) and [`ADR-0001`](../../docs/developer/adr/ADR-0001-modularization-and-component-boundaries.md).

## Phase 1: `Domain` Feedback Models & `Feedback.Base` Contract Library (Slice 1A)

- [ ] T001 Inspect `Backend/Service/InPortCounterService.cs`, `Backend/Service/InPortCounterService.Persistence.cs`, `Backend/Service/ProjectRuntimes/ProjectRuntimeFactory.cs`, `Test/Helpers/TestRuntimes.cs`, and `Test/Architecture/SolutionArchitectureTests.cs` on latest `github/main`
- [ ] T002 Create `Feedback.Base/Feedback.Base.csproj` (`Moba.Feedback.Base`, `net10.0`, referencing **`Domain` only**, zero `Common` reference and zero direct `<PackageReference>` items so `scripts/documentation_consistency.py` stays green without new third-party notices), register it in `Moba.slnx`, `Backend/Backend.csproj`, `docs/developer/ARCHITECTURE.md` (`### Project dependency rules`), `Test/Test.csproj`, `MutationTest/mutation-lanes.json` (`feedback-base` as `planned` matching `sound`, plus `"Test/Feedback"` intentionally added to the active `backend` lane so `Test-MutationLaneCoverage.ps1` passes while `backend` mutates `Backend.csproj`), and `MutationTest/Backend/Backend.MutationTests.csproj` (FR-001, FR-014)
- [ ] T003 [P] Add `FeedbackSourceType`, `FeedbackSourceConnectionState`, `FeedbackSourceDefinition`, `FeedbackPortMapping` (`TechnicalChannel`, `InPort`, `AllowSharedInPort = false`), and `FeedbackVehicleBinding` to `Domain/` (`Domain/Project.cs` defaulting `FeedbackSources` and `FeedbackVehicleBindings` to `[]` without referencing `AppSettings`, plus matching optional schema properties in `MOBAflow/Build/Schemas/solution.schema.json`), add `Feedback.Base/` contracts (`IFeedbackSource` with `UpdateVehicleBindings` + `CurrentHealth` + `HealthChanged`, `IFeedbackSourceProvider`, `FeedbackSourceConfig`, `FeedbackSourceCapabilities`, `FeedbackSourceHealth` with `DisplayName` + optional invariant `ErrorCode`, `FeedbackRawObservation`, `FeedbackCountedObservation`, `FeedbackVehicleIdentity`, `NullFeedbackSource`), and validate with `Test/Feedback/FeedbackContractsTests.cs`, `SolutionArchitectureTests`, and `python ./scripts/documentation_consistency.py` (FR-001, FR-002, FR-003, FR-014, FR-016)

**Checkpoint**: Slice 1A merges cleanly (`Refs #142`, `<= 25` files / `<= 400` lines) with complete `Domain` + `Feedback.Base` contracts and green architecture/mutation-lane checks.

---

## Phase 2: User Story 1 — Unified Counting & Z21 Occupancy Normalization (Priority: P1, Slice 1B)

**Goal**: Route Z21 R-BUS occupancy through `IFeedbackSource` into `InPortCounterService` with single-owner UTC timestamps (`TimeProvider.GetUtcNow()`), per-runtime `lease.Z21` isolation, and in-place source reconciliation across desktop (`InStore`) and mobile (`PerProject`) runtimes while keeping 100% existing behavior green.

**Independent Test**: Run `InPortCounterServiceTests`, `PersistentInPortCounterTests`, `ProjectRuntimeHostTests`, `MauiViewModelInitializationTests`, and `InPortCounterNormalizationTests` on `net10.0`.

- [ ] T004 [P] [US1] Add failing unit tests in `Test/Feedback/InPortCounterNormalizationTests.cs` for `Z21OccupancyFeedbackSource`, two-runtime/two-`IZ21` lease isolation (Project A's Z21 never increments Project B), retention of `"__default-z21-rbus__"` without dispose/recreate across desktop `ActivateProjectAsync` and routine `UpdateProjectAsync`, mobile `PerProject` source attachment, UTC `ObservedAtUtc` stamping at intake (including `_feedbackBeforeLoad`), `JourneyManager` local-time conversion, and saturation (FR-003, FR-004, FR-005, FR-006, FR-008, FR-010)
- [ ] T005 [US1] Implement `Backend/Service/Feedback/Z21OccupancyFeedbackSource.cs` and `Backend/Service/Feedback/FeedbackSourceComposer.cs` (`IFeedbackSourceComposer`) adapting `IZ21.Received` (`FeedbackResult`) and connection state to `IFeedbackSource` / `IFeedbackSourceProvider` (FR-001, FR-008, FR-016)
- [ ] T006 [US1] Refactor `Backend/Service/InPortCounterService.cs` (`InPortCounterService.Persistence.cs` + in-place diffing `ConfigureProjectSourcesAsync` in `InPortCounterService.Projects.cs`), convert `UpdateProjectCore` to `private async Task UpdateProjectCoreAsync` awaited in `Backend/Service/MobaRuntimeService.RuntimeApi.cs`, update `Backend/Manager/ManagerFactories.cs` + `Backend/Manager/JourneyManager.cs` (`TimeProvider` via `JourneyManagerDependencies`), construct per-runtime `FeedbackSourceComposer` with `lease.Z21` in `Backend/Service/ProjectRuntimes/ProjectRuntimeFactory.cs`, register `TryAddSingleton<IFeedbackSourceComposer>` in `Backend/Extensions/MobaBackendServiceCollectionExtensions.cs` / `SharedUI/Mobile/MobileServiceCollectionExtensions.cs`, and update `Test/Helpers/TestRuntimes.cs` (FR-004, FR-008, FR-010)
- [ ] T007 [US1] Run portable and Windows tests plus `SolutionArchitectureTests` and `scripts/Test-MutationLaneCoverage.ps1` to validate Slice 1B (SC-001, SC-006)

**Checkpoint**: Slice 1B merges cleanly (`Refs #142`, `<= 25` files / `<= 400` lines) with all baseline desktop and mobile Z21 feedback and persistence suites passing.

### Slice 1C — Downstream Feedback Consumer Unification & `SimulateFeedbackAsync`

- [ ] T007a [P] [US1] Add failing unit tests in `Test/Feedback/UnifiedFeedbackConsumersTests.cs` verifying that `PlatformManager`, `TrackPlanRailroadStateProjector`, `LocomotiveWhistleAutomationService`, `TrackPlanFeedbackHighlighter`, `CoreRecordingEventMappers`, `InterlockingRuntimeService`, and `MobaRuntimeService.SimulateFeedbackAsync` process unified `FeedbackCountedObservation` / `FeedbackReceivedEvent` / `FeedbackStateChangedEvent` notifications while a project with non-empty `FeedbackSources` (without Z21) ignores unconfigured R-BUS traffic (FR-017)
- [ ] T007b [US1] Replace `InPortCountedEventArgs` cleanly with `FeedbackCountedObservation` across `Backend/Service/InPortCounterService.cs`, `Backend/Manager/JourneyManager.cs`, and tests (no legacy shims), emit unified `FeedbackReceivedEvent` / `FeedbackStateChangedEvent` from the `InPortCounterService` / `Feedback.Base` pipeline, migrate `Backend/Manager/PlatformManager.cs` off raw `IZ21.Received` and remove raw R-BUS bypass publications in `Backend/Z21.Receive.cs` / `Backend/Z21.Diagnostics.cs`, and route `MobaRuntimeService.SimulateFeedbackAsync` (`Backend/Service/MobaRuntimeService.RuntimeApi.cs`) via a normalized `FeedbackRawObservation` (`"__simulated__"`) (FR-017)

**Checkpoint**: Slice 1C merges cleanly (`Refs #142`, `<= 25` files / `<= 400` lines) with one unified feedback truth across counters, journeys, platform announcements, track-plan highlighting, whistle rules, recording, interlocking, and simulation.

---

## Phase 3: User Story 2 & 4 — Multi-Instance Mapping, Simulated RFID/Camera & Extensibility (Priority: P1/P2, Slice 2)

**Goal**: Support multiple concurrent source instances per project with unambiguous `InPort` mapping (`AllowSharedInPort` mutual opt-in), non-disruptive `UpdateProjectAsync` source retention, simulated `Rfid` and `Camera` deduplication, late/out-of-order handling, vehicle tag lookup, and 4th-source extensibility.

**Independent Test**: Execute `Test/Feedback/SimulatedFeedbackSourcesTests.cs` and `Test/Feedback/FeedbackPortMappingDiagnosticsTests.cs`.

- [ ] T008 [US2] Extend `Backend/Service/Feedback/FeedbackSourceComposer.cs` so empty `Project.FeedbackSources` keeps `"__default-z21-rbus__"` while non-empty `Project.FeedbackSources` instantiates configured `IFeedbackSourceProvider` entries by `ProviderKey` and suppresses unapproved shared-`InPort` collisions (`Faulted` health) (FR-007, FR-008)
- [ ] T009 [P] [US2] Add failing unit tests in `Test/Feedback/SimulatedFeedbackSourcesTests.cs` and `Test/Feedback/FeedbackPortMappingDiagnosticsTests.cs` for burst RFID reads, camera frame coalescing, editing a station/train/vehicle binding via `UpdateProjectAsync` while a tag is stationary over a reader (`0` spurious increments), duplicate retransmissions, out-of-order sequence rejection, arrival-order acceptance of genuinely new delayed frames, reconnect stationary-tag suppression, mutual `AllowSharedInPort == true` opt-in vs unapproved collision suppression, RFID-only projects without R-BUS collisions, `IFeedbackSource.CurrentHealth` transitions, and a custom 4th `IFeedbackSourceProvider` test double (FR-001, FR-007, FR-008, FR-009, FR-011, FR-015, FR-016, SC-003, SC-005)
- [ ] T010 [US2] Implement `Backend/Service/Feedback/SimulatedRfidFeedbackSource.cs` and `Backend/Service/Feedback/SimulatedCameraFeedbackSource.cs` (plus their `IFeedbackSourceProvider` registrations in `MobaBackendServiceCollectionExtensions.cs`) with `TimeProvider`-driven coalescing windows, sequence-based retransmission/out-of-order filtering, delayed-arrival acceptance, reconnect suppression, in-place `UpdateVehicleBindings`, `FeedbackSourceHealth` reporting, and `FeedbackVehicleBinding` resolution (`None`, `Known`, `Unknown`, `Ambiguous`) (FR-009, FR-011, FR-015, FR-016)
- [ ] T011 [US2] Inject `AppSettings` into `Backend/Service/Validation/ProjectDiagnosticsService.cs` (resolved via existing `AppSettings` singleton on desktop and mobile) to validate `InPort >= 1`, duplicate `(SourceInstanceId, TechnicalChannel)` keys, shared-`InPort` collisions unless **all** mappings on that `InPort` set `AllowSharedInPort == true`, unknown `ProviderKey`s, missing `Locomotive` IDs in `FeedbackVehicleBinding`, and mappings exceeding `AppSettings.Counter.CountOfFeedbackPoints` (FR-007)
- [ ] T012 [US2] Verify in-place `ConfigureProjectSourcesAsync` diff reconciliation (keeping unchanged `SourceInstanceId`s alive on unrelated project edits while rebuilding modified/switched project sources) across desktop (`ProjectRuntimeHost`) and mobile (`PerProject`) runtimes and run all Slice 2 tests (FR-004, FR-008, FR-009)

**Checkpoint**: Slice 2 merges cleanly (`Refs #142`) with multi-instance simulated RFID/camera and diagnostics verified without hardware or cloud dependencies.

---

## Phase 4: User Story 3 — JourneyEvent Filtering, Workflow Context, Source Health & Snapshot Projection (Priority: P2, Slice 3)

**Goal**: Propagate accepted `SourceType`, `FeedbackVehicleIdentity`, and module `FeedbackSourceHealth` into `JourneyEvent` evaluation, `ActionExecutionContext`, `InPortCounterSnapshot`, and `MobaRuntimeSnapshot.FeedbackSources`.

**Independent Test**: Execute end-to-end `Test/Feedback/ModularFeedbackAcceptanceTests.cs` covering all 9 matrix scenarios plus `FeedbackSources` health/error snapshot projection.

- [ ] T013 [P] [US3] Add optional `RequiredSourceType` and `RequiredLocomotiveId` properties to `Domain/JourneyEventPlan.cs` (and `MOBAflow/Build/Schemas/solution.schema.json`), extend `Contracts/Runtime/InPortCounterSnapshot.cs` with optional `LastSourceType` and `LastLocomotiveId`, and add `Contracts/Runtime/FeedbackSourceStatusSnapshot.cs` (`SourceInstanceId`, `DisplayName`, `SourceType`, `State`, `ErrorCode`, `ErrorMessage`) + `MobaRuntimeSnapshot.FeedbackSources` (FR-002, FR-011, FR-013, FR-016)
- [ ] T014 [P] [US3] Add failing acceptance tests in `Test/Feedback/ModularFeedbackAcceptanceTests.cs` covering known/unknown/ambiguous vehicle matching, gap counts, manual set-to-10 + 2 inputs -> 12, inactive journeys, Undo/Redo isolation, `Connected`/`Disconnected`/`Faulted` module health snapshots (`DisplayName` + invariant `ErrorCode`), and `ProjectId`-scoped snapshots (FR-005, FR-006, FR-011, FR-012, FR-013, FR-016, SC-002, SC-004)
- [ ] T015 [US3] Update `Backend/Manager/JourneyManager.cs` and `Backend/Service/ActionExecutionContext.cs` to evaluate `RequiredSourceType` / `RequiredLocomotiveId` (`Known` match required) and attach `SourceFeedback` to workflow invocations (FR-011, FR-012)
- [ ] T016 [US3] Project `LastSourceType` and `LastLocomotiveId` through `Backend/Service/InPortCounterService.cs` and `SharedUI/Desktop/ViewModel/InPortCounterViewModel.cs`, and project `FeedbackSources` health (`DisplayName`, `State`, `ErrorCode`, `ErrorMessage`) through `Backend/Service/MobaRuntimeSnapshotBuilder.cs`, `SharedUI/Desktop/ViewModel/SystemStatusViewModel.cs`, and `SharedUI/Mobile/MauiViewModel.cs` (FR-013, FR-016)

**Checkpoint**: All user stories (`US1`–`US4`) are independently functional and verified end-to-end.

---

## Final Phase: Validation, Documentation, and Sonar Quality Gate

- [ ] T017 Update `docs/developer/ARCHITECTURE.md`, `docs/developer/PROJECT-REFERENCE.md`, and `docs/wiki/MOBAFLOW-USER-GUIDE.md` for modular feedback sources, and delete completed preparation file `plans/issue-142-modular-feedback.md`
- [ ] T018 Run full portable (`net10.0`), Windows (`net10.0-windows10.0.22621.0`), and Android (`net10.0-android` FastDebug) build and test suites, `scripts/Test-AnalyzerBaseline.ps1`, `dotnet format whitespace`, and `scripts/Test-MutationLaneCoverage.ps1` (plus Stryker on touched lanes) (SC-006)
- [ ] T019 Run `scripts/Test-SpecKitGovernance.ps1`, `scripts/Test-LineEndings.ps1 -Staged`, `scripts/Test-DocumentationLinks.ps1`, `scripts/documentation_consistency.py`, and deterministic secrets scan across all changed files
- [ ] T020 Complete independent cross-family review (`Claude Opus 5.5` + `P2`/`P3`), merge onto `main` (`Closes #142`), and verify GitHub CI (`quality.yml`) and SonarCloud quality gate on `main` with zero `OPEN` or `CONFIRMED` Sonar issues (SC-006)

## Dependencies and Execution Order

- Phase 1 (`T001`–`T003`, Slice 1A) establishes `Domain` models and `Feedback.Base` contracts and precedes Phase 2 (`T004`–`T007`, Slice 1B).
- Phase 2 (Slice 1B) must merge green before Phase 3 (`T008`–`T012`, Slice 2).
- Phase 3 (Slice 2) precedes Phase 4 (`T013`–`T016`, Slice 3) and Final Phase (`T017`–`T020`).
- Within each slice, failing NUnit tests precede production implementation (`T004` before `T005`/`T006`; `T009` before `T010`/`T011`; `T014` before `T015`/`T016`).
