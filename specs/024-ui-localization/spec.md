# Feature Specification: Multi-Language UI via Stable Language Resources, XAML Bindings, and Main-Toolbar Selector

**Feature Directory**: `024-ui-localization`

**Source Issue**: #140

**Created**: 2026-12-03

**Status**: Draft — refreshed for post-RF-24/RF-26/RF-30 `main` and maintainer's 2026-11-15 main-toolbar requirement

**Spec Kit**: Required

**Input**: Localize MOBAflow (`WinUI 3`) and MOBAsmart (`.NET MAUI`) with English (`en-US`) as complete source/fallback language and German (`de-DE`) as first additional language, including a **language `ComboBox` in the main desktop toolbar** (maintainer requirement of 2026-11-15), single-source shared strings in `SharedUI`, UI-settings persistence on `SharedUI/Configuration/UiSettings.cs` (out of `Common` and `solution.json`), independence from `#136` TTS announcement settings, and an architecture guard against unlocalized UI strings in converted views. (Refreshes and supersedes the pre-RF-24 draft on `codex/issue-140-localization`.)

## Governance and Traceability *(mandatory)*

**GitHub Issue**: #140

**Related Work**:
- [#141](https://github.com/ahuelsmann/MOBAflow/issues/141) / [ADR-0001](../../docs/developer/adr/ADR-0001-modularization-and-component-boundaries.md): Tier 2 localization boundary (`IUiLocalizer` inside `SharedUI` without a separate `.csproj` or UI framework coupling).
- [#136](https://github.com/ahuelsmann/MOBAflow/issues/136) / [`specs/009-tts-providers`](../009-tts-providers/spec.md): TTS provider, voice, announcement language (`AppSettings.Speech.Language`), and announcement text remain strictly independent of UI display language.
- [#219](https://github.com/ahuelsmann/MOBAflow/issues/219) (`RF-24`), [#290](https://github.com/ahuelsmann/MOBAflow/issues/290) (`RF-26` `UiSettings` boundary), [#357](https://github.com/ahuelsmann/MOBAflow/issues/357) (`RF-08` compiled MAUI bindings), [#374](https://github.com/ahuelsmann/MOBAflow/issues/374) (`RF-16` accessible names & HighContrast), and [#452](https://github.com/ahuelsmann/MOBAflow/issues/452) (`RF-30` `Moba.SharedUI.Desktop` / `Moba.SharedUI.Mobile`).

**Affected Platforms**: `SharedUI` (`SharedUI/Configuration/UiSettings.cs`, `SharedUI/Localization`, desktop/mobile ViewModels & services), `MOBAflow` (WinUI 3 `MainWindow.xaml` toolbar `ComboBox`, `.resw` strings, startup MRTCore override, all 22 pages + controls), `MOBAsmart` (MAUI startup culture, markup adapter, shell/pages/controls), `scripts/` (resource generator & validator), and `Test` (unit + `Test/Architecture/` guard). `Domain`, `Contracts`, `Common`, `Backend`, and `MOBApi` remain untouched by UI settings/resources; `Backend/Service/Validation/ProjectDiagnosticsService.cs` emits invariant `RuleCode` identifiers on user-facing findings so `ProjectDiagnosticsViewModel` resolves localized templates via `IUiLocalizer` (falling back to the invariant English `Message` only if an unmapped diagnostic lacks a `RuleCode`).

**Out of Scope**:
- Hot/live runtime switching of already-instantiated XAML trees without a restart in v1 (explicitly optional per `#140`; changing the language persists immediately and applies cleanly on the next startup so active Z21 train runs are never interrupted).
- Languages beyond English (`en-US`) and German (`de-DE`) in initial delivery (architecture supports adding languages via additional `.resx` files and policy registration).
- Translating user-authored content in `solution.json` (project, station, locomotive, journey, or workflow names and announcement templates), shipped sample/master data (`data.json`), technical Serilog log messages, `MOBApi` wire payloads, Z21 protocol strings, or ESP32 firmware.

**Sensitive Data**: None. `UiSettings.Localization.Language` stores only `"system"`, `"en-US"`, or `"de-DE"`.

**Data and API Effects**:
- `SharedUI/Configuration/UiSettings.cs`: adds `public UiLocalizationSettings Localization { get; set; } = new();` with `public string Language { get; set; } = "system";` (persisted as `"Localization": { "Language": "system" }` in per-host `appsettings.json` via `ISettingsService`). Keeping `UiLocalizationSettings` on `UiSettings` preserves the `RF-26` `Common` boundary in `docs/developer/ARCHITECTURE.md` (`Common` holds zero UI preference types).
- Zero changes to `solution.json` schema (`Solution.CurrentSchemaVersion`), solution Undo/Redo history (`#137`), `Contracts`, `MOBApi` endpoints/hubs, Z21 behavior, safe speed-zero locomotive startup, or `AppSettings.Speech`.

## Terminology Clarification (`#140`)

- **Language resources (`Sprachressourcen`)**: Canonical key-value translation catalogues (`SharedUI/Localization/UiStrings.resx` for `en-US` and `UiStrings.de-DE.resx` for `de-DE`) containing human-language text, composite format placeholders, and translator context comments.
- **XAML resource references (`XAML-Ressourcenverweise`)**: Platform markup mechanisms that bind UI elements to language resources without hardcoding text — `x:Uid` against generated `MOBAflow/Strings/<locale>/Resources.resw` in WinUI 3 (MRTCore), `{loc:Translate Key=...}` markup extension in `.NET MAUI`, and `IUiLocalizer` properties/commands in `SharedUI` ViewModels. Distinct from WinUI/MAUI visual `ThemeResource` / `StaticResource` brushes and styles.

## Complete Surface Coverage Plan (`MOBAflow` & `MOBAsmart`)

Every active XAML window, page, shell, data-template dictionary, control, and user-facing ViewModel/dialog collaborator is assigned to strictly one slice sized within `AGENTS.md` limits (`<= 25` files and `<= 400` changed lines per slice, further splitting any sub-slice if `.resx` + `.resw` + XAML line deltas approach `400`) and enrolled in `Test/Architecture/UiLocalizationArchitectureTests.cs` when converted (`#140` closes only when all rows are enrolled):

| Slice | `MOBAflow` (Windows WinUI 3) | `MOBAsmart` (Android .NET MAUI) | `SharedUI` (Desktop / Mobile / Shared C#) |
| --- | --- | --- | --- |
| **Slice 1A-code (Engine & Config)** | `appsettings.schema.json` | *(none)* | `Configuration/UiSettings.cs`, `Configuration/UiLocalizationSettings.cs`, `Localization/{IUiLocalizer,UiLanguagePolicy,UiLocalizer,UiStrings*.resx,WinUiResourceMap.json}` |
| **Slice 1B (Desktop Startup & Main Toolbar)** | `MOBAflow.csproj` (`<DefaultLanguage>` + PRI check), `App.xaml.cs` (MRTCore override), `View/MainWindow.xaml` (**main-toolbar language `ComboBox`**, `*`-constrained `CommandBar` overflow column, closable `Polite` shell `InfoBar`/`TeachingTip`, top toolbar row) | *(none)* | `Desktop/ViewModel/SettingsPageViewModel.cs` (language options, async save/rollback, restart hint) |
| **Slice 1C (Desktop Shell, Help/Info & Guard)** | `View/MainWindow.xaml` (diagnostics expander & status bar; full `MainWindow.xaml` enrolled), `Service/NavigationRegistration.cs`, `View/HelpPage.xaml`, `View/InfoPage.xaml` | *(none)* | `Desktop/ViewModel/MainWindowViewModel{,.OperatingState,.PhotoAssignment,.Solution,.Z21}.cs`, `Desktop/Service/{OperatingStateEvaluator,SolutionSession}.cs` |
| **Slice 1D (Mobile Startup, Selector & Shell)** | *(none)* | `MauiProgram.cs`, `Localization/TranslateExtension.cs`, `AppShell.xaml`, `MainPage.xaml`, `View/AppTabHostPage.xaml`, `Controls/AppBottomTabBar.xaml`, `Controls/ConnectionStatusPanel.xaml` | `Mobile/MauiViewModel{,.BackgroundService,.ConnectionStatus,.MobaflowConnection,.Project,.Session,.SignalBox}.cs`, `Mobile/{MobileServiceCollectionExtensions,MobileSolutionContext,MobileSolutionStore,SolutionRemoteLoader}.cs` |
| **Slices 2A & 2B (Workspace, Settings, Diagnostics & Display)** | `2A`: `App.xaml` (`ExitSideConverter`, `PinTooltipConverter`, `BoolToAutoStartLabelConverter`), `View/OverviewPage.xaml`, `View/SolutionPage.xaml`, `Themes/Generic.xaml`; `2B`: `View/SettingsPage.xaml` (secondary language selector & all Settings sections), `View/DisplayPage.xaml`, `View/MonitorPage.xaml`, `View/RecorderPage.xaml` | *(none)* | `2A`: `Desktop/ViewModel/{SolutionPageViewModel,ProjectDiagnosticsViewModel,SystemStatusViewModel,InPortCounterViewModel}.cs`; `2B`: `Desktop/ViewModel/{SettingsPageViewModel.Layout,DisplayViewModel,MonitorPageViewModel,RecorderPageViewModel}.cs` |
| **Slice 3A (Rolling Stock & Consist Pages)** | `View/LocomotivesPage.xaml`, `View/PassengerWagonPage.xaml`, `View/GoodsWagonPage.xaml`, `View/TrainsPage.xaml`, `Controls/FunctionSymbolPickerWindow.xaml`, `Controls/FunctionToggleControl.xaml`, `Controls/SelectedObjectWorkbench.xaml` | *(none)* | `Desktop/ViewModel/{LocomotivesPageViewModel,LocomotiveManagementViewModel,WagonsPageViewModel,TrainsPageViewModel,LocomotiveTrainUsageViewModel}.cs` |
| **Slices 3B-1..3B-3 (Shared Entity DataTemplates)** | `Resources/EntityTemplates.xaml` (~179 attributes across 1,080 lines, split into 3 bounded batches of ~60 attributes each so every slice stays `<= 400` lines, enrolling `Resources/EntityTemplates.xaml` upon `3B-3` completion) | *(none)* | *(none — pure WinUI DataTemplate XAML)* |
| **Slices 4A & 4B (Stations, Timetables, Journeys & Workflows)** | `4A`: `View/StationsPage.xaml`, `View/TimetablePage.xaml`, `View/JourneysPage.xaml`, `View/JourneyMapPage.xaml`, `Controls/TimetableStopsControl.xaml`, `Converter/TrackNumberConverter.cs`; `4B`: `View/WorkflowsPage.xaml`, `View/EventManagerPage.xaml`, `Controls/Workflow/WorkflowGraphCanvasControl.xaml` | *(none)* | `4A`: `Desktop/ViewModel/{StationsPageViewModel,TimetablePageViewModel,JourneysPageViewModel,JourneyMapViewModel}.cs`, `ViewModel/PlatformViewModel.cs`; `4B`: `Desktop/ViewModel/{WorkflowsPageViewModel,WorkflowLibraryViewModel,EventManagerViewModel}.cs`, `ViewModel/Action/{ChangeJourneyStopViewModel,CommandViewModel,PowerShellActionViewModel}.cs` |
| **Slices 5A-1 & 5A-2 (Desktop Control, Signal Box, Track Plan & Matrix)** | `5A-1`: `View/TrainControlPage.xaml`, `Controls/Amperemeter.xaml`, `Controls/Speedometer.xaml`, `View/MatrixPage.xaml`, `Controls/Matrix/Matrix5x5ConfigurationView.xaml`, `Controls/Matrix/View5x5.xaml`; `5A-2`: `View/SignalBoxPage.xaml`, `View/TrackPlanPage.xaml`, `View/AccessibleCanvas.cs`, `Controls/KsSignalScreen.xaml`, `Controls/SignalAspectPicker.xaml`, `Controls/SignalBox/SignalBoxCanvasControl.xaml`, `Controls/SignalBox/SignalBoxPropertiesControl.xaml`, `Controls/SignalBox/SignalBoxToolboxControl.xaml` | *(none)* | `5A-1`: `TrainControl/TrainControlViewModel{,.ConnectionStatus}.cs`, `Desktop/ViewModel/Z21AssignmentViewModel.cs`; `5A-2`: `Desktop/ViewModel/{SignalBoxPageViewModel,SignalBoxPlanViewModel,SignalBoxPropertiesViewModel,InterlockingControlViewModel,InterlockingControlViewModel.Presentation,TrackPlanViewModel,PageLayoutViewModel}.cs` |
| **Slice 5B (Mobile `MOBAsmart` Pages & Controls)** | *(none)* | `View/ControlPage.xaml`, `View/EnginePage.xaml`, `View/SignalBoxPage.xaml`, `View/SplashPage.xaml`, `Controls/CounterStepperButton.xaml`, `Controls/FunctionToggleView.xaml`, `Controls/KsSignalScreen.xaml`, `Controls/LocomotivePickerItemView.xaml`, `Controls/SignalAspectPicker.xaml`, `Controls/SpeedGaugeView.xaml`, `Controls/StatisticsPanel.xaml`, `Converter/LocomotiveCardDescriptionConverter.cs` | `Helper/Z21DccCommandDecoder.cs`, `Service/RuntimeSnapshotProjector.cs` (remaining user-facing status/label strings) |

Pure style/brush/icon/vector dictionaries with zero prose element attributes (`MOBAsmart/App.xaml`, `MOBAflow/Resources/{ControlStyles,Icons,SignalBoxColors,SignalGraphics,TrackGraphics}.xaml`, `MOBAsmart/Resources/Styles/*.xaml`) keep their `ThemeDictionaryArchitectureTests` coverage (`MOBAflow/App.xaml` is localized and enrolled in Slice 2A because it declares three user-visible `BoolToStringConverter` resources); schematic railway diagram notation `"FM"` (*Freimelder* symbol on `MOBAflow/Resources/TrackGraphics.xaml`) is recorded as an explicit domain-symbol invariant alongside `"MOBAflow"`.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Select display language from the main toolbar or Settings (Priority: P1)

On `MOBAflow` desktop, an operator chooses `System`, `English`, or `Deutsch` directly from the **language `ComboBox` in the main window toolbar** (next to the Dark/Light `ToggleSwitch` and the `New` / `Open` / `Simulate` / `Reset` commands in `MainWindow.xaml`, mirrored in `SettingsPage.xaml`), or from the mobile language selector on `MOBAsmart` (`MainPage.xaml`). The preference saves asynchronously to `appsettings.json` (`Localization.Language`), leaves running trains and the current session's active language untouched, and displays a concise restart hint; on the next app start, the selected language is active.

**Why this priority**: Directly fulfills the maintainer's 2026-11-15 OneNote requirement and establishes persistent per-host language selection across restarts.

**Independent Test**: Bind `SettingsPageViewModel` (desktop) and `MauiViewModel` (mobile) to a fake `ISettingsService`; select `System`, `en-US`, and `de-DE`, verify persistence, non-disruptive restart hint, rollback and localized error notification on save failure, and startup resolution for German (`de-DE`, `de-AT`, `de-CH`) vs non-German OS UI cultures.

**Acceptance Scenarios**:

1. **Given** `MOBAflow` is open on any page, **When** the operator looks at the main toolbar in `MainWindow.xaml` (beside the Dark/Light theme switch and `New`/`Open`/`Simulate`/`Reset`), **Then** a keyboard-accessible, screenreader-labeled language `ComboBox` shows the saved preference (`System`, `English`, `Deutsch`).
2. **Given** an English session (`en-US`), **When** the operator selects `Deutsch` in the main-toolbar `ComboBox`, **Then** `Localization.Language` is persisted as `"de-DE"` in `appsettings.json`, a non-blocking restart hint appears in the current session language, and active Z21 connections, running journeys, `solution.json`, and Undo/Redo state remain untouched.
3. **Given** `"de-DE"` was saved in `appsettings.json`, **When** the app starts on an English OS, **Then** startup culture resolution applies `de-DE` before any window or page is constructed, and the toolbar `ComboBox` displays `Deutsch`.
4. **Given** `"system"` is configured (default), **When** the app starts on `de-DE`, `de-AT`, or `de-CH`, **Then** `de-DE` is activated; on any other OS UI language (`en-GB`, `fr-FR`, `ja-JP`), `en-US` is activated cleanly.
5. **Given** saving `appsettings.json` fails with an I/O error, **When** the operator changes the toolbar `ComboBox`, **Then** the in-memory setting rolls back to the last persisted value, the `ComboBox` reflects the authoritative saved preference, and a localized error message is surfaced.

---

### User Story 2 - Read localized UI across desktop and mobile with reliable English fallback (Priority: P1)

An operator reads navigation items, main shell chrome (toolbar, diagnostics bar, status bar), dialogs, tooltips, empty/validation messages, screenreader (`AutomationProperties.Name`) labels, and converted pages in English or German, with culture-aware number/date display formatting and guaranteed English fallback if any translation key is missing in a non-English catalogue.

**Why this priority**: Delivers user-visible multilingual operation while preserving accessibility (`RF-16`), theme support (`#398`), and complete isolation from `solution.json` and `#136` TTS settings.

**Independent Test**: Resolve all catalogue keys and parameterized templates in `en-US` and `de-DE`, verify missing-translation fallback to `en-US` in isolated unit tests, verify culture-specific number/timestamp formatting through `IUiLocalizer.Format` without mutating process `CultureInfo.CurrentCulture`, and verify `AppSettings.Speech` / `Solution` invariance.

**Acceptance Scenarios**:

1. **Given** `de-DE` is active at startup, **When** converted shell, navigation, page headers, buttons, tooltips, dialogs, and `AutomationProperties.Name` attributes render, **Then** German text is displayed and wraps or resizes cleanly in Light, Dark, and HighContrast themes at up to 200% Windows scale (and >= 1.5x Android font scale).
2. **Given** a key exists in `UiStrings.resx` (`en-US`) while an isolated test omits it from a secondary culture resource, **When** `IUiLocalizer` or MRTCore resolves that key, **Then** the complete English string is returned — never an empty string or raw key identifier.
3. **Given** user-authored station/journey/locomotive names in `solution.json` and configured `#136` TTS settings (`ProviderId`, `VoiceName`, `Language`, station announcement text), **When** the operator switches UI display language from English to German and restarts, **Then** every `solution.json` value and spoken TTS voice/language setting remains completely unchanged.

---

### User Story 3 - Enforce localization quality and prevent hardcoded string regressions (Priority: P2)

A contributor converts a XAML view to localized resources or adds a new UI label/language. Automated scripts and an NUnit architecture test verify key parity, composite placeholder consistency, generated `.resw` freshness, and zero hardcoded user-visible XAML strings in converted views.

**Why this priority**: Without automated resource and XAML guards during sliced page migration, new edits would silently reintroduce hardcoded English literals or mismatched `{0}` placeholders.

**Independent Test**: Run `scripts/Test-LocalizationResources.Tests.ps1` against malformed `.resx`/`.resw` fixtures and `Test/Architecture/UiLocalizationArchitectureTests.cs` against converted XAML views.

**Acceptance Scenarios**:

1. **Given** a converted view listed in `UiLocalizationArchitectureTests` (for example `MainWindow.xaml` or `InfoPage.xaml`), **When** a change introduces a raw literal `Label="Save"`, `Text="Errors"`, `ToolTipService.ToolTip="..."`, or `AutomationProperties.Name="..."` instead of `x:Uid`, `{loc:Translate}`, or `x:Bind`/`Binding`, **Then** `UiLocalizationArchitectureTests` fails in the portable `net10.0` test lane naming the exact file, line number, and attribute.
2. **Given** a missing German translation, empty resource string, mismatched `{0}`/`{1}` placeholder, or out-of-date `MOBAflow/Strings/*/Resources.resw` projection, **When** `scripts/Test-LocalizationResources.ps1` runs, **Then** validation fails with the exact offending resource key.

### Edge Cases

- **Null, empty, or unknown `Localization.Language` in `appsettings.json`**: Normalizes deterministically to `"system"` without throwing or dirtying `appsettings.json` on startup.
- **Process `CurrentCulture` safety**: Only `CurrentUICulture` / `DefaultThreadCurrentUICulture` (and unpackaged WinUI MRTCore `Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride`) change at startup; `CurrentCulture` is not relied upon for JSON, Z21 protocol, or CSS/SVG numeric formatting (which continue using `CultureInfo.InvariantCulture`), while `IUiLocalizer.Format` formats user-facing numbers/dates with the resolved `DisplayCulture`.
- **Feature-toggle badges & technical identifiers**: Brand names (`MOBAflow`, `MOBAsmart`, `Z21`, `PIKO A`), semantic version strings, IP addresses, DCC addresses, and URLs stay invariant; translatable badge words (such as `Preview`) resolve via resource keys.
- **Independent desktop and mobile preferences**: `MOBAflow` and `MOBAsmart` each persist their own local `Localization.Language`; connecting `MOBAsmart` to `MOBApi` never overwrites either device's language choice.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: `SharedUI/Localization` MUST own the single canonical translation source in `UiStrings.resx` (`en-US` source and fallback) and `UiStrings.de-DE.resx` (`de-DE`) using stable ASCII hierarchical keys and translator comments; shared ViewModels MUST access localized strings and display-culture formatting exclusively through a platform-neutral `IUiLocalizer` interface injected via constructor DI.
- **FR-002**: `MOBAflow` (`WinUI 3`) XAML views MUST bind static labels, headers, tooltips, and `AutomationProperties.Name` attributes via `x:Uid` backed by deterministically generated `MOBAflow/Strings/en-US/Resources.resw` and `MOBAflow/Strings/de-DE/Resources.resw` files mapped from `SharedUI/Localization/WinUiResourceMap.json` (`scripts/Update-LocalizationResources.ps1`).
- **FR-003**: `MOBAsmart` (`.NET MAUI`) XAML views MUST resolve the same `SharedUI` resource keys through a compiled-binding-safe MAUI markup extension (`MOBAsmart/Localization/TranslateExtension.cs`) and `IUiLocalizer` without duplicating string catalogues.
- **FR-004**: `MOBAflow/View/MainWindow.xaml` MUST provide a **language `ComboBox` in the main toolbar** (next to the Dark/Light `ToggleSwitch` and opposite the right-aligned `New` / `Open` / `Simulate` / `Reset` `CommandBar` placed inside a `*`-constrained toolbar `Grid` column so narrow viewports and 200% German text scale collapse commands cleanly into `...` overflow instead of clipping, delivered in Slice 1B) bound to `SettingsPageViewModel` (`ViewModel.SettingsPage`), with matching selection access on `MOBAsmart/MainPage.xaml` (Slice 1D) and `MOBAflow/View/SettingsPage.xaml` (Slice 2B).
- **FR-005**: Selected UI language preference (`"system"`, `"en-US"`, `"de-DE"`, default `"system"`) MUST live on `SharedUI/Configuration/UiSettings.cs` (`UiSettings.Localization.Language`, serialized in per-host `appsettings.json` via `ISettingsService` and documented in `MOBAflow/appsettings.schema.json`) so `Common` stays free of UI preferences, and MUST NOT modify `solution.json` or record solution Undo/Redo steps.
- **FR-006**: Changing the language preference MUST save asynchronously (`await`), roll back on write failure with a localized error message, keep the running UI session stable without automatic app restart, and display a concise localized restart hint (or save error) through a dedicated closable, `AutomationProperties.LiveSetting="Polite"` shell `InfoBar` / `TeachingTip` in `MainWindow.xaml` (strictly separate from the non-closable `Assertive` safety-critical `OperatingStateInfoBar`) so feedback appears regardless of which page is open.
- **FR-007**: Host startup (`MOBAflow/App.xaml.cs` before `InitializeComponent()` / `MainWindow` construction and `MOBAsmart/MauiProgram.cs` before `AppShell` construction) MUST read OS UI culture prior to applying overrides, resolve `"system"` (`de*` -> `de-DE`, all others -> `en-US`), and configure `DefaultThreadCurrentUICulture` / `CurrentUICulture` (plus unpackaged Windows App SDK MRTCore `Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride` on WinUI, with `<DefaultLanguage>en-US</DefaultLanguage>` and verified PRI resource compilation in `Debug`, `FastDebug`, and `Release` configurations of `MOBAflow/MOBAflow.csproj`).
- **FR-008**: Missing secondary-language entries MUST fall back cleanly to `en-US` without blank labels or raw resource keys; dynamic messages MUST use complete composite format templates (`{0}`, `{1}`) formatted with `IUiLocalizer.DisplayCulture`.
- **FR-009**: UI display language MUST remain completely independent of `#136` TTS settings (`AppSettings.Speech.ProviderId`, `VoiceName`, `Language`, `TestMessage`) and user-authored announcement templates.
- **FR-010**: `scripts/Test-LocalizationResources.ps1` (with isolated unit fixtures in `scripts/Test-LocalizationResources.Tests.ps1`) MUST reject duplicate, missing, or empty keys, placeholder mismatches, orphaned `WinUiResourceMap.json` entries, and stale `.resw` outputs.
- **FR-011**: `Test/Architecture/UiLocalizationArchitectureTests.cs` MUST parse both (a) enrolled `.xaml` files (failing if a converted view contains unlocalized hardcoded user-visible/accessibility attributes `Text`, `Content`, `Header`, `Label`, `Title`, `Message`, `PlaceholderText`, `Placeholder`, `OffContent`, `OnContent`, `TrueValue`, `FalseValue`, `ToolTipService.ToolTip`, `AutomationProperties.Name`, `AutomationProperties.HelpText`, `SemanticProperties.Description`, or `SemanticProperties.Hint`) and (b) every enrolled C# ViewModel/service/dialog/converter/automation-peer/code-behind file in the `SharedUI` column above via Roslyn `CSharpSyntaxTree` (failing if `IDialogService` calls, UI string converters/UIA peers such as `TrackNumberConverter`, `LocomotiveCardDescriptionConverter`, and `AccessibleCanvas`, or user-facing status/error/title properties — including `SolutionSession.SolutionSaveStatusText` and `MainWindowViewModel.Z21.cs` `StatusText` — assign hardcoded string literals instead of `IUiLocalizer`). `Test/Architecture/AccessibleNameArchitectureTests.cs` MUST be updated in lockstep (`HasAccessibleName`, `ToggleSwitchHasAccessibleName`, `HasWinUiUiAutomationName`, `HasExplicitAccessibleName`, reversing the tooltip-only `x:Uid` `[TestCase]` at line 282 and validating line 285 via `WinUiResourceMap.json`) so `x:Uid` elements satisfy `RF-16` accessible-name checks **via `WinUiResourceMap.json`** (requiring a mapped `.Content`, `.Label`, `.Header`, or `.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name` entry — never passing on a tooltip-only `x:Uid`), and `SolutionArchitectureTests.cs` MUST include `"SharedUI/Localization"` in `neutralSharedUiFolders`. Every `Backend/Service/Validation/ProjectDiagnosticsService.cs` user-facing finding MUST supply an invariant `RuleCode` so `ProjectDiagnosticsViewModel` localizes via `IUiLocalizer` (keeping `Message` only as an English fallback for unexpected diagnostics without a registered `RuleCode`).
- **FR-012**: `Slice 1A-docs` MUST explicitly update the repository's English-only UI text rule across `AGENTS.md`, `.specify/memory/constitution.md`, `.github/instructions/winui.instructions.md`, `.github/instructions/maui.instructions.md`, `.github/instructions/no-special-chars.instructions.md`, `.github/instructions/fluent-design.instructions.md`, `.specify/templates/overrides/plan-template.md`, and `.specify/templates/overrides/tasks-template.md` so English (`en-US`) is codified as the mandatory source/fallback catalogue while converted UI surfaces localize into configured target languages; in the final phase (`T018`), `docs/developer/LOCALIZATION.md` and `docs/wiki/` MUST document the completed page coverage table and how to add strings and languages.

### Key Entities

- **`UiLocalizationSettings`** (`SharedUI/Configuration`): `UiSettings.Localization` section owning normalized `Language` (`"system"`, `"en-US"`, `"de-DE"`).
- **`IUiLocalizer`** (`SharedUI/Localization`): Platform-neutral service exposing `CultureInfo DisplayCulture`, `string ActiveLanguageTag`, `string GetString(string key)`, and `string Format(string key, params ReadOnlySpan<object?> args)`.
- **`WinUiResourceMap.json`**: Deterministic mapping from `x:Uid` element/property paths (e.g. `MainToolbarLanguageComboBox.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name`) to canonical `UiStrings` keys.
- **Converted-View Manifest**: Explicit list of localized WinUI and MAUI `.xaml` files in the Complete Surface Coverage Plan table above, enforced incrementally by `UiLocalizationArchitectureTests` until 100% coverage is reached.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: Selecting `System`, `English`, or `Deutsch` in the `MainWindow.xaml` main-toolbar `ComboBox` (and `MOBAsmart` selector) persists across restarts and resolves `de*` OS cultures to `de-DE` and all other OS cultures to `en-US` in 100% of unit and startup tests.
- **SC-002**: 100% of resource keys in converted views resolve non-empty text in both `en-US` and `de-DE`, with verified `en-US` fallback and zero raw keys or empty labels.
- **SC-003**: `UiLocalizationArchitectureTests` and `scripts/Test-LocalizationResources.ps1` detect 100% of seeded unlocalized XAML literals, missing keys, placeholder mismatches, and stale `.resw` files in automated tests.
- **SC-004**: Switching UI language mutates zero bytes of `solution.json`, zero Undo/Redo entries, and zero `AppSettings.Speech` properties.
- **SC-005**: Converted desktop and mobile surfaces compile cleanly and preserve keyboard navigation, `AutomationProperties.Name` screenreader semantics, and Light/Dark/HighContrast layout integrity up to 200% desktop scale / 1.5x Android font scale.
- **SC-006**: Portable (`net10.0`), Windows (`net10.0-windows10.0.22621.0`), and Android (`net10.0-android`) builds/tests, analyzer baselines, mutation-lane coverage, and SonarCloud (`0` OPEN/CONFIRMED issues) pass.

## Assumptions

- Delivery proceeds in small Master-Merge sub-slices (`<= 25` files / `<= 400` lines each, further split whenever `.resx`/`.resw`/XAML deltas approach `400` lines) matching the Complete Surface Coverage Plan table (`Slice 1A-docs` -> `1A-code` -> `1B` -> `1C` -> `1D` -> `2A`/`2B` -> `3A` -> `3B-1..3B-3` -> `4A`/`4B` -> `5A-1`/`5A-2` -> `5B`). `#140` closes only after `Slice 5B` enrolls the full XAML and C# surface inventory in `UiLocalizationArchitectureTests`.
