# Tasks: Multi-Language UI via Stable Language Resources, XAML Bindings, and Main-Toolbar Selector

**GitHub Issue**: #140

**Spec Kit**: Required

**Input**: Design documents from [`specs/024-ui-localization/`](spec.md) (`spec.md`, `plan.md`, `quickstart.md`) and [`ADR-0001`](../../docs/developer/adr/ADR-0001-modularization-and-component-boundaries.md).

## Phase 1A: Governance & Policy Alignment (Slice 1A-docs, Docs-Only)

- [ ] T001 Claim `SwarmBus` locks and amend the English-only UI text rule across `AGENTS.md`, `.specify/memory/constitution.md` (`v4.1.0 -> v5.0.0`), `.github/instructions/winui.instructions.md`, `.github/instructions/maui.instructions.md`, `.github/instructions/no-special-chars.instructions.md`, `.github/instructions/fluent-design.instructions.md`, `.specify/templates/overrides/plan-template.md`, and `.specify/templates/overrides/tasks-template.md`, then validate `./scripts/Test-InstructionConsistency.ps1` and `./scripts/Test-SpecKitGovernance.Tests.ps1` (FR-012)

**Checkpoint**: `Slice 1A-docs` lands cleanly (`Refs #140`, 8 Markdown files) before any localization code is introduced.

---

## Phase 1B: Shared Localization Engine & Tooling (Slice 1A-code)

- [ ] T002 Add `UiLocalizationSettings` (`Language`, default `"system"`, normalized `"system"` / `"en-US"` / `"de-DE"`) to `SharedUI/Configuration/UiLocalizationSettings.cs` and `SharedUI/Configuration/UiSettings.cs` (keeping `Common` untouched), document `"Localization": { "Language": { "enum": ["system", "en-US", "de-DE"], "default": "system" } }` in `MOBAflow/appsettings.schema.json`, and add `"SharedUI/Localization"` to `neutralSharedUiFolders` in `Test/Architecture/SolutionArchitectureTests.cs` (FR-005, FR-011)
- [ ] T003 [P] Implement `SharedUI/Localization/UiLanguagePolicy.cs`, `IUiLocalizer.cs`, `UiLocalizer.cs`, `UiStrings.resx` (`en-US`), and `UiStrings.de-DE.resx` (`de-DE`) with `<NeutralLanguage>en-US</NeutralLanguage>` in `SharedUI/SharedUI.csproj` (FR-001, FR-007, FR-008)
- [ ] T004 [P] Build `SharedUI/Localization/WinUiResourceMap.json`, `scripts/Update-LocalizationResources.ps1`, `scripts/Test-LocalizationResources.ps1`, and isolated fixture self-tests in `scripts/Test-LocalizationResources.Tests.ps1`; wire `Test-LocalizationResources.ps1` into `.github/workflows/quality.yml` (FR-002, FR-010)
- [ ] T005 Add NUnit tests in `Test/SharedUI/UiLocalizationTests.cs` covering OS culture resolution (`de-DE`/`de-AT`/`de-CH` vs non-German), explicit overrides, missing-key fallback to English, composite format reordering, `DisplayCulture` number/date formatting without mutating `CurrentCulture`, and `AppSettings.Speech` / `Solution` invariance (FR-001, FR-007, FR-008, FR-009, SC-001, SC-002, SC-004)

**Checkpoint**: Shared localization engine, resource generator/checker, and portable unit tests pass with zero UI framework or `Common` UI-settings dependencies.

---

## Phase 2: User Story 1 & 2 — Main-Toolbar Language `ComboBox`, Shell, Guard & Mobile Shell (Priority: P1, Slices 1B–1D)

**Goal**: Deliver desktop startup culture + main-toolbar `ComboBox` (`Slice 1B`), desktop shell/`HelpPage`/`InfoPage` + XAML/C# architecture guard (`Slice 1C`), and `MOBAsmart` startup/selector/shell (`Slice 1D`), keeping every slice strictly within `<= 25` files and `<= 400` lines.

**Independent Test**: Run `UiLocalizationTests`, `SettingsPageViewModelLanguageTests`, `UiLocalizationArchitectureTests`, `Test-LocalizationResources.ps1`, and compile `MOBAflow` + `MOBAsmart`.

### Slice 1B — Desktop Startup Culture, PRI Verification & Main-Toolbar `ComboBox`

- [ ] T006 [P] [US1] Add failing unit tests in `Test/SharedUI/SettingsPageViewModelLanguageTests.cs` and `Test/MOBAflow/SettingsServiceTests.cs` for `SelectedUiLanguageOption` persistence (`UiSettings.Localization.Language`), non-disruptive restart hint, I/O write failure rollback, and unchanged `Solution` / Undo / `Speech` state (FR-004, FR-005, FR-006, FR-009)
- [ ] T007 [US1] Extend `SharedUI/Desktop/ViewModel/SettingsPageViewModel.cs` with localized `System` / `English` / `Deutsch` options, `await`-based save via `ISettingsService`, failure rollback, and restart-notice state; register `IUiLocalizer` in `MOBAflow/Extensions/MobaWinUiServiceCollectionExtensions.cs` (FR-001, FR-004, FR-006)
- [ ] T008 [US1] Set `<DefaultLanguage>en-US</DefaultLanguage>` in `MOBAflow/MOBAflow.csproj`, verify via `makepri dump` on `MOBAflow.pri` / `resources.pri` that `en-US` and `de-DE` `Resources/*` candidates emit in **`Debug`, `FastDebug`, and `Release`** despite `WindowsPackageType=None` and `Debug` `EnableMsixTooling=false`, verify `Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride` compiles and applies in Windows App SDK `2.7.0` inside `MOBAflow/App.xaml.cs` (alongside `DefaultThreadCurrentUICulture` before `InitializeComponent()`, after reading real OS UI culture), add the **main-toolbar language `ComboBox`**, `*`-constrained `CommandBar` overflow column (`Auto,*`), closable `AutomationProperties.LiveSetting="Polite"` shell `InfoBar` / `TeachingTip` (separate from `OperatingStateInfoBar`), and localized toolbar row in `MOBAflow/View/MainWindow.xaml` with generated `MOBAflow/Strings/{en-US,de-DE}/Resources.resw`, and update `Test/Architecture/AccessibleNameArchitectureTests.cs` (`HasAccessibleName`, `ToggleSwitchHasAccessibleName`, `HasWinUiUiAutomationName`, `HasExplicitAccessibleName`, `MainWindowButtons_HaveWinUiCompatibleAccessibleNames`, reversing the tooltip-only `x:Uid` `[TestCase]` at line 282 and updating line 285 to validate against `WinUiResourceMap.json`) so `x:Uid` accessible names validate via `WinUiResourceMap.json` (requiring mapped `.Content`, `.Label`, `.Header`, or `.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name`, never tooltip-only `x:Uid`) (FR-002, FR-004, FR-006, FR-007, FR-011)

### Slice 1C — Desktop Shell Chrome, `HelpPage`, `InfoPage` & `UiLocalizationArchitectureTests`

- [ ] T009 [US2] Localize remaining `MOBAflow/View/MainWindow.xaml` diagnostics/status/Fail-Safe chrome (updating `MainWindow_BindsOperatingStateBadgeInfoBarAndFailSafeRelease` in `AccessibleNameArchitectureTests.cs` to validate via `WinUiResourceMap.json`) + `MainWindowViewModel{,.OperatingState,.PhotoAssignment,.Solution,.Z21}.cs`, `SharedUI/Desktop/Service/{OperatingStateEvaluator,SolutionSession}.cs`, `MOBAflow/Service/NavigationRegistration.cs`, `MOBAflow/View/HelpPage.xaml`, and `MOBAflow/View/InfoPage.xaml` (FR-001, FR-002, FR-006, FR-011)
- [ ] T010 [US3] Implement `Test/Architecture/UiLocalizationArchitectureTests.cs` enforcing (a) zero hardcoded user-visible/accessibility XAML string literals across all 17 checked attributes (`Text`, `Content`, `Header`, `Label`, `Title`, `Message`, `PlaceholderText`, `Placeholder`, `OffContent`, `OnContent`, `TrueValue`, `FalseValue`, `ToolTipService.ToolTip`, `AutomationProperties.Name`, `AutomationProperties.HelpText`, `SemanticProperties.Description`, `SemanticProperties.Hint`) in enrolled `.xaml` views, (b) `x:Uid` coverage in `WinUiResourceMap.json`, and (c) Roslyn AST checks against hardcoded `IDialogService` / converter / UIA-peer / status-property string literals in enrolled C# files, enrolling `MainWindow.xaml`, `HelpPage.xaml`, `InfoPage.xaml`, `MainWindowViewModel*`, `OperatingStateEvaluator`, `SolutionSession`, and `NavigationRegistration` (FR-011, SC-003)

### Slice 1D — Mobile Startup Culture, `TranslateExtension` & `MOBAsmart` Shell

- [ ] T011 [US1] [US2] Extend `SharedUI/Mobile/MauiViewModel{,.BackgroundService,.ConnectionStatus,.MobaflowConnection,.Project,.Session,.SignalBox}.cs`, `SharedUI/Mobile/{MobileServiceCollectionExtensions,MobileSolutionContext,MobileSolutionStore,SolutionRemoteLoader}.cs` with `IUiLocalizer` and language save/rollback, apply startup UI culture in `MOBAsmart/MauiProgram.cs`, add `MOBAsmart/Localization/TranslateExtension.cs` (preserving `RF-08` compiled bindings), localize `MOBAsmart/AppShell.xaml`, `MainPage.xaml`, `View/AppTabHostPage.xaml`, `Controls/AppBottomTabBar.xaml`, and `Controls/ConnectionStatusPanel.xaml`, and enroll them in `UiLocalizationArchitectureTests.cs` (FR-003, FR-004, FR-007, FR-011)

**Checkpoint**: Slices 1B–1D land cleanly (`Refs #140`) with functional desktop main-toolbar `ComboBox`, verified PRI resources, mobile selector, shell localization, resource validation, and XAML/C# regression guard.

---

## Phase 3: Remaining Full Surface Coverage Sub-Slices (`US2` & `US3`, Slices 2A–5B)

Each sub-slice below stays strictly within `<= 25` files / `<= 400` lines (further splitting if `.resx` + `.resw` + XAML deltas approach `400` lines), updates `UiStrings*.resx` + `WinUiResourceMap.json` + `.resw` via `scripts/Update-LocalizationResources.ps1`, converts C# ViewModel/dialog messages to `IUiLocalizer`, and enrolls both its `.xaml` and C# ViewModel files in `UiLocalizationArchitectureTests.cs`:

- [ ] T012 [US2] **Slices 2A & 2B — Workspace, Settings, Diagnostics & Display**: `2A` localizes `MOBAflow/App.xaml` (`ExitSideConverter`, `PinTooltipConverter`, `BoolToAutoStartLabelConverter`), `OverviewPage.xaml`, `SolutionPage.xaml`, `MOBAflow/Themes/Generic.xaml`, `SolutionPageViewModel`, `ProjectDiagnosticsViewModel` (adding `RuleCode` mapping via `IUiLocalizer` for all `Backend/Service/Validation/ProjectDiagnosticsService.cs` findings), `SystemStatusViewModel`, `InPortCounterViewModel`; `2B` localizes `SettingsPage.xaml` (secondary language selector & all Settings sections), `DisplayPage.xaml`, `MonitorPage.xaml`, `RecorderPage.xaml`, `SettingsPageViewModel.Layout`, `DisplayViewModel`, `MonitorPageViewModel`, and `RecorderPageViewModel`; enroll in `UiLocalizationArchitectureTests.cs` (FR-001, FR-002, FR-004, FR-011)
- [ ] T013 [US2] **Slice 3A — Rolling Stock & Consist Pages**: Localize `MOBAflow/View/LocomotivesPage.xaml`, `PassengerWagonPage.xaml`, `GoodsWagonPage.xaml`, `TrainsPage.xaml`, `MOBAflow/Controls/FunctionSymbolPickerWindow.xaml`, `FunctionToggleControl.xaml`, `SelectedObjectWorkbench.xaml`, and `LocomotivesPageViewModel` / `LocomotiveManagementViewModel` / `WagonsPageViewModel` / `TrainsPageViewModel` / `LocomotiveTrainUsageViewModel`; enroll in `UiLocalizationArchitectureTests.cs` (FR-001, FR-002, FR-011)
- [ ] T014 [US2] **Slices 3B-1..3B-3 — Shared Entity DataTemplates**: Localize `MOBAflow/Resources/EntityTemplates.xaml` in three bounded batches of ~60 attributes (`3B-1` locomotive/wagon templates, `3B-2` train/station templates, `3B-3` journey/workflow/property templates) and enroll `MOBAflow/Resources/EntityTemplates.xaml` in `UiLocalizationArchitectureTests.cs` upon `3B-3` completion (FR-002, FR-011)
- [ ] T015 [US2] **Slices 4A & 4B — Stations, Timetables, Journeys, Workflows & Event Manager**: `4A` localizes `StationsPage.xaml`, `TimetablePage.xaml`, `JourneysPage.xaml`, `JourneyMapPage.xaml`, `Controls/TimetableStopsControl.xaml`, `MOBAflow/Converter/TrackNumberConverter.cs`, `StationsPageViewModel`, `TimetablePageViewModel`, `JourneysPageViewModel`, `JourneyMapViewModel`, and `PlatformViewModel`; `4B` localizes `WorkflowsPage.xaml`, `EventManagerPage.xaml`, `Controls/Workflow/WorkflowGraphCanvasControl.xaml`, `WorkflowsPageViewModel`, `WorkflowLibraryViewModel`, `EventManagerViewModel`, and `SharedUI/ViewModel/Action/{ChangeJourneyStopViewModel,CommandViewModel,PowerShellActionViewModel}.cs`; enroll in `UiLocalizationArchitectureTests.cs` (FR-001, FR-002, FR-008, FR-011)
- [ ] T016 [US2] **Slices 5A-1 & 5A-2 — Desktop Control, Signal Box, Track Plan & Matrix**: `5A-1` localizes `TrainControlPage.xaml`, `Controls/Amperemeter.xaml`, `Controls/Speedometer.xaml`, `MatrixPage.xaml`, `Controls/Matrix/Matrix5x5ConfigurationView.xaml`, `Controls/Matrix/View5x5.xaml`, `TrainControlViewModel{,.ConnectionStatus}`, and `Z21AssignmentViewModel`; `5A-2` localizes `SignalBoxPage.xaml`, `TrackPlanPage.xaml`, `MOBAflow/View/AccessibleCanvas.cs` (updating `TrackPlanPageButtons_HaveWinUiCompatibleAccessibleNames` and `AccessibleCanvas` UIA assertions in `AccessibleNameArchitectureTests.cs`), `Controls/KsSignalScreen.xaml`, `Controls/SignalAspectPicker.xaml`, `Controls/SignalBox/SignalBoxCanvasControl.xaml`, `Controls/SignalBox/SignalBoxPropertiesControl.xaml`, `Controls/SignalBox/SignalBoxToolboxControl.xaml`, `SignalBoxPageViewModel`, `SignalBoxPlanViewModel`, `SignalBoxPropertiesViewModel`, `InterlockingControlViewModel{,.Presentation}`, `TrackPlanViewModel`, and `PageLayoutViewModel`; enroll in `UiLocalizationArchitectureTests.cs` (FR-001, FR-002, FR-011)
- [ ] T017 [US2] **Slice 5B — Mobile `MOBAsmart` Pages & Controls**: Localize `MOBAsmart/View/ControlPage.xaml`, `EnginePage.xaml`, `SignalBoxPage.xaml`, `SplashPage.xaml`, 7 mobile controls (`CounterStepperButton.xaml`, `FunctionToggleView.xaml`, `KsSignalScreen.xaml`, `LocomotivePickerItemView.xaml`, `SignalAspectPicker.xaml`, `SpeedGaugeView.xaml`, `StatisticsPanel.xaml`), `MOBAsmart/Converter/LocomotiveCardDescriptionConverter.cs`, `SharedUI/Helper/Z21DccCommandDecoder.cs`, and `SharedUI/Service/RuntimeSnapshotProjector.cs`; enroll in `UiLocalizationArchitectureTests.cs` (FR-001, FR-003, FR-011)

---

## Final Phase: Documentation, Validation, and Sonar Quality Gate

- [ ] T018 Document the complete page coverage table and contributor workflows for adding UI keys and target languages in `docs/developer/LOCALIZATION.md` (linked from `docs/developer/ARCHITECTURE.md` and `docs/wiki/INDEX.md`) and update `docs/wiki/MOBAFLOW-USER-GUIDE.md` and `docs/wiki/MOBASMART-USER-GUIDE.md` for the main-toolbar language `ComboBox` and mobile language selector (FR-012)
- [ ] T019 Run `scripts/Test-LocalizationResources.Tests.ps1`, `scripts/Test-LocalizationResources.ps1`, `scripts/Test-InstructionConsistency.ps1`, `scripts/Test-SpecKitGovernance.ps1`, `scripts/Test-DocumentationLinks.ps1`, and `scripts/Test-LineEndings.ps1 -Staged` (SC-003, SC-006)
- [ ] T020 Run portable (`net10.0`), Windows (`net10.0-windows10.0.22621.0`), and Android (`net10.0-android` FastDebug / Release AAB check when `MOBAsmart/**` changes) builds and NUnit test suites, `scripts/Test-AnalyzerBaseline.ps1`, `dotnet format whitespace`, and Stryker mutation lane (`shared-ui`) (SC-005, SC-006)
- [ ] T021 Run deterministic secrets scan on all changed files, pass independent `Claude Opus 5.5` + cross-family `P2`/`P3` review, merge onto `main` (`Closes #140` on final slice), delete stale remote branch `codex/issue-140-localization` when superseded, and verify green GitHub CI and SonarCloud quality gate with zero `OPEN` or `CONFIRMED` Sonar issues (SC-006)

## Dependencies and Execution Order

- `T001` (`Slice 1A-docs`) updates repository policy before `T002`–`T005` (`Slice 1A-code`) establish `UiSettings.Localization`, `IUiLocalizer`, `.resx` catalogues, and resource scripts.
- `T006`–`T011` (Slices 1B–1D) deliver the main-toolbar `ComboBox`, verified PRI resources, startup culture, shell localization, `UiLocalizationArchitectureTests`, and mobile shell (`MainWindow.xaml` lock must be free in `SwarmBus` before starting `T008`).
- `T012`–`T017` (Slices 2A–5B) convert every remaining desktop and mobile page, template, control, and ViewModel without overlapping locked areas.
- `T018`–`T021` complete documentation, full multi-target validation, and Sonar verification.
