# Implementation Plan: Modular Feedback Types via Shared InPort, Counter, and Timestamp Contract

**Branch**: `docs/speckit-141-142-140` | **Date**: 2026-12-03 | **Spec**: [spec.md](spec.md)

**GitHub Issue**: #142

**Spec Kit**: Required

**Status**: Draft — ready for sliced implementation

**Input**: Feature specification from [`specs/023-modular-feedback-types/spec.md`](spec.md) and architectural rules in [`ADR-0001`](../../docs/developer/adr/ADR-0001-modularization-and-component-boundaries.md) ([#141](https://github.com/ahuelsmann/MOBAflow/issues/141)).

## Summary

Introduce the Tier 3 `Feedback.Base` (`Moba.Feedback.Base`, referencing `Domain` only) contract library so Z21 R-BUS occupancy, RFID readers, cameras, and future sensor modules emit technology-neutral `FeedbackRawObservation` events mapped to 1-based logical `InPort`s, while each `ProjectRuntime`'s `InPortCounterService` remains the sole counting, UTC timestamping (`TimeProvider.GetUtcNow()`), downstream feedback-event publication, and persistence owner (`(InPort, Count, ObservedAtUtc)` + `FeedbackVehicleIdentity`). Deliver in five small Master-Merge sub-slices (`1A`, `1B`, `1C`, `2`, `3`) covering (`1A`) `Domain` models + `Feedback.Base` contracts, (`1B`) Z21 occupancy normalization & in-place runtime diffing, (`1C`) downstream feedback consumer unification (`PlatformManager`, `TrackPlanRailroadStateProjector`, `LocomotiveWhistleAutomationService`, `TrackPlanFeedbackHighlighter`, `CoreRecordingEventMappers`, `InterlockingRuntimeService`), `SimulateFeedbackAsync`, and replacing `InPortCountedEventArgs` cleanly with `FeedbackCountedObservation`, (`2`) multi-instance port/vehicle mapping + simulated RFID/camera adapters, and (`3`) `JourneyEvent` identity/type filtering, `ActionExecutionContext` enrichment, and snapshot/ViewModel health projections.

## Technical Context

**Language/Version**: .NET 10 / C# 14 (`global.json` SDK)

**Primary Dependencies**: Existing `Microsoft.Extensions.DependencyInjection.Abstractions`, `Microsoft.Extensions.Logging.Abstractions`, `System.Text.Json`. Zero new NuGet packages.

**Storage/Protocols**:
- Configuration: `Project` in `solution.json` (`FeedbackSources`, `FeedbackVehicleBindings`, `JourneyEvent` optional filters).
- Runtime counters: Existing per-project atomic `FileInPortCounterStore` (`IInPortCounterStore`), strictly outside `solution.json` and Undo/Redo.
- Wire snapshots: `Contracts.Runtime.InPortCounterSnapshot` (`LastSourceType`, `LastLocomotiveId`).

**Testing**: NUnit, Moq, `FakeTimeProvider` / custom `TimeProvider`, `FakeUdpClientWrapper`, `SolutionArchitectureTests`, and Stryker.NET mutation lanes (`domain`, `contracts`, and `backend` — adding `"Test/Feedback"` intentionally to the active `backend` lane and `MutationTest/Backend/Backend.MutationTests.csproj` so `Test/Feedback/FeedbackContractsTests.cs` satisfies `Test-MutationLaneCoverage.ps1`, while registering contract-only `Feedback.Base/Feedback.Base.csproj` as `"status": "planned"` in `MutationTest/mutation-lanes.json` matching `Sound/Sound.csproj` because the `backend` lane mutates `Backend.csproj` only).

**Target Platforms**: `net10.0` portable libraries (`Domain`, `Contracts`, `Common`, `Feedback.Base`, `Backend`, `SharedUI`), Windows (`MOBAflow`), Android (`MOBAsmart`), ASP.NET Core (`MOBApi` via `Contracts`).

**Affected Layers**: `Domain`, `Contracts`, `Feedback.Base` (new), `Backend`, `SharedUI`, `MOBAflow`, `MOBAsmart`, `Test`, `docs/`.

**Performance Goals**: Zero allocations on rejected inactive Z21 group bits; O(1) dictionary lookup for `(SourceInstanceId, TechnicalChannel) -> InPort` and `RawIdentifier -> LocomotiveId`; non-blocking serial publication on `InPortCounterService`.

**Data and API Effects**:
- `Domain`: In **Slice 1A**, adds `FeedbackSourceType`, `FeedbackSourceConnectionState` (`Disconnected`, `Connecting`, `Connected`, `Faulted`), `FeedbackSourceDefinition`, `FeedbackPortMapping` (`TechnicalChannel`, `InPort`, `AllowSharedInPort = false`), and `FeedbackVehicleBinding` on `Domain/Project.cs` (defaulting `FeedbackSources` and `FeedbackVehicleBindings` to empty lists without referencing `AppSettings`); in Slice 3, adds optional `JourneyEvent.RequiredSourceType` / `RequiredLocomotiveId`.
- `Backend`: In **Slice 1B**, `FeedbackSourceComposer` (`Backend/Service/Feedback/`) resolves `IEnumerable<IFeedbackSourceProvider>` by `ProviderKey` and — **if and only if `Project.FeedbackSources` is empty (`Count == 0`)** — synthesizes the default 1:1 `Z21OccupancyFeedbackSource` (`"__default-z21-rbus__"`) over `1..AppSettings.Counter.CountOfFeedbackPoints`. On desktop, `ProjectRuntimeFactory.Create(Project)` builds a per-runtime `FeedbackSourceComposer` bound to that runtime's `lease.Z21` (merged with host `IEnumerable<IFeedbackSourceProvider>`) so Project A never reads Project B's Z21, whereas single-runtime hosts (`MOBAsmart` and standalone `AddMobaBackendServices`) use the container's `IZ21`. `InPortCounterService` attaches `"__default-z21-rbus__"` on construction when `_projectStoreFactory is null` (`InStore` and `InMemory`), waits for project activation when `_projectStoreFactory is not null` (`PerProject`), and awaits `ConfigureProjectSourcesAsync(Project, CancellationToken)` (`InPortCounterService.Projects.cs`) from `ActivateProjectCoreAsync` and newly async `UpdateProjectCoreAsync` (`MobaRuntimeService.RuntimeApi.cs`), **diffing by `(SourceInstanceId, ConfigFingerprint)` within the same `Project.Id`** so routine station/train/signal-box edits retain unchanged sources in place (updating `FeedbackVehicleBinding`s via `UpdateVehicleBindings` without tearing down connections or resetting deduplication windows). In **Slice 1C**, `InPortCountedEventArgs` is replaced cleanly with `FeedbackCountedObservation`, `InPortCounterService` / the unified pipeline publishes normalized `FeedbackReceivedEvent` (enriched with `SourceType` and `LocomotiveId`) and `FeedbackStateChangedEvent` across all downstream consumers (`PlatformManager`, `TrackPlanRailroadStateProjector`, `LocomotiveWhistleAutomationService`, `TrackPlanFeedbackHighlighter`, `CoreRecordingEventMappers`, `InterlockingRuntimeService`), and `SimulateFeedbackAsync` injects a normalized `FeedbackRawObservation` (`"__simulated__"`) instead of bypassing `Feedback.Base` via `Z21.Diagnostics`. Unapproved shared-`InPort` collisions (where not all mappings set `AllowSharedInPort == true`) are suppressed (`Faulted` health) by `FeedbackSourceComposer`. Slice 2 injects `AppSettings` into `ProjectDiagnosticsService`; Slice 1B passes `TimeProvider` via `JourneyManagerDependencies` and removes superseded `InPortCounterService(IZ21, ...)` (updating `Test/Helpers/TestRuntimes.cs` in the same slice).
- `Contracts`: Adds optional `FeedbackSourceType? LastSourceType = null` and `Guid? LastLocomotiveId = null` to `InPortCounterSnapshot` and adds `FeedbackSourceStatusSnapshot(string SourceInstanceId, string DisplayName, FeedbackSourceType SourceType, FeedbackSourceConnectionState State, string? ErrorCode, string? ErrorMessage)` (using `Domain.FeedbackSourceConnectionState`) on `MobaRuntimeSnapshot.FeedbackSources`.

**Scale/Scope**: Five focused code sub-slices (`1A`, `1B`, `1C`, `2`, `3`, each strictly `<= 25` files / `<= 400` changed lines, further split if any sub-slice approaches the `AGENTS.md` cap); concrete hardware/AI SDKs are excluded.

## Constitution Check

*GATE: Verified against `.specify/memory/constitution.md` v4.1.0, `AGENTS.md`, and `ADR-0001`.*

- [x] Layer and platform boundaries are preserved (`Domain -> Feedback.Base -> Backend` and `Domain -> Contracts -> Common -> Backend`; zero `Common`, WinUI, or MAUI types in `Feedback.Base`; `Domain` stays free of `AppSettings`).
- [x] EventBus UI-thread marshalling remains centralized in `UiThreadEventBusDecorator`.
- [x] Async flows (`StartAsync`, `StopAsync`, `DisposeAsync`) use `await` with `CancellationToken` and zero sync-over-async.
- [x] UI behavior uses ViewModel commands; any new UI indicators use `ThemeResource` in Light, Dark, and HighContrast.
- [x] All user-visible UI strings and diagnostic templates are English (ready for `#140` resource keys).
- [x] Data and API effects are explicit; direct `IZ21` coupling in `InPortCounterService` is replaced cleanly without legacy compatibility shims.
- [x] Meaningful regression tests cover single-increment counting, burst deduplication, reconnects, vehicle identity, persistence errors, and project isolation.
- [x] Validation commands follow `AGENTS.md` across portable `net10.0`, Windows `net10.0-windows10.0.22621.0`, and Android `net10.0-android` targets.
- [x] Reuses `InPortCounterService`, `FileInPortCounterStore`, `ProjectRuntimeFactory`, `ProjectDiagnosticsService`, and `TimeProvider`.
- [x] Both `spec.md` and `plan.md` reference `#142`.
- [x] Spec Kit artifacts live under `specs/023-modular-feedback-types/`; `plans/issue-142-modular-feedback.md` links here and is deleted upon `#142` completion.
- [x] Changed files pass local secrets scanning before commit; zero credentials exist in simulated sources.
- [x] SonarCloud runs exclusively via GitHub CI on `main` (`0` OPEN/CONFIRMED issues).

## Project Structure

### Documentation (this feature)

```text
specs/023-modular-feedback-types/
|-- spec.md
|-- plan.md
|-- quickstart.md
`-- tasks.md
```

### Source Code & Architecture Graph Additions

| Project | Root namespace | Allowed References (`ARCHITECTURE.md`) | Ownership in `#142` |
| --- | --- | --- | --- |
| `Domain` | `Moba.Domain` | none | `FeedbackSourceType`, `FeedbackSourceConnectionState`, `FeedbackSourceDefinition`, `FeedbackPortMapping`, `FeedbackVehicleBinding`, `JourneyEvent` optional filters |
| `Contracts` | `Moba.Contracts` | `Domain` | `InPortCounterSnapshot` optional `LastSourceType` & `LastLocomotiveId`; `FeedbackSourceStatusSnapshot` (`Domain.FeedbackSourceConnectionState`) on `MobaRuntimeSnapshot.FeedbackSources` |
| `Feedback.Base` *(new)* | `Moba.Feedback.Base` | `Domain` *(no `Common`)* | `IFeedbackSource` (`UpdateVehicleBindings`, `CurrentHealth`), `IFeedbackSourceProvider`, `FeedbackSourceConfig`, `FeedbackSourceCapabilities`, `FeedbackSourceHealth`, `FeedbackRawObservation`, `FeedbackCountedObservation`, `FeedbackVehicleIdentity`, `NullFeedbackSource` |
| `Backend` | `Moba.Backend` | `Common`, `Domain`, `Feedback.Base`, `Sound`, `Speech.Base` | `FeedbackSourceComposer` (per-runtime `lease.Z21` in `ProjectRuntimeFactory`, singleton `IZ21` fallback via `TryAddSingleton` in `MobaBackendServiceCollectionExtensions`), `Z21OccupancyFeedbackSource`, `SimulatedRfidFeedbackSource`, `SimulatedCameraFeedbackSource`, `InPortCounterService` in-place diff reconciliation & UTC timestamp pipeline, `JourneyManager` filter matching & local-time projection, `ProjectDiagnosticsService` (`AppSettings` injection + port/vehicle checks), `ActionExecutionContext.SourceFeedback`, `MobaRuntimeSnapshotBuilder` source health projection |
| `SharedUI` | `Moba.SharedUI` | `Backend`, `Common`, `MOBAdisplay`, `TrackPlan.Renderer`, `TrackPlan.Editor` | `MobileServiceCollectionExtensions` (`IFeedbackSourceComposer` registration), `InPortCounterViewModel` / `SystemStatusViewModel` / `MauiViewModel` source, vehicle, and health projection |
| `Test` | `Moba.Test` | All product libraries | `Test/Feedback/` (mapped to active `backend` Stryker lane), `Test/Backend/`, `Test/Architecture/` |

**Slice Breakdown**:

1. **Slice 1A — `Domain` Feedback Models & `Feedback.Base` Contract Library (`<= 25` files / `<= 400` lines)**:
   - Add `FeedbackSourceType`, `FeedbackSourceConnectionState`, `FeedbackSourceDefinition`, `FeedbackPortMapping` (`AllowSharedInPort = false`), and `FeedbackVehicleBinding` to `Domain/` (`Domain/Project.cs` defaulting `FeedbackSources` and `FeedbackVehicleBindings` to `[]`).
   - Create `Feedback.Base/Feedback.Base.csproj` (`net10.0`, referencing `Domain` only) with `IFeedbackSource` (`UpdateVehicleBindings`, `CurrentHealth`, `HealthChanged`), `IFeedbackSourceProvider`, `FeedbackSourceConfig`, `FeedbackSourceCapabilities`, `FeedbackSourceHealth`, `FeedbackRawObservation`, `FeedbackCountedObservation`, `FeedbackVehicleIdentity`, and `NullFeedbackSource` (stabilizing the full contract upfront without needing breaking edits in Slice 2).
   - Register `Feedback.Base` in `Moba.slnx`, `Backend/Backend.csproj`, `docs/developer/ARCHITECTURE.md`, `Test/Test.csproj`, `MutationTest/mutation-lanes.json` (`feedback-base` as `planned` matching `sound`; `Test/Feedback` intentionally mapped to active `backend` lane to satisfy `Test-MutationLaneCoverage.ps1` while `backend` mutates `Backend.csproj`), and `MutationTest/Backend/Backend.MutationTests.csproj`, plus contract unit tests in `Test/Feedback/FeedbackContractsTests.cs`.
2. **Slice 1B — Z21 Occupancy Adapter, `FeedbackSourceComposer` & `InPortCounterService` Normalization (`<= 25` files / `<= 400` lines)**:
   - Implement `Z21OccupancyFeedbackSource` (`IFeedbackSource` + `IFeedbackSourceProvider`) and `FeedbackSourceComposer` (`"__default-z21-rbus__"` when `Project.FeedbackSources` is empty) in `Backend/Service/Feedback/`, adapt `InPortCounterService` as the sole source-subscription owner (`ConfigureProjectSourcesAsync` diffing by `(SourceInstanceId, ConfigFingerprint)` in `Backend/Service/InPortCounterService.Projects.cs`, awaited from `ActivateProjectCoreAsync` and newly async `UpdateProjectCoreAsync` in `Backend/Service/MobaRuntimeService.RuntimeApi.cs`), and convert `JourneyManager` `LastFeedbackTime` via `_timeProvider.LocalTimeZone`.
   - Build a per-runtime `FeedbackSourceComposer` with `lease.Z21` in `Backend/Service/ProjectRuntimes/ProjectRuntimeFactory.cs`, register `TryAddSingleton<IFeedbackSourceComposer>` in `Backend/Extensions/MobaBackendServiceCollectionExtensions.cs` / `SharedUI/Mobile/MobileServiceCollectionExtensions.cs`, and update `Test/Helpers/TestRuntimes.cs` + `Test/Feedback/InPortCounterNormalizationTests.cs` (two-runtime/two-Z21 isolation, in-place retention on `UpdateProjectAsync`, mobile `PerProject` attachment).
3. **Slice 1C — Unified Downstream Consumers, `SimulateFeedbackAsync` & `FeedbackCountedObservation` (`<= 25` files / `<= 400` lines)**:
   - Replace `InPortCountedEventArgs` cleanly with `FeedbackCountedObservation` across `InPortCounterService`, `JourneyManager`, and tests (zero legacy shims), and make `InPortCounterService` / the unified feedback pipeline the sole publisher of `FeedbackReceivedEvent` (enriched with `SourceType` and resolved `LocomotiveId`) and `FeedbackStateChangedEvent` for active configured sources.
   - Migrate `Backend/Manager/PlatformManager.cs` off raw `IZ21.Received`, route `TrackPlanRailroadStateProjector`, `LocomotiveWhistleAutomationService`, `TrackPlanFeedbackHighlighter`, `CoreRecordingEventMappers`, and `InterlockingRuntimeService` exclusively through the unified feedback stream (removing direct R-BUS bypass publications in `Z21.Receive.cs` / `Z21.Diagnostics.cs`), and update `MobaRuntimeService.SimulateFeedbackAsync` to inject a normalized `FeedbackRawObservation` (`Occupancy`, `"__simulated__"`) into `InPortCounterService`.
4. **Slice 2 — Simulated RFID/Camera Providers & `ProjectDiagnosticsService` Validation (`<= 25` files / `<= 400` lines)**:
   - Extend `FeedbackSourceComposer` to instantiate configured `Project.FeedbackSources` entries by `ProviderKey` when non-empty and suppress unapproved shared-`InPort` collisions (`Faulted` health); inject `AppSettings` into `Backend/Service/Validation/ProjectDiagnosticsService.cs` and add port/provider/vehicle diagnostics.
   - Implement `SimulatedRfidFeedbackSource` and `SimulatedCameraFeedbackSource` using injected `TimeProvider` for pass-window burst deduplication, sequence-based retransmission/out-of-order rejection, reconnect stationary-tag suppression, in-place `UpdateVehicleBindings`, arrival-order acceptance of genuinely new delayed frames, `FeedbackSourceHealth` transitions, and `Known`/`Unknown`/`Ambiguous` vehicle resolution.
5. **Slice 3 — JourneyEvent Conditions, Workflow Context, Source Health Snapshots & Docs (`<= 25` files / `<= 400` lines)**:
   - Extend `JourneyEvent` with optional `RequiredSourceType` and `RequiredLocomotiveId`; update `JourneyManager` matching so locomotive-constrained events match `Known(RequiredLocomotiveId)` only.
   - Add `FeedbackCountedObservation? SourceFeedback` on `Backend/Service/ActionExecutionContext.cs`, `LastSourceType` / `LastLocomotiveId` on `Contracts/Runtime/InPortCounterSnapshot.cs`, and `FeedbackSourceStatusSnapshot` on `MobaRuntimeSnapshot.FeedbackSources` (projected via `MobaRuntimeSnapshotBuilder`).
   - Update `docs/developer/ARCHITECTURE.md`, `docs/wiki/MOBAFLOW-USER-GUIDE.md`, and delete completed `plans/issue-142-modular-feedback.md` when closing `#142`.

## Validation Strategy

- **Automated tests**:
  - `Test/Architecture/SolutionArchitectureTests.cs` (dependency table parity, no UI/SDK leakage in `Feedback.Base`).
  - `Test/Backend/InPortCounterServiceTests.cs` & `PersistentInPortCounterTests.cs` (existing occupancy, timer filter, `Set`/`ResetAll`, pre-load buffering, saturation, corrupt-store recovery).
  - New `Test/Feedback/InPortCounterNormalizationTests.cs`, `Test/Feedback/SimulatedFeedbackSourcesTests.cs`, `Test/Feedback/FeedbackPortMappingDiagnosticsTests.cs`, and `Test/Feedback/ModularFeedbackAcceptanceTests.cs` covering all 9 matrix scenarios from `plans/issue-142-modular-feedback.md`.
- **Builds**:
  - `dotnet build Feedback.Base/Feedback.Base.csproj -c Release -p:MobaAnalyzerGate=true`
  - `dotnet build MOBApi/MOBApi.csproj -c Release`
  - `dotnet build MOBAflow/MOBAflow.csproj -c FastDebug -p:BuildMOBApiDependency=false -p:CopyMOBApiToOutput=false`
  - `dotnet build MOBAsmart/MOBAsmart.csproj -f net10.0-android -c FastDebug`
- **Regression & mutation checks**:
  - `dotnet test Test/Test.csproj -p:TargetFrameworks=net10.0 -f net10.0`
  - `dotnet test Test/Test.csproj -f net10.0-windows10.0.22621.0`
  - `./scripts/Test-AnalyzerBaseline.ps1`, `./scripts/Test-MutationLaneCoverage.ps1`, and affected active Stryker lanes (`domain`, `contracts`, `backend` — which compiles `Test/Feedback/**`).
- **Manual checks**: None required for Slices 1–2 (pure contract/backend); Slice 3 inspects Light/Dark Event Manager / Counter display only if UI bindings are added (with explicit user launch approval if interactive).
- **Secrets scan**: Deterministic secrets check across all changed files prior to commit.
- **Sonar gates**: Post-merge GitHub CI (`quality.yml`) and SonarCloud `branch=main` verified at `0` OPEN/CONFIRMED issues.
- **Issue traceability**: Commits use `Refs #142` for intermediate slices and `Closes #142` on the final slice after deleting `plans/issue-142-modular-feedback.md`.

## Complexity Tracking

No Constitution Check violations. Creating `Feedback.Base.csproj` in Slice 1A (before out-of-`Backend` hardware/AI SDK adapters ship in follow-up issues) is an intentional upfront Tier 3 contract per `ADR-0001` §3.1 and §4.1.4: `#141` and `#142` explicitly require proving the cross-assembly `IFeedbackSource` / `IFeedbackSourceProvider` seam first (analogous to `#136` `Speech.Base`) so future `Feedback.<Vendor>` libraries register in `MOBAflow` DI without refactoring `Backend` or polluting `MOBAsmart` and `MOBApi`.
