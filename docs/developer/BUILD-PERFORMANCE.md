# Build Performance

Practical guidance for faster local build and deploy loops in MOBAflow and MOBAsmart.

## MOBAflow (WinUI)

### Windows SDK versions

The Windows TFM and minimum OS remain `10.0.22621.0`. `Directory.Build.targets`
selects the stable `Microsoft.Windows.SDK.NET.Ref` targeting pack `10.0.28000.87`
through `WindowsSdkPackageVersion`; the .NET SDK remains `10.0.402`. This avoids
using a preview .NET SDK or raising the minimum OS just to update the API pack.
The pack's C#/WinRT analyzer requires a concrete type for collection expressions
passed through read-only interfaces. Tests use explicit array types, for example
`(string[])["Ready"]`, so the WinRT trimming/AOT checks remain enabled.

The desktop also pins the stable NuGet build tools in `Directory.Packages.props`:
`Microsoft.Windows.SDK.BuildTools` `10.0.28000.2705` and
`Microsoft.Windows.SDK.BuildTools.MSIX` `1.7.260930100`. These are separate from
Windows App SDK `2.5.1`, which supplies WinUI and the self-contained app runtime.
The [native Windows SDK installer](https://learn.microsoft.com/en-us/windows/apps/windows-sdk/downloads)
has its own servicing version, `10.0.28000.2957`; installing it alone does not
change the .NET targeting pack or the NuGet tools used by this C# build.

**Fast daily compile check:**

```bash
dotnet restore MOBAflow/MOBAflow.csproj
dotnet build MOBAflow/MOBAflow.csproj -c FastDebug --no-restore \
  /p:BuildMOBApiDependency=false /p:CopyMOBApiToOutput=false
```

**Why the default build feels slow**

- WinUI XAML compilation and Windows App SDK (self-contained output is large).
- Default build also compiles MOBApi and copies it into the WinUI output folder.

**Tips**

- Use VS Code task `build` (FastDebug) for iteration.
- Use `dotnet watch run --project MOBAflow/MOBAflow.csproj -c FastDebug` while editing.
- Add Windows Defender exclusions for `bin/`, `obj/`, and `.nuget/`.
- Build a single `.csproj`, not the full solution.

## MOBAsmart (Android)

**AndroidX package pins**

- `Xamarin.AndroidX.Startup.StartupRuntime` is required for MAUI initialization providers.
- Older manual pins for `Tracing` and `Concurrent.Futures` were removed with MAUI 10.0.71; restore them only if a build fails with a missing AndroidX type.

**Fast daily build (recommended):**

```bash
dotnet restore MOBAsmart/MOBAsmart.csproj
dotnet build MOBAsmart/MOBAsmart.csproj -f net10.0-android -c FastDebug --no-restore
```

`dotnet restore` has no framework selector: its `-f` option means `--force`.
MOBAsmart targets only `net10.0-android`, so the project-scoped restore selects
the Android graph without an additional option.

Fast deploy is enabled by default for Debug and FastDebug (Visual Studio F5 and CLI).
Assemblies are pushed over adb on incremental deploys instead of rebuilding a full APK.

**Reliable deploy (opt-in, before release testing):**

```bash
dotnet build MOBAsmart/MOBAsmart.csproj -f net10.0-android -c FastDebug --no-restore \
  /p:MobaReliableDeploy=true -t:Run
```

Use reliable deploy when fast deploy behaves inconsistently on a device.

**Clean Release AAB:**

The .NET SDK band from `global.json` (10.0.4xx, at least 10.0.402) and the MAUI Android workload are
prerequisites. The workload set version is pinned in the install command, not in `global.json`: a
`workloadVersion` there would fail every build, including desktop-only builds, on machines without that
workload set. Install the pinned set explicitly instead of relying on `--skip-manifest-update`.
The set supplies MAUI SDK `10.0.110` and Android SDK `36.1.118`. The Android
project's `MauiVersion` and central `Microsoft.Maui.Controls` version are both
`10.0.130`, keeping the implicit application packages on the same stable release.
The MAUI `10.0.130` packages require a workload version of at least `10.0.0`;
the pinned workload meets that requirement. Do not splice a separately published
MAUI SDK package into the workload or disable its compatibility check.
From a clean checkout, run the install, restore, publish, and bundle validation defined in CI:

```powershell
dotnet workload install maui-android --version 10.0.402
dotnet restore MOBAsmart/MOBAsmart.csproj `
  --property:Configuration=Release `
  --force-evaluate
dotnet publish MOBAsmart/MOBAsmart.csproj `
  --framework net10.0-android `
  --configuration Release `
  --no-restore `
  -m:1
./scripts/Test-AndroidAppBundle.ps1 `
  -BundlePath MOBAsmart/bin/Release/net10.0-android/com.mobaflow.mobasmart.aab
```

Release produces an AAB for the `android-arm64` and `android-x64` runtime
identifiers. The validation script requires the corresponding `arm64-v8a` and
`x86_64` native libraries and the base manifest, resources, and DEX entries.
The Release property on restore is required so both RID graphs are present;
single-node publish avoids concurrent writes from their shared project graph.

**Visual Studio**

- F5 with **Debug** or **FastDebug** uses fast deploy automatically.
- Project Properties > Android > Options should show fast deployment enabled for Debug.
- For a one-off reliable APK install: build with `/p:MobaReliableDeploy=true` or add
  `MobaReliableDeploy` to MSBuild properties in the VS build settings.

**Why Android deploy feels slow**

- First build compiles MAUI, Android resources, DEX, and packages an APK.
- ~125 function-symbol PNGs are processed at build time (now capped at 32x32).
- Sound workflow WAV files (~3.4 MB) are excluded from the Android package.
- USB install + app startup add time on top of compile time.

**Already enabled in `MOBAsmart/Build/AndroidDevPerformance.props`**

- `android-arm64` only (single device ABI)
- No AOT / no ProGuard in Debug and FastDebug
- Incremental manifest merge and native library build
- APK (not AAB) for local Debug/FastDebug
- Analyzers off in Debug/FastDebug

**Tips**

- Prefer **FastDebug** over **Debug** for UI iteration.
- Use VS Code tasks `build:mobasmart` (fast deploy default) or
  `build:mobasmart:reliable-deploy`.
- Keep the phone connected over USB 3; Wi-Fi deploy is slower.
- Close the Android emulator if you deploy to a physical device.
- Exclude `bin/`, `obj/`, and `.nuget/` from real-time antivirus scanning.

## Measuring locally

```bash
dotnet build <project>.csproj -bl:build.binlog
```

Open `build.binlog` with [MSBuild Structured Log Viewer](https://msbuildlog.com/).

## CI note

The separate [observational dependency review](DEPENDENCY-REVIEW.md) reports pull-request
dependency changes and graph limitations. It adds no required gate and does not replace the
resolved NuGet audit described below. A successful job is not a claim of complete graph coverage.

The public, authoritative CI workflow is `.github/workflows/quality.yml` (triggered on every
`push` to `main`, plus manual `workflow_dispatch`).
It builds the Windows desktop graph,
runs NUnit with Cobertura coverage, audits the resolved transitive NuGet graph,
and retains the reports and packages. The `Portable tests on Linux` job
first runs `dotnet format whitespace --folder . --verify-no-changes --exclude .nuget MOBAdisplay/esp32`
(about 15 seconds, no restore) and fails on C# whitespace or final-newline drift (RF-10,
[#451](https://github.com/ahuelsmann/MOBAflow/issues/451)). The Android Release AAB job runs on
`push` to `main` (and pull requests, if enabled) only when the diff changes `MOBAsmart/` or
`quality/analyzer-baseline.android.json` (maintainer decision of 2026-11-08,
[#360](https://github.com/ahuelsmann/MOBAflow/issues/360), extended to `push: main` on 2026-11-27). On all other pushes it is skipped cleanly. Changes in the projects MOBAsmart compiles
(`SharedUI`, `Common`, `Sound`, `Backend`, `MOBAdisplay`, `TrackPlan.Renderer`,
`TrackPlan.Editor`, `TrackLibrary.Base`, `Speech.Base`, `Domain`, `Contracts`),
in repository-wide build inputs (`Directory.*.props`/`.targets`, `global.json`, `NuGet.Config`) and in the
job definition, the change-scope rules and the scripts the job calls do not start it automatically
(accepted trade-off). No release workflow builds the AAB; this job is its only CI evidence. To validate those or
SDK/workload changes on a clean Windows runner,
dispatch Quality with `validate_android=true` against the task branch:

```powershell
gh workflow run quality.yml --ref <task-branch> -f validate_android=true
```

The job installs and verifies workload set 10.0.402, publishes the Release AAB,
enforces the Android analyzer baseline and validates/archives the bundle. It does
not deploy to a device or publish a GitHub Release. The SDK follows the agreed
10.0.4xx feature-band policy in `global.json`: patches at least 10.0.402 are allowed,
so this is a feature-band pin rather than an exact SDK patch pin.

The Linux display job also runs the MOBApi process integration tests
(`MobApiProcessTests`, `RuntimeHubLiveE2ETests`) in the `net10.0` target. Each
fixture starts the built MOBApi as an isolated process on a free local port, so
no running server or hardware is needed. `scripts/Test-TestRunResults.ps1`
fails the step when a selected test is skipped or too few tests run. Locally:

```powershell
dotnet test Test/Test.csproj -p:TargetFrameworks=net10.0 -f net10.0 --filter "FullyQualifiedName~Moba.Test.Integration.MobApiProcessTests|FullyQualifiedName~Moba.Test.Integration.RuntimeHubLiveE2ETests"
```

The `portable-linux` job (check `Portable tests on Linux`) runs the portable
suite on `ubuntu-latest` for every code-changing PR, every push to `main` and
manual runs. It is a required check of the `main` ruleset since 2026-10-19. The filter excludes the `Hardware`
category, the Windows file-lock test
`MobaApiRuntimeDeploymentTests.Create_CopyFailureRemovesPartialRuntimeCopyAndPreservesSource`
and the Skia fixtures `ClockRendererTests`, `Rgb565ConverterTests` and
`SkiaFrameRendererTests`, which run in the Windows desktop job.
`scripts/Test-TestRunResults.ps1` requires at least 2500 passed tests and no
skipped test; the TRX results are archived for 30 days. A Linux-only test failure is fixed in the test or
product code, not excluded, unless the test needs a Windows API. Locally:

```powershell
dotnet test Test/Test.csproj -p:TargetFrameworks=net10.0 -f net10.0 --configuration Release --filter "TestCategory!=Hardware&FullyQualifiedName!=Moba.Test.Common.MobaApiRuntimeDeploymentTests.Create_CopyFailureRemovesPartialRuntimeCopyAndPreservesSource&FullyQualifiedName!~ClockRendererTests&FullyQualifiedName!~Rgb565ConverterTests&FullyQualifiedName!~SkiaFrameRendererTests"
```

Pushes to `main` (and pull requests) that change only documentation paths (`docs/`, `plans/`, `specs/`,
`.specify/`, root Markdown files and GitHub guidance) skip the desktop, display,
Android and mutation jobs; `scripts/Get-QualityChangeScope.ps1` owns that list (comparing `before..sha`
for `push` events when history contains `before`).
GitHub reports those skipped jobs as successful checks. Manual `workflow_dispatch` runs (unless `validate_android=true`) keep Android disabled and run all other jobs;
pushes with an unreachable or unknown `before` commit fail open and classify every scope, Android included, as enabled. Other changes enable
desktop and display; all eight active mutation jobs (`Domain`, `Common`,
`Contracts`, `Speech.Base`, `Backend`, `MOBApi`, `SharedUI` and `TrackPlan.Renderer`) and the ESP32
firmware steps also depend on their transitive input paths. Android runs on pushes and PRs
that change `MOBAsmart/` or `quality/analyzer-baseline.android.json` and with the manual
`validate_android` input. If change detection itself fails, every scoped job, Android included, runs rather than being
skipped. A skipped check is not evidence that tests ran.

The `mobademo` job (check `MOBAdemo frontend, audit and bundle budget`, issue
[#430](https://github.com/ahuelsmann/MOBAflow/issues/430)) builds and tests the browser demo with Node 24 and the .NET
SDK only, without the WinUI or Android workloads. It runs when `MOBAdemo/`, `Test/MOBAdemo/` or a shared build input
(`Test/Test.csproj`, `Moba.slnx`, `global.json`, `version.json`, `NuGet.Config`, `.editorconfig`,
`Directory.Build.*`, `Directory.Packages.props`) changes, and for unknown paths such as the workflow or the scope
script; documentation-only, firmware, Android and other .NET changes skip it. It audits the committed
`package-lock.json` for high or critical npm vulnerabilities before installing anything, runs lint, the frontend unit
tests and `MOBAdemo/build.ps1`, checks that scripts and style sheets stay within 200,000 bytes of Brotli
(`MOBAdemo/Test-BundleBudget.ps1`, self-tested by `MOBAdemo/Test-BundleBudget.Tests.ps1`), and runs the
`Moba.Test.MOBAdemo` NUnit tests through the result guard. Since 2026-11-24 it is not a required check yet; a new
npm advisory turns it red on the next run without a change to the lockfile.

Code changes also select two expensive parts by the paths they read. The
ESP32 firmware steps (PlatformIO install, native tests, build and archive) run
when `MOBAdisplay/esp32/` changes or an unknown input path requires them. All
eight active mutation jobs (`Domain`, `Common`, `Contracts`, `Speech.Base`,
`Backend`, `MOBApi`, `SharedUI` and `TrackPlan.Renderer`) run only when a path in that lane's
transitive project, linked test, copied fixture or Stryker configuration
closure changes, or when a shared `.NET` build/tool config or
`MutationTest/mutation-lanes.json` changes—so desktop-only, mobile-only or
`MOBAdemo`-only pull requests skip all eight mutation jobs. A path outside the
known `.NET` areas, such as `.github/workflows/quality.yml`, `scripts/`, or a
new top-level folder, fails open and enables both firmware and all eight
mutation jobs. The jobs keep their required check names; skipped steps and a
skipped job count as successful.
`scripts/Get-QualityChangeScope.Tests.ps1` checks these rules dynamically across
every active lane's transitive project and copied fixture closure and verifies
that every `quality.yml` job reading the scope compares it only with `!= 'false'`
and keeps `!cancelled()` or `always()` in its condition.

The repository consistency job also checks source-derived package and mutation
documentation facts and runs their offline boundary tests. Documentation and
wiki impact beyond these deterministic facts is recorded through the existing
delivery process and independent Claude PR review; see
[documentation consistency](DOCUMENTATION-CONSISTENCY.md).

The repository consistency job also lints every workflow with a pinned,
checksum-verified actionlint release and checks internal documentation links
and images with `scripts/Test-DocumentationLinks.ps1`. External links are
checked weekly and on demand by `.github/workflows/documentation-links.yml`,
so an unreachable foreign server does not block a pull request. Run the
internal check locally with `./scripts/Test-DocumentationLinks.ps1`; add
`-IncludeExternal` to request external links as well.
Temporary HTTP 408/500/502/503/504 and network failures get up to three attempts,
with one- and two-second retry delays. Persistent failures and HTTP 403/404 still
fail the check; the existing HTTP 429 tolerance is unchanged.

The workflow enforces a coverage ratchet from `Test/coverage-thresholds.json`.
The thresholds are per production assembly as well as global, so an improvement
in one project cannot hide a regression in another. Generated `obj` sources are
excluded; handwritten application code remains part of the measurement.

The analyzer baselines in `quality/` must match exactly, so fixed diagnostics
also fail the gate until the baseline is refreshed. When the only difference is
removed or decreased diagnostics, the failed run attaches the refreshed file as
the `refreshed-analyzer-baselines-desktop-*` artifact. Review it, copy it over
the matching file in `quality/` and run
`scripts/Test-LineEndings.ps1 -Path <file> -Fix`. New or increased diagnostics
never produce a refreshed file; fix them instead.

CI checks `quality/analyzer-baseline.android.json` only when the Android
Release AAB job runs: on PRs that change `MOBAsmart/` or that baseline, and on a
manual `validate_android` dispatch. When a change touches other code that
MOBAsmart compiles, dispatch that job or refresh and check the baseline locally
with the MAUI Android workload installed:

```powershell
Remove-Item -Recurse -Force artifacts/analyzers -ErrorAction SilentlyContinue
dotnet build MOBAsmart/MOBAsmart.csproj -f net10.0-android -c Release --no-incremental -m:1 -p:MobaAnalyzerGate=true -p:UseSharedCompilation=false
./scripts/Test-AnalyzerBaseline.ps1 -SarifRoot artifacts/analyzers/Release -BaselinePath quality/analyzer-baseline.android.json
```

Add `-UpdateBaseline` only when the reported difference is removed or decreased
diagnostics; fix new or increased diagnostics instead.

Run the same checks locally after producing a Release Cobertura report:

```powershell
./scripts/Test-CoverageThresholds.ps1 -CoveragePath <coverage.cobertura.xml>
./scripts/Test-MutationLaneCoverage.ps1
```

### Deliverables, lanes and required checks

Every supported deliverable has a documented local command and a CI lane (RF-07,
[#360](https://github.com/ahuelsmann/MOBAflow/issues/360), complete since 2026-11-20). The lanes are jobs of
[Quality CI](../../.github/workflows/quality.yml) unless noted.

| Deliverable | Local command | CI lane |
| --- | --- | --- |
| Portable libraries and tests on Linux | `dotnet test Test/Test.csproj -p:TargetFrameworks=net10.0 -f net10.0` | `portable-linux`, with the C# whitespace gate |
| Windows desktop, Windows test suite, coverage, analyzer gates, NuGet audit | `dotnet test Test/Test.csproj -f net10.0-windows10.0.22621.0` | `desktop` |
| MOBApi host and its process integration tests | `dotnet build MOBApi/MOBApi.csproj` | `display-protocol` and the `desktop` test graph |
| Display host, parser and ESP32-S3 firmware | `dotnet build MOBAdisplay/MOBAdisplay.csproj`; PlatformIO in `MOBAdisplay/esp32` | `display-protocol` (firmware when firmware paths change) |
| Android Release AAB | the Release AAB steps above; `scripts/Test-AndroidAppBundle.ps1` | `android-release` on PRs that change `MOBAsmart/**` or the Android analyzer baseline, or by manual dispatch (maintainer decision of 2026-11-08); the AAB artifact is kept 30 days |
| Mutation lanes | `scripts/Invoke-MutationLane.ps1 -LaneName <lane>` | one `mutation-<lane>` job per active lane; Backend runs as a part matrix plus `mutation-backend-verdict` (below) |
| MOBAdemo web demo (frontend, audit, 200 KB budget, host tests) | `pwsh MOBAdemo/build.ps1`, then `pwsh MOBAdemo/Test-BundleBudget.ps1 -Path MOBAdemo/Host/wwwroot-build` | `mobademo` (not required yet) |
| C# formatting | `dotnet format whitespace --folder . --verify-no-changes --exclude .nuget MOBAdisplay/esp32` | step of `portable-linux` |
| Documentation and repository instructions | `scripts/Test-DocumentationLinks.ps1`, `scripts/Test-InstructionConsistency.ps1` | `instruction-consistency`; external links on a schedule |
| Release package | [Release Studio](../../.github/workflows/release-studio.yml) (`MOBAflow` and `MOBApi` only) | manual release workflow |

The `main` ruleset requires these checks and an up-to-date branch: Repository instruction consistency; Windows
desktop build, tests, and coverage; Display protocol host, parser, and firmware; Android Release AAB; Domain
mutation testing; SonarCloud Code Analysis; Portable tests on Linux. A skipped scoped job satisfies its required
check but is no evidence of a build. The other mutation lanes (Common, Contracts, Speech.Base, Backend, MOBApi,
SharedUI and TrackPlan.Renderer) do not block a merge in GitHub; the [master
coordination](../../.github/instructions/master-coordination.instructions.md) rules still require them to be green, or
skipped by the change filter, on the reviewed head before auto-merge is armed. The desktop and Linux jobs archive
their test results (the desktop job also its coverage), the mutation jobs their reports, `android-release` the AAB
and `display-protocol` the ESP32 bundle as workflow artifacts; the MOBApi integration results of `display-protocol`
are checked but not archived.

### Active mutation lanes

[`mutation-lanes.json`](../../MutationTest/mutation-lanes.json) registers every test
fixture. Lanes marked `planned` do not claim mutation coverage. The `architecture`
lane has no production project: its tests read project files and sources, so
production-code mutations do not exercise them. Active lanes additionally declare their Stryker
configuration. The registry guard evaluates each configured host's actual MSBuild `Compile` items
and production reference; registration alone is not enough. It rejects missing active fixtures and
test-case filters. Planned lanes remain explicitly outside the mutation guarantee.

#### Split lanes (parts)

A lane that is too slow for one job gets `parts` in the registry (#592): each part has a name and Stryker `mutate`
patterns, relative to the production project. The Backend lane has `recording` (`Service/AutomationTestbench/**`,
`Service/Recording/**`), `service` (the rest of `Service/**`) and `core` (everything outside `Service/`); `service`
and `core` are written as exclusions, so a new file falls into exactly one part. The registry guard resolves the
patterns against the production files and rejects a file that is in no part or in two parts, a part without
patterns, duplicate part names, and an inclusion after an exclusion. The Stryker configuration stays the single
source for test host, mutation level and threshold: every part runs all registered tests and the whole Stryker
configuration, and `Invoke-MutationLane.ps1 -PartName <part>` only adds the part's `--mutate` patterns and
`--break-at 0`. Without `-PartName` a lane with parts runs completely with its own threshold.

Measured with Stryker 5.2.0: mutant IDs are assigned for the whole project before the `mutate` filter is applied, so
they are the same in every part of one commit. A mutant outside a part is reported as `Ignored` with the reason
`Removed by mutate filter`, or is missing from the report; compile-error mutants are reported in every part. Only
`Killed`, `Survived`, `Timeout` and `NoCoverage` mutants are scored.

Each part writes a `part-result.json` (lane, part, commit, duration, report path) next to its report and archives
both as `backend-mutation-<part>-<run number>`. The `mutation-backend-verdict` job (check name `Backend mutation
testing`) runs `scripts/Test-MutationLaneVerdict.ps1` with `always()` and fails unless the parts job succeeded;
every part of the registry delivered exactly one report, all of one commit with the same tests and source files;
no scored mutant was judged in two parts or outside its part, and each reported mutant was judged by the part that owns
its file; every part tested at least one mutant; and the combined score reaches the unchanged break threshold. The score is
Stryker's:
(killed + timeout) / (killed + timeout + survived + no coverage), compared unrounded; exactly the threshold passes.
One weak part does not fail the lane; the job log and summary list tested mutants and score of each part.
Stryker omits the mutants of a file that no part selects, so the verdict cannot see such a gap. The guard
`scripts/Test-MutationLaneCoverage.ps1` prevents it: every production file belongs to exactly one part, and only three
case-sensitive pattern forms are accepted, because Stryker reads other wildcards differently: `**/*.cs`, `Folder/**` and
`Folder/File.cs`, each with an optional leading `!`.
A lane skipped by the change scope skips the parts and the verdict; a failed scope detection runs both.

<!-- documentation-facts:mutation:start -->
| Active lane | Production project | Test project | Stryker configuration | Break threshold |
| --- | --- | --- | --- | --- |
| domain | `Domain/Domain.csproj` | `MutationTest/Domain.MutationTests.csproj` | [`stryker-config.json`](../../MutationTest/stryker-config.json) | 90% |
| backend | `Backend/Backend.csproj` | `MutationTest/Backend/Backend.MutationTests.csproj` | [`stryker-backend-config.json`](../../MutationTest/stryker-backend-config.json) | 47% |
| common | `Common/Common.csproj` | `MutationTest/Common/Common.MutationTests.csproj` | [`stryker-common-config.json`](../../MutationTest/stryker-common-config.json) | 63% |
| contracts | `Contracts/Contracts.csproj` | `MutationTest/Contracts/Contracts.MutationTests.csproj` | [`stryker-contracts-config.json`](../../MutationTest/stryker-contracts-config.json) | 68% |
| shared-ui | `SharedUI/SharedUI.csproj` | `MutationTest/SharedUI/SharedUI.MutationTests.csproj` | [`stryker-shared-ui-config.json`](../../MutationTest/stryker-shared-ui-config.json) | 46% |
| api | `MOBApi/MOBApi.csproj` | `MutationTest/Api/Api.MutationTests.csproj` | [`stryker-api-config.json`](../../MutationTest/stryker-api-config.json) | 74% |
| track-plan-renderer | `TrackPlan.Renderer/TrackPlan.Renderer.csproj` | `MutationTest/TrackPlan.Renderer/TrackPlan.Renderer.MutationTests.csproj` | [`stryker-track-plan-renderer-config.json`](../../MutationTest/stryker-track-plan-renderer-config.json) | 85% |
| speech-base | `Speech.Base/Speech.Base.csproj` | `MutationTest/Speech.Base/Speech.Base.MutationTests.csproj` | [`stryker-speech-base-config.json`](../../MutationTest/stryker-speech-base-config.json) | 65% |
<!-- documentation-facts:mutation:end -->

All eight active lanes (`Domain`, `Common`, `Contracts`, `Speech.Base`, `Backend`, `SharedUI`, `MOBApi` and `TrackPlan.Renderer`) run on pull requests only when their transitive inputs, shared `.NET`/Stryker config, or unknown paths change.
All eight also run on main pushes and manual Quality runs. Domain, Contracts, Speech.Base, Backend, SharedUI, MOBApi and TrackPlan.Renderer run on
Linux. Common uses Windows because its existing fixtures include Windows-specific
photo paths. Its concurrency is limited to four test processes. The Common lane includes selected Backend test
fixtures for Common contracts and `SpeechSettingsTests.cs`; it does not mutate Backend production code.
Speech.Base mutates the entire assembly, including the audio cache, shared synthesis and WAV handling.
Its four portable Speech fixtures use fake providers/players and four Stryker processes. Windows-only
host integration cases and the separate Piper/SystemSpeech assemblies are outside this lane.
Backend mutates the entire assembly with every fixture under `Test/Backend/`, the workflow end-to-end
fixture and the Z21 DCC decoder tests (about 35 minutes with four Stryker
processes). The MOBApi lane mutates `MOBApi` with the in-process fixtures under `Test/MOBApi/` (about two
minutes locally); the MOBApi process fixtures start real processes, cannot detect mutants and stay in the planned
`api-process` lane. The SharedUI lane mutates `SharedUI` with every fixture under `Test/SharedUI/`, the track-layout
architecture fixture parts that `SignalBoxPropertiesViewModelTests` extends, and the shared test helpers. It is the
largest lane (about 12,000 mutants; 63 minutes locally and 51 minutes in CI with four Stryker processes). Methods that
Stryker puts into Safe Mode are excluded from the score; see [Safe Mode](#safe-mode-and-methods-outside-the-gate).
The Contracts lane mutates `Contracts` (wire contracts, about 260 mutants, under one minute) with every fixture under
`Test/Contracts/`; it has no Safe-Mode sites.
The `TrackPlan.Renderer` lane mutates `TrackPlan.Renderer` (about 189 mutants, under one minute) with the renderer-facing
fixtures under `Test/TrackPlanRenderer/` (`PathToSvgConverterTests.cs`, `PlacedTrackPlanEditorTests.cs` and
`SvgExporterTests.cs`); editor-only fixtures under `Test/TrackPlanRenderer/` remain in the planned `track-plan-editor`
lane.
Thresholds come from the configuration files; the Common, Contracts, Speech.Base, Backend, SharedUI, MOBApi and TrackPlan.Renderer minimums are baseline
safeguards, not targets for test quality. Speech.Base keeps scheduling-only `ConfigureAwait`
mutants visible rather than excluding them to inflate the score.

Run the ordinary tests successfully before interpreting a mutation score. Use
Windows for a local run of all lanes and stop on any failed command:

```powershell
dotnet tool restore
if ($LASTEXITCODE -ne 0) { throw "Tool restore failed." }
# Use new output directories; existing directories are rejected, not deleted.
./scripts/Invoke-MutationLane.ps1 -LaneName domain -OutputPath artifacts/mutation/domain-local
./scripts/Invoke-MutationLane.ps1 -LaneName common -OutputPath artifacts/mutation/common-local
./scripts/Invoke-MutationLane.ps1 -LaneName contracts -OutputPath artifacts/mutation/contracts-local
./scripts/Invoke-MutationLane.ps1 -LaneName speech-base -OutputPath artifacts/mutation/speech-base-local
./scripts/Invoke-MutationLane.ps1 -LaneName backend -OutputPath artifacts/mutation/backend-local
./scripts/Invoke-MutationLane.ps1 -LaneName api -OutputPath artifacts/mutation/api-local
./scripts/Invoke-MutationLane.ps1 -LaneName shared-ui -OutputPath artifacts/mutation/shared-ui-local
./scripts/Invoke-MutationLane.ps1 -LaneName track-plan-renderer -OutputPath artifacts/mutation/track-plan-renderer-local
```

On Linux, run the Domain, Contracts, Speech.Base, Backend, MOBApi, SharedUI and TrackPlan.Renderer lanes; omit the Windows-specific Common lane. Run
Stryker and ordinary builds/tests sequentially: Stryker recreates shared
intermediate files. CI uses the same runner, which requires a nonempty, fully passing ordinary-test
TRX baseline before starting Stryker. It validates the new JSON report's production root, registered
test files, test-case names/count and final mutant statuses. At least one mutant must actually have
run against tests; all-ignored, compile-error-only or uncovered-only reports cannot pass. Surviving
and uncovered mutants remain visible and subject to the unchanged Stryker score thresholds.
The jobs archive the baseline, report and Stryker logs below `artifacts/mutation/<lane>/`, including
on failure. `scripts/Test-MutationGuards.Tests.ps1` tests rejection paths in the Windows quality job.
Intentional job skips retain the path-selection rules above and are not execution evidence.

#### Working with surviving mutants

Classify each surviving or uncovered mutant; mutant IDs are not stable between runs, so record project, file, method,
mutation kind, report commit, contract, risk and the test or rationale instead.

| Category | Action |
| --- | --- |
| Relevant existing test not in the lane host | Include it and its helpers in the host; confirm the tests are discovered |
| Meaningful change not detected | Strengthen an assertion or add the missing behavior case; the test must pass the original code and detect the mutant |
| Confirmed production defect | Add a failing regression test first, then the smallest fix |
| Equivalent mutant | Prove it: state the valid input range and why no observable behavior differs (messages and error precedence can be observable) |
| Contract or ownership unclear | Keep it open and inspect callers and requirements; no speculative fix |

Rules:

- Never exclude files, strings or mutation types, and never remove production code, to raise a score.
- Never derive expected values from the production tables under test.
- Coordinate asynchronous tests deterministically, not with sleeps. A mutant that changes a delay can turn a
  wall-clock test into a timeout; move such tests to `TimeProvider`-based fakes instead of excluding them. A timeout
  counts as detected but is no substitute for a precise assertion.
- A floor is raised only from comparable CI runs (same platform, tool version and compile-error set) and is never
  lowered automatically; a lower CI score is a finding to investigate.
- A lane that outgrows its job timeout is split by namespace, not trimmed by excluding mutants.
- Coverage thresholds in `Test/coverage-thresholds.json` only rise after a measured improvement and never fall without
  an approved rationale. An empty coverage report with zero instrumented lines is an invalid measurement, not 0%.
  Keep portable, Windows and Android measurements separate.

#### Safe Mode and methods outside the gate

Stryker.NET reports CS0165 ("Use of unassigned local variable") when a mutant removes the `return`, `continue` or
`throw` of a guard that introduces a variable (`is not { } x`, an `out` argument after `||`, or an assignment inside
`try`) and the variable is read after the guard. The compile error points outside the mutant, so Stryker cannot
attribute it, puts the whole method into Safe Mode and counts all its mutants as compile errors: no result gates that
method. A mutant that fails to compile elsewhere (for example CS0411 on an uninferable generic call) removes the mutants
of the whole file the same way. Watch the `Safe Mode!` lines of a lane's log.

Rewrite such a method behaviour-neutrally instead of excluding it: assign the variable unconditionally and then check it,
use `as` with `?? throw`, or move a `try`/`catch` assignment into a small helper that returns the value or `null`.
A variable that a guard introduces must not be read after the guard. The Backend, MOBApi and SharedUI lanes have no
Safe-Mode site left (RF-09, #366).

#### Planned lanes with measured reasons

RF-09 measured three candidates on 2026-11-18 with throwaway lane hosts on Linux (nothing of the probes is committed;
the scores are not floors; a lane's floor is set from measured evidence with a margin and is never lowered automatically):

| Candidate | Mutants | Run time | Score | Decision |
| --- | ---: | ---: | ---: | --- |
| `contracts` | 264 | 38 s | 76.85% | active; no Safe Mode |
| `track-plan-renderer` (`TrackPlan.Renderer`, 24 renderer fixtures) | 189 | 65 s | 26.51% | initially `planned` (104 of 110 survivors in `PlacedTrackPlanSvgRenderer`); renderer assertions strengthened in [#497](https://github.com/ahuelsmann/MOBAflow/issues/497) and lane activated at 96.99% (189 mutants, 51 s, 27 tests), splitting `track-plan-editor` out as `planned` |
| `display` (`MOBAdisplay`, 167 tests without the Skia and hardware fixtures) | 1,643 | 413 s | 50.70% | stays planned: 237 uncovered mutants are in `ClockRenderer` and `Rgb565Converter`, whose Skia tests cannot run on Linux, and two Safe-Mode sites (`EnsureNegotiatedAsync`, `SendResultAsync`) remain; a Windows lane costs more than it adds now |
| `sound` (2 files, 34 lines: the contract and its null object) | - | - | - | stays `planned` in the registry (every fixture is registered) and never gets an active lane: nothing to mutate meaningfully |
