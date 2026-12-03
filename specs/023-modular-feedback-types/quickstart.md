# Quickstart & Validation Guide: Modular Feedback Types (`#142`)

**Source Issue**: [#142](https://github.com/ahuelsmann/MOBAflow/issues/142) | **ADR**: [ADR-0001](../../docs/developer/adr/ADR-0001-modularization-and-component-boundaries.md)

Run all commands from the task worktree root. Never launch `MOBAflow.exe` or connect live railroad hardware without explicit user authorization.

## 1. Governance & Documentation Checks (Runnable Immediately)

```powershell
./scripts/Test-SpecKitGovernance.Tests.ps1
./scripts/Test-SpecKitGovernance.ps1 -Mode PullRequest -BaseRef github/main
./scripts/Test-DocumentationLinks.ps1
./scripts/Test-LineEndings.ps1 -Staged
```

## 2. Portable Build, Architecture & Feedback Unit Tests (Slices 1–3)

```powershell
dotnet build Feedback.Base/Feedback.Base.csproj -c Release -p:MobaAnalyzerGate=true
dotnet build MOBApi/MOBApi.csproj -c Release
dotnet test Test/Test.csproj -p:TargetFrameworks=net10.0 -f net10.0 --filter "FullyQualifiedName~SolutionArchitectureTests|FullyQualifiedName~InPortCounter|FullyQualifiedName~JourneyEventPlan|FullyQualifiedName~Feedback"
dotnet test Test/Test.csproj -p:TargetFrameworks=net10.0 -f net10.0
```

Expected:
- `SolutionArchitectureTests` confirms `Feedback.Base` references only `Domain` and contains zero `Common`, UI, or vendor SDK packages.
- All baseline Z21 R-BUS counter, persistence, `PlatformManager`, track-plan highlighting, whistle, recording, and `ProjectRuntimeHost` tests pass alongside the new multi-instance RFID/camera deduplication and vehicle-identity acceptance fixtures.

## 3. Windows & Android Compile Checks + Quality Gates

```powershell
dotnet restore MOBAflow/MOBAflow.csproj
dotnet build MOBAflow/MOBAflow.csproj -c FastDebug --no-restore -p:BuildMOBApiDependency=false -p:CopyMOBApiToOutput=false
dotnet test Test/Test.csproj -f net10.0-windows10.0.22621.0

dotnet restore MOBAsmart/MOBAsmart.csproj
dotnet build MOBAsmart/MOBAsmart.csproj -f net10.0-android -c FastDebug --no-restore

dotnet format whitespace --folder . --verify-no-changes --exclude .nuget MOBAdisplay/esp32
./scripts/Test-MutationLaneCoverage.ps1
```

## 4. Adding a New Feedback Provider (Contributor Recipe)

1. For built-in deterministic or protocol-free sources, implement `IFeedbackSource` and `IFeedbackSourceProvider` (`Moba.Feedback.Base`) in `Backend/Service/Feedback/` and register the provider in `MobaBackendServiceCollectionExtensions`.
2. For hardware/cloud providers requiring external SDKs (USB/serial RFID, OpenCV/ONNX/Azure Vision), create a dedicated `Feedback.<Provider>/Feedback.<Provider>.csproj` referencing `Feedback.Base` only, add it to `Moba.slnx`, `docs/developer/ARCHITECTURE.md` (`### Project dependency rules`), and `MutationTest/mutation-lanes.json`, and register its `IFeedbackSourceProvider` in `MobaWinUiServiceCollectionExtensions` (`FeedbackSourceComposer` resolves `IEnumerable<IFeedbackSourceProvider>` by `ProviderKey` without `Backend` referencing `Feedback.<Provider>`, keeping `MOBAsmart` and `MOBApi` free of desktop SDKs).
3. Emit `FeedbackRawObservation` with the mapped 1-based `InPort`, `FeedbackVehicleIdentity`, and `CorrelationId` — never maintain a separate counter or authoritative timestamp inside the provider (`InPortCounterService` stamps `ObservedAtUtc` via `TimeProvider.GetUtcNow()` and increments the project counter once).
