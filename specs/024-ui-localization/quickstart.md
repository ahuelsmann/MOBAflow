# Quickstart & Validation Guide: UI Localization (`#140`)

**Source Issue**: [#140](https://github.com/ahuelsmann/MOBAflow/issues/140) | **ADR**: [ADR-0001](../../docs/developer/adr/ADR-0001-modularization-and-component-boundaries.md)

Run all commands from the task worktree root. Never launch `MOBAflow.exe` or deploy to Android devices without explicit user authorization.

## 1. Governance & Documentation Checks (Runnable Immediately)

```powershell
./scripts/Test-SpecKitGovernance.Tests.ps1
./scripts/Test-SpecKitGovernance.ps1 -Mode PullRequest -BaseRef github/main
./scripts/Test-InstructionConsistency.ps1
./scripts/Test-DocumentationLinks.ps1
./scripts/Test-LineEndings.ps1 -Staged
```

## 2. Resource Generation & Localization Integrity Checks (Slice 1+)

```powershell
./scripts/Update-LocalizationResources.ps1
./scripts/Test-LocalizationResources.ps1
./scripts/Test-LocalizationResources.Tests.ps1
```

Expected:
- `MOBAflow/Strings/en-US/Resources.resw` and `MOBAflow/Strings/de-DE/Resources.resw` match `SharedUI/Localization/UiStrings*.resx` + `WinUiResourceMap.json` byte-for-byte.
- Zero missing/duplicate/empty keys and 100% composite placeholder (`{0}`, `{1}`) parity between `en-US` and `de-DE`.

## 3. Portable, Windows & Android Builds + Architecture Guard

```powershell
dotnet test Test/Test.csproj -p:TargetFrameworks=net10.0 -f net10.0 --filter "FullyQualifiedName~UiLocalization|FullyQualifiedName~SolutionArchitectureTests"
dotnet test Test/Test.csproj -p:TargetFrameworks=net10.0 -f net10.0

dotnet restore MOBAflow/MOBAflow.csproj
dotnet build MOBAflow/MOBAflow.csproj -c FastDebug --no-restore -p:BuildMOBApiDependency=false -p:CopyMOBApiToOutput=false
dotnet test Test/Test.csproj -f net10.0-windows10.0.22621.0

dotnet restore MOBAsmart/MOBAsmart.csproj
dotnet build MOBAsmart/MOBAsmart.csproj -f net10.0-android -c FastDebug --no-restore

dotnet format whitespace --folder . --verify-no-changes --exclude .nuget MOBAdisplay/esp32
```

## 4. Manual Acceptance Checklist (Only After Explicit User Launch Authorization)

1. **Main-toolbar `ComboBox` (`MOBAflow`)**: Confirm the language `ComboBox` appears next to the Dark/Light switch in `MainWindow.xaml`, is reachable via keyboard `Tab`, exposes a localized screenreader name, and shows `System`, `English`, and `Deutsch`.
2. **Restart semantics**: Switch from `English` to `Deutsch`; verify the non-blocking restart hint appears in English while the active session stays English, then close and relaunch to confirm German UI.
3. **Solution & TTS isolation**: Verify `solution.json` (project/journey/station names, schema version, dirty state) and `AppSettings.Speech` (`ProviderId`, `VoiceName`, `Language`) are untouched after switching UI language.
4. **Themes & scaling**: Inspect converted views in `Light`, `Dark`, and Windows `HighContrast` at 100% and 200% display scale (and >= 1.5x font scale on Android) to ensure longer German labels wrap or resize cleanly without clipping controls.
