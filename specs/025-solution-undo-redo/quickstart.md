# Quickstart & Validation Guide: Shared Solution-Wide Undo/Redo (`#137`)

**Source Issue**: [#137](https://github.com/ahuelsmann/MOBAflow/issues/137) | **Related**: [#130](https://github.com/ahuelsmann/MOBAflow/issues/130), [#139](https://github.com/ahuelsmann/MOBAflow/issues/139), [ADR-0001](../../docs/developer/adr/ADR-0001-modularization-and-component-boundaries.md)

Run all commands from the task worktree root. Never launch `MOBAflow.exe` or connect live railroad hardware without explicit user authorization.

## 1. Governance & Documentation Checks (Runnable Immediately)

```powershell
./scripts/Test-SpecKitGovernance.Tests.ps1
./scripts/Test-SpecKitGovernance.ps1 -Mode PullRequest -BaseRef github/main
./scripts/Test-DocumentationLinks.ps1
./scripts/Test-LineEndings.ps1
python -B scripts/Test-DocumentationConsistency.py
```

## 2. Portable Build, Architecture & History Unit Tests (Slices 1–4)

```powershell
dotnet build SharedUI/SharedUI.csproj -c Release -p:MobaAnalyzerGate=true
dotnet build TrackPlan.Editor/TrackPlan.Editor.csproj -c Release -p:MobaAnalyzerGate=true
dotnet test Test/Test.csproj -p:TargetFrameworks=net10.0 -f net10.0 --filter "FullyQualifiedName~SolutionHistory|FullyQualifiedName~SolutionSession|FullyQualifiedName~EventManagerEventPlan|FullyQualifiedName~MultiPageUndoRedo|FullyQualifiedName~SolutionArchitectureTests|FullyQualifiedName~AccessibleNameArchitectureTests"
dotnet test Test/Test.csproj -p:TargetFrameworks=net10.0 -f net10.0
```

Expected:
- `SolutionArchitectureTests` confirms `SharedUI/Interface` and `SharedUI/Service` remain platform-neutral (`net10.0`, zero WinUI/MAUI types, zero third-party history NuGet packages).
- `SolutionHistoryServiceTests` & `SolutionSessionHistoryTests` verify `100`-step eviction, `WeakReference` GC cleanup, coalescing, rollback on uncommitted scopes, skip-with-message on missing targets, zero Z21 hardware commands, and unchanged `FileInPortCounterStore` counts.
- `MultiPageUndoRedoAcceptanceTests` (portable `net10.0`) verifies cross-page Undo/Redo across `Locomotives`, `Journeys`, `EventManager`, `Workflows`, `SignalBox`, `Timetable`, and `TrackPlan` through one shared `ISolutionHistoryService`; `MatrixPageViewModel` / `View5x5` history tests run under the Windows target (`net10.0-windows10.0.22621.0`).

## 3. Windows & Android Compile Checks + Quality Gates

```powershell
dotnet restore MOBAflow/MOBAflow.csproj
dotnet build MOBAflow/MOBAflow.csproj -c FastDebug --no-restore -p:BuildMOBApiDependency=false -p:CopyMOBApiToOutput=false
dotnet test Test/Test.csproj -f net10.0-windows10.0.22621.0

dotnet restore MOBAsmart/MOBAsmart.csproj
dotnet build MOBAsmart/MOBAsmart.csproj -f net10.0-android -c FastDebug --no-restore

dotnet format whitespace --folder . --verify-no-changes --exclude .nuget MOBAdisplay/esp32
./scripts/Test-AnalyzerBaseline.ps1
./scripts/Test-MutationLaneCoverage.ps1
```

## 4. Practical UI Check Scope (Interactive, Only With Explicit Launch Authorization)

When authorized to launch `MOBAflow.exe` in final desktop verification:
1. Verify shell toolbar Undo and Redo buttons show enabled state, step descriptions in tooltips (`"Undo: ..."` / `"Redo: ..."`), and high-contrast/Narrator accessible names in Light, Dark, and HighContrast themes.
2. Edit a locomotive name in a `TextBox` and press `Ctrl+Z` **while focus stays in the `TextBox`**: confirm native text undo occurs without triggering global solution undo. Move focus away (LostFocus), press `Ctrl+Z` outside any text box, and confirm one single step undoes the rename.
3. Perform edits across `Locomotives`, `Journeys`, `EventManager`, and `TrackPlan` (including a pointer drag group move on `TrackPlanPage`), then press `Ctrl+Z` / `Ctrl+Y` repeatedly and verify consistent cross-page Undo/Redo and auto-save status without triggering Z21 commands or changing `InPort` counters.
