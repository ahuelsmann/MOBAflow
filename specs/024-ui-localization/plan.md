# Implementation Plan: Multi-Language UI via Stable Language Resources, XAML Bindings, and Main-Toolbar Selector

**Branch**: `docs/speckit-141-142-140` | **Date**: 2026-12-03 | **Spec**: [spec.md](spec.md)

**GitHub Issue**: #140

**Spec Kit**: Required

**Status**: Draft — ready for sliced implementation

**Input**: Feature specification from [`specs/024-ui-localization/spec.md`](spec.md), maintainer's 2026-11-15 main-toolbar `ComboBox` requirement, and [`ADR-0001`](../../docs/developer/adr/ADR-0001-modularization-and-component-boundaries.md) ([#141](https://github.com/ahuelsmann/MOBAflow/issues/141)).

## Summary

Deliver English (`en-US` source/fallback) and German (`de-DE`) UI localization across `MOBAflow` (WinUI 3) and `MOBAsmart` (.NET MAUI) using a Tier 2 boundary inside `SharedUI` (`SharedUI/Localization/IUiLocalizer` + single-source `UiStrings.resx` / `UiStrings.de-DE.resx` + `SharedUI/Configuration/UiSettings.cs` `Localization.Language`). Project WinUI `x:Uid` property entries deterministically into `MOBAflow/Strings/{en-US,de-DE}/Resources.resw` via `WinUiResourceMap.json` and `scripts/Update-LocalizationResources.ps1`, expose MAUI XAML lookup via `TranslateExtension`, place a **language `ComboBox` in the `MainWindow.xaml` main toolbar** alongside the Dark/Light switch and file/simulation commands (persisted in `UiSettings.Localization.Language`, never in `Common` or `solution.json`), keep `#136` TTS settings untouched, and guard converted XAML files against hardcoded string regressions via `Test/Architecture/UiLocalizationArchitectureTests.cs`.

## Technical Context

**Language/Version**: .NET 10 / C# 14 (`global.json` SDK), PowerShell 7 (`scripts/`)

**Primary Dependencies**: Built-in `System.Resources.ResourceManager`, `System.Globalization.CultureInfo`, unpackaged Windows App SDK MRTCore (`Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride` — `MOBAflow.csproj` sets `WindowsPackageType=None`, so the `Microsoft.Windows.Globalization` namespace is required rather than packaged `Windows.Globalization`), `.NET MAUI` `IMarkupExtension<string>`, `CommunityToolkit.Mvvm`, and `System.Xml.Linq` (for XAML architecture tests). Zero new NuGet packages.

**Storage/Protocols**: Per-host `appsettings.json` (`Localization.Language`: `"system"` default, `"en-US"`, `"de-DE"` on `SharedUI/Configuration/UiSettings.cs`). Zero `Common`, `solution.json`, `MOBApi`, or Z21 protocol changes.

**Testing**: NUnit (`Test/SharedUI/`, `Test/MOBAflow/`, `Test/Architecture/UiLocalizationArchitectureTests.cs`), PowerShell isolated resource tool self-tests (`scripts/Test-LocalizationResources.Tests.ps1`), and Stryker.NET (`shared-ui` mutation lane).

**Target Platforms**: `SharedUI` (`net10.0`), `MOBAflow` (`net10.0-windows10.0.22621.0`), `MOBAsmart` (`net10.0-android`).

**Affected Layers**: `SharedUI/Configuration`, `SharedUI/Localization`, `SharedUI/Desktop/ViewModel`, `SharedUI/Mobile`, `MOBAflow` (`App.xaml.cs`, `MainWindow.xaml`, `Strings/`, all 22 pages + user-facing controls), `MOBAsmart` (`MauiProgram.cs`, `Localization/`, shell/pages/controls), `scripts/`, `Test/`, and repository instructions/docs.

**Performance Goals**: In-memory `ResourceManager` and MRTCore lookup with zero per-lookup file/network I/O; startup preference read executes once before window creation without sync-over-async.

**Data and API Effects**:
- Adds `UiLocalizationSettings` (`Localization.Language`, default `"system"`) on `SharedUI/Configuration/UiSettings.cs`, normalized on read/set. `Common` remains completely free of UI settings types per `RF-26`.
- No migration or legacy fields; `solution.json`, Undo/Redo, and `AppSettings.Speech` remain untouched.

**Scale/Scope**: Incremental Master-Merge sub-slices (`<= 25` files / `<= 400` lines per slice per `AGENTS.md`, splitting any sub-slice further if `.resx` + `.resw` + XAML deltas approach `400` lines): `Slice 1A-docs` (pure instruction/constitution policy update), `Slice 1A-code` (`UiSettings.Localization`, `IUiLocalizer`, `.resx`/`.resw` scripts & unit tests), `Slice 1B` (WinUI PRI/startup culture + `MainWindow.xaml` main-toolbar `ComboBox`), `Slice 1C` (remaining `MainWindow.xaml` shell, `NavigationRegistration`, `HelpPage`, `InfoPage` + `UiLocalizationArchitectureTests`), `Slice 1D` (`MOBAsmart` startup, `TranslateExtension`, mobile shell/tabs), followed by `Slices 2A/2B`, `3A`, `3B-1..3B-3`, `4A/4B`, `5A-1/5A-2`, and `5B` covering every remaining view, template, control, and ViewModel in [`spec.md`](spec.md#complete-surface-coverage-plan-mobaflow--mobasmart).

## Constitution Check

*GATE: Verified against `.specify/memory/constitution.md` v4.1.0, `AGENTS.md`, and `ADR-0001`.*

- [x] Layer and platform boundaries are preserved (`SharedUI` uses zero WinUI/MAUI types; `UiLocalizationSettings` lives on `UiSettings` in `SharedUI/Configuration`, not `Common`; `"SharedUI/Localization"` is added to `SolutionArchitectureTests.neutralSharedUiFolders`).
- [x] EventBus UI-thread marshalling remains centralized in `UiThreadEventBusDecorator`.
- [x] Async settings persistence uses `await` via `ISettingsService` without `.Result` or `.Wait()`.
- [x] Toolbar `ComboBox`, Settings controls, and mobile language picker bind through `SettingsPageViewModel` (desktop) and `MauiViewModel` (mobile) commands and properties, using `ThemeResource` brushes across `Light`, `Dark`, and `HighContrast`.
- [x] Policy alignment for UI strings: `Slice 1A-docs` explicitly amends the English-only UI rule across `AGENTS.md`, `.specify/memory/constitution.md`, `.github/instructions/winui.instructions.md`, `.github/instructions/maui.instructions.md`, `.github/instructions/no-special-chars.instructions.md`, `.github/instructions/fluent-design.instructions.md`, `.specify/templates/overrides/plan-template.md`, and `.specify/templates/overrides/tasks-template.md` so English (`en-US`) remains the mandatory complete source/fallback resource, domain/sample defaults, logs, and code identifiers remain English, and converted UI views render the selected display language (`en-US` / `de-DE`).
- [x] Data and API effects are explicit (`UiSettings.Localization.Language` only; zero `solution.json` or TTS coupling).
- [x] Meaningful unit, architecture, and tooling tests cover startup culture resolution, fallback, composite formatting, save rollback, resource parity, and unlocalized XAML regression detection.
- [x] Validation commands follow `AGENTS.md` across portable, Windows, and Android targets.
- [x] Reuses `UiSettings`, `ISettingsService`, `SettingsPageViewModel` (already exposed on `MainWindowViewModel.SettingsPage` in `MainWindow.xaml`), `MauiViewModel`, `IUiDispatcher`, and constructor DI.
- [x] Both `spec.md` and `plan.md` reference `#140`.
- [x] Spec Kit artifacts live under `specs/024-ui-localization/`.
- [x] Changed files pass deterministic secrets scanning before commit.
- [x] SonarCloud runs only through GitHub CI on `main` (`0` OPEN/CONFIRMED issues).

## Project Structure

### Documentation (this feature)

```text
specs/024-ui-localization/
|-- spec.md
|-- plan.md
|-- quickstart.md
`-- tasks.md
```

### Source Code Layout

```text
SharedUI/
|-- Configuration/
|   |-- UiSettings.cs                        # Adds UiLocalizationSettings Localization { get; set; } = new()
|   `-- UiLocalizationSettings.cs            # Normalized Language ("system" | "en-US" | "de-DE")
|-- Localization/                            # Added to SolutionArchitectureTests neutralSharedUiFolders
|   |-- IUiLocalizer.cs                      # Platform-neutral string & DisplayCulture formatting port
|   |-- UiLanguagePolicy.cs                  # Preference normalization & OS culture -> en-US/de-DE resolution
|   |-- UiLocalizer.cs                       # ResourceManager implementation with guaranteed en-US fallback
|   |-- UiStrings.resx                       # Canonical English (en-US) source strings + translator comments
|   |-- UiStrings.de-DE.resx                 # Canonical German (de-DE) translations
|   `-- WinUiResourceMap.json                # Explicit x:Uid property -> UiStrings key projection map
|-- Desktop/ViewModel/
|   `-- SettingsPageViewModel.cs             # Exposes toolbar/Settings LanguageOptions, SelectedUiLanguageOption, async save & restart hint
`-- Mobile/
    `-- MauiViewModel.cs                     # Exposes mobile language options, async save & restart hint

MOBAflow/
|-- App.xaml / App.xaml.cs                   # Localized converter resources (2A) + early OS UI culture capture & PrimaryLanguageOverride (1B)
|-- appsettings.schema.json                  # Documents Localization.Language ("system" | "en-US" | "de-DE")
|-- Strings/
|   |-- en-US/Resources.resw                 # Generated by scripts/Update-LocalizationResources.ps1
|   `-- de-DE/Resources.resw                 # Generated by scripts/Update-LocalizationResources.ps1
|-- Service/NavigationRegistration.cs        # Localized navigation titles/tooltips via IUiLocalizer
|-- Converter/TrackNumberConverter.cs        # Localized track label formatting via IUiLocalizer (Slice 4A)
|-- View/AccessibleCanvas.cs                 # Localized UIA canvas peer names via IUiLocalizer (Slice 5A-2)
`-- View/MainWindow.xaml                     # Main-toolbar language ComboBox, *-constrained CommandBar overflow, Polite shell InfoBar/TeachingTip

MOBAsmart/
|-- MauiProgram.cs                           # Startup UI culture application before AppShell
|-- Localization/TranslateExtension.cs       # Compiled-binding-compatible {loc:Translate Key=...} markup extension
|-- Converter/LocomotiveCardDescriptionConverter.cs # Localized TalkBack card summary via IUiLocalizer (Slice 5B)
`-- MainPage.xaml / View/*.xaml              # Mobile language selector & localized shell/tab/page chrome

scripts/
|-- Update-LocalizationResources.ps1         # Deterministic .resx + WinUiResourceMap.json -> .resw generator
|-- Test-LocalizationResources.ps1           # Key parity, placeholder, map, and .resw freshness gate (wired into quality.yml)
`-- Test-LocalizationResources.Tests.ps1     # Isolated negative/positive fixture tests

Test/
|-- SharedUI/UiLocalizationTests.cs          # Policy, fallback, composite format, save/rollback, TTS/Solution isolation
`-- Architecture/
    |-- SolutionArchitectureTests.cs         # Add "SharedUI/Localization" to neutralSharedUiFolders
    |-- AccessibleNameArchitectureTests.cs   # Validate x:Uid accessible names via WinUiResourceMap.json (never tooltip-only)
    `-- UiLocalizationArchitectureTests.cs   # Rejects raw user-visible literal strings in converted XAML & C# files
```

**Key Design Decisions**:

1. **Main-Toolbar `ComboBox`, Responsive Overflow & Non-Blocking Shell Presenter (`MOBAflow/View/MainWindow.xaml`)**:
   - `MainWindow.xaml` already binds `ViewModel.SettingsPage.IsDarkMode` on the left side of the top toolbar row (`Grid.Row="0"` inside `MainNavigation`) opposite the right-aligned `CommandBar` (`New`, `Open`, `Simulate`, `InPort` `NumberBox`, `Reset`).
   - Placing a compact `ComboBox` (`x:Uid="MainToolbarLanguageComboBox"`, `AutomationProperties.Name` + `ToolTipService.ToolTip` localized, bound to `ViewModel.SettingsPage.LanguageOptions` and `SelectedUiLanguageOption`) in the left horizontal `StackPanel` right next to the Dark/Light `ToggleSwitch` satisfies the maintainer's 2026-11-15 note without shell-to-page coupling (`MainWindowViewModel` already exposes `SettingsPage` per `RF-24` Slice 1), while changing the toolbar row's `ColumnDefinitions` from `Auto,*,Auto` to `Auto,*` (placing the right-aligned `CommandBar` inside the `*`-constrained column) ensures WinUI `CommandBar` measures with finite width and collapses items into `...` overflow at narrow window widths (`600-960px`) or 200% German text scale instead of clipping.
   - Adding a dedicated closable, `AutomationProperties.LiveSetting="Polite"` shell `InfoBar` / `TeachingTip` in `MainWindow.xaml` bound to `ViewModel.SettingsPage` (strictly separate from the non-closable `Assertive` safety-critical `OperatingStateInfoBar` reserved for Z21 Fail-Safe) ensures the localized restart hint and any `appsettings.json` write-failure message appear regardless of which page is open.
   - Coordinate lock ownership on `MOBAflow/View/MainWindow.xaml` and `Test/Architecture/` via `SwarmBus` (`bus_locks`) before starting Slice 1B code.
2. **Startup Culture & Unpackaged PRI Verification**:
   - Set `<DefaultLanguage>en-US</DefaultLanguage>` in `MOBAflow/MOBAflow.csproj` (`Microsoft.WindowsAppSDK` `2.7.0`, `WindowsPackageType=None`, `EnableMsixTooling=false` in `Debug`) and verify as a concrete Slice 1B acceptance check that `makepri dump` on the emitted `MOBAflow.pri` / `resources.pri` lists both `en-US` and `de-DE` `Resources/*` candidates across **`Debug`, `FastDebug`, and `Release`** configurations (enabling PRI generation targets in `Debug` if suppressed by `EnableMsixTooling=false`), and verify `Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride` compiles and applies in unpackaged Windows App SDK `2.7.0`.
   - Before setting `Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride` (mandatory in unpackaged Windows App SDK MRTCore because unpackaged MRT resolves by OS display language otherwise) in `MOBAflow/App.xaml.cs` prior to `InitializeComponent()`, capture the OS UI culture (`CultureInfo.InstalledUICulture` / pre-override `CurrentUICulture`) so `"system"` always reflects the real OS language rather than a previously cached override.
   - Read `Localization.Language` synchronously from the host's local `appsettings.json` path (pure small local file read with fallback to `"system"` on missing/malformed JSON — no `Task.Result` over async services), then apply `Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride` (WinUI) and `DefaultThreadCurrentUICulture` / `CurrentUICulture` (both hosts) while leaving `CurrentCulture` untouched.
3. **Architecture Guard & `RF-16` Accessibility Alignment (`UiLocalizationArchitectureTests` + `AccessibleNameArchitectureTests`)**:
   - Parses every XAML file in the `ConvertedXamlViews` manifest (including `MOBAflow/App.xaml` in `Slice 2A` for its `ExitSideConverter`/`PinTooltipConverter`/`BoolToAutoStartLabelConverter` resources and `MOBAflow/Resources/EntityTemplates.xaml` on `Slice 3B-3` completion) using `XDocument.Load(..., LoadOptions.SetLineInfo)` and inspects all 17 user-facing/accessibility attributes (`Text`, `Content`, `Header`, `Label`, `Title`, `Message`, `PlaceholderText`, `Placeholder`, `OffContent`, `OnContent`, `TrueValue`, `FalseValue`, `ToolTipService.ToolTip`, `AutomationProperties.Name`, `AutomationProperties.HelpText`, `SemanticProperties.Description`, `SemanticProperties.Hint`). Allows `{x:Bind ...}`, `{Binding ...}`, `{StaticResource ...}`, `{ThemeResource ...}`, `{TemplateBinding ...}`, `{loc:Translate ...}`, `x:Uid` entries covered by `WinUiResourceMap.json`, and minimal invariants (`"MOBAflow"`, schematic `"FM"`, symbol font hex glyphs).
   - Updates `Test/Architecture/AccessibleNameArchitectureTests.cs` (`HasAccessibleName`, `ToggleSwitchHasAccessibleName`, `HasWinUiUiAutomationName`, `HasExplicitAccessibleName`, `MainWindowButtons_HaveWinUiCompatibleAccessibleNames`, `MainWindow_BindsOperatingStateBadgeInfoBarAndFailSafeRelease`, `TrackPlanPageButtons_HaveWinUiCompatibleAccessibleNames`, and `AccessibleCanvas` assertions; reversing the tooltip-only `x:Uid` `[TestCase]` at line 282 and updating line 285 to pass only when mapped in `WinUiResourceMap.json`) in Slices 1B/1C/5A-2 so `x:Uid` elements satisfy `RF-16` only when `WinUiResourceMap.json` maps `.Content`, `.Label`, `.Header`, or `.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name` (never passing on tooltip-only `x:Uid`).
   - Parses every enrolled C# ViewModel/service/dialog/converter/UIA-peer/code-behind file in `ConvertedCSharpFiles` (covering every `SharedUI` file listed in [`spec.md`](spec.md#complete-surface-coverage-plan-mobaflow--mobasmart), including `SolutionSession.cs`, `MainWindowViewModel.Z21.cs`, `RecorderPageViewModel.cs`, `DisplayViewModel.cs`, `SignalBox*ViewModel.cs`, `InterlockingControlViewModel*.cs`, `Z21AssignmentViewModel.cs`, `LocomotiveManagementViewModel.cs`, `JourneyMapViewModel.cs`, `TrackNumberConverter.cs`, `LocomotiveCardDescriptionConverter.cs`, and `AccessibleCanvas.cs`) using Roslyn `CSharpSyntaxTree` and rejects string literals passed to `IDialogService` methods, returned from user-facing converters/UIA peers, or assigned to user-facing status/title/error properties instead of `IUiLocalizer` (ignoring `[LoggerMessage]` templates, exception parameter names, and settings/wire keys). `Backend/Service/Validation/ProjectDiagnosticsService.cs` emits invariant `RuleCode` values on every user-facing diagnostic finding so `ProjectDiagnosticsViewModel` localizes via `IUiLocalizer`.

## Validation Strategy

- **Automated tests**:
  - `scripts/Test-LocalizationResources.Tests.ps1` and `scripts/Test-LocalizationResources.ps1` (wired into `.github/workflows/quality.yml`).
  - `Test/SharedUI/UiLocalizationTests.cs` (OS German family `de-DE`/`de-AT`/`de-CH` vs non-German fallback, explicit `en-US`/`de-DE`, missing-key fallback, reordered `{1}`/`{0}` placeholders, `DisplayCulture` decimal/date formatting without mutating `CurrentCulture`, async save & I/O failure rollback, unchanged `Solution` & `AppSettings.Speech`).
  - `Test/Architecture/SolutionArchitectureTests.cs` & `Test/Architecture/UiLocalizationArchitectureTests.cs`.
- **Builds**:
  - `dotnet build SharedUI/SharedUI.csproj -c Release -p:MobaAnalyzerGate=true`
  - `dotnet restore MOBAflow/MOBAflow.csproj && dotnet build MOBAflow/MOBAflow.csproj -c FastDebug --no-restore -p:BuildMOBApiDependency=false -p:CopyMOBApiToOutput=false`
  - `dotnet restore MOBAsmart/MOBAsmart.csproj && dotnet build MOBAsmart/MOBAsmart.csproj -f net10.0-android -c FastDebug --no-restore`
- **Regression & mutation checks**:
  - `dotnet test Test/Test.csproj -p:TargetFrameworks=net10.0 -f net10.0`
  - `dotnet test Test/Test.csproj -f net10.0-windows10.0.22621.0`
  - `./scripts/Test-InstructionConsistency.ps1`, `./scripts/Test-AnalyzerBaseline.ps1`, `./scripts/Test-MutationLaneCoverage.ps1`, and Stryker on `shared-ui`.
- **Manual checks (only with explicit user launch approval)**:
  - Verify toolbar `ComboBox` selection, restart banner, `Light` / `Dark` / `HighContrast` themes, keyboard Tab/Arrow navigation, Narrator accessible names, 200% Windows scaling, and >= 1.5x Android font scaling.
- **Secrets scan**: Deterministic secrets scan on all changed files before commit.
- **Sonar gates**: Post-merge GitHub CI (`quality.yml`) and SonarCloud `branch=main` verified at `0` OPEN/CONFIRMED issues.
- **Issue traceability**: Slices use `Refs #140` until every view and control in the Complete Surface Coverage Plan (`spec.md`) is enrolled in `UiLocalizationArchitectureTests` (`Closes #140`).

## Complexity Tracking

No unapproved Constitution exceptions. `Slice 1A-docs` begins by amending Principle II of `.specify/memory/constitution.md` (`v4.1.0 -> v5.0.0`), `AGENTS.md`, the four instruction files (`winui`, `maui`, `no-special-chars`, `fluent-design`), and the Spec-Kit override templates as explicitly mandated in `#140`'s requirements (`"Die bestehende Repository-Regel für englische UI-Texte bei der Umsetzung ausdrücklich anpassen"`). Generating `.resw` from `SharedUI` `.resx` + `WinUiResourceMap.json` avoids maintaining duplicate English/German translations across WinUI and MAUI while satisfying MRTCore's `x:Uid` compile-time model.
