# Changelog

Notable user-facing changes are recorded here. MOBAflow versions are identified
by signed [Git tags](https://github.com/ahuelsmann/MOBAflow/tags). GitHub release
packages are not published yet.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and
the version tags follow [Semantic Versioning](https://semver.org/).

## Unreleased

### Removed

- The global Z21 address and port in the app settings, MOBApi's runtime settings
  and MOBAsmart's own Z21 search. Each project names its Z21.
- Sign-in, pairing and credentials between MOBAflow, MOBAsmart and MOBApi, including
  the pairing QR code, the MOBAsmart Pairing tab, the HTTPS port with certificate
  pinning and the desktop host enrollment. MOBAflow targets a private household:
  every device in the home network connects over plain HTTP without setup steps.
  Installations that need authentication fork the repository.
- The MOBApi anonymous-read migration, including its observation window, readiness
  evidence endpoints and the runtime lookup of GitHub issue comments. Reading without
  credentials stays available.
- Vehicle maintenance plans, calendar reminders, history and status filters for all rolling stock.
  Vehicle inventory, decoder/CV backups and locomotive passports remain available.

### Added

- A simulated Z21 (no hardware) for working without a layout: turn it on with
  `Z21.Simulator.Enabled` in `appsettings.json` or `--z21-simulator`; the Z21
  Finder then lists **Simulated Z21 (no hardware)**. `--z21-simulator-only`
  blocks every real Z21 for that run (#476).
- Settings > Developer switches the simulated Z21 for the next start and says when
  a restart is needed. A **Simulated** tag marks the simulated Z21 in the Z21
  Finder, the project list, the project properties and the status bar, which also
  shows **Simulator-only mode – real Z21 blocked**. Screen readers name it
  "Simulated Z21" first and hear a polite announcement once the connection itself
  reports the simulated Z21; Enter assigns the focused Z21 in the finder (#476).
- The simulated Z21 drives locomotives: it keeps speed and direction (128 steps,
  addresses 1–9999), answers locomotive state requests, reports changes of
  requested locomotives, and stops every locomotive on an emergency stop. It
  refuses malformed drive commands, such as an address of 128 or more without
  the long-address marker, and records why (#476).
- The simulated Z21 also keeps locomotive functions F0–F31 and the position of
  turnouts (addresses 1–2048), answers position queries, and confirms every
  turnout command that activates an output, so the interlocking sees its turnouts confirmed without
  hardware. A real Z21's behaviour for a turnout whose position did not change
  has not been checked (#476).
- **Monitor** shows a **Simulated Z21** column while the simulator is on: track
  power, emergency stop, locomotives, turnouts, occupied feedback inputs and the
  decoded log with the reason for every refused command. **Occupied** and **Free**
  report a feedback input (InPort 1–160) like a real track contact, so journeys
  and counters run without a layout (#476).
- A sample solution for the simulated Z21, `Samples\simulated-layout.json` in the
  MOBAflow folder, with one locomotive and a journey that advances on InPort 1 (#476).
- One runtime and one Z21 connection per project of the loaded solution; projects
  run concurrently with isolated feedback, counters and remote commands.
- Per-project Z21 assignment with the solution page's Z21 Finder and duplicate
  endpoint diagnostics; MOBAsmart selects a project and uses its address and port.
- A confirmation before switching solutions or deleting a connected project;
  affected runtimes stop known locomotives before disposal.
- Closing MOBAflow shows no stop-trains prompt and keeps the trains running, also
  when MOBAflow ends unexpectedly; a normal close closes its Z21 connections
  without a stop command (#426).

- Event Manager for visually editing ordered journey feedback sequences.
- Feedback-sequence progress persistence and MOBApi endpoints for mobile/runtime
  synchronization.
- Automation Testbench (#35): isolated virtual-time scenario runner (`Isolated test run`,
  `Synthetic input`) reusing production counter, journey, workflow, and whistle services
  with zero external I/O, Play/Pause/Single-step/Cancel/Restart/speed controls, typed
  expectation matching with first-mismatch diagnostics and complete trace, undoable scenario
  CRUD saved with projects, and guarded navigation/session transitions.
- Isolated runtime deployment for the MOBApi process started by MOBAflow.
- PlatformIO ESP32-S3 firmware with Wi-Fi provisioning, UDP line-frame receive,
  RGB565 framebuffer assembly and ST7789 output.
- Spec Kit workflow, focused mutation-test lanes and coverage thresholds.

### Fixed

- Z21 track-power, emergency-stop, programming-mode, and short-circuit broadcasts
  (`0x61` and `0x81 0x00`) now decode per the Z21 LAN protocol, preserve unrelated flags
  across partial broadcasts, and clear on disconnect; invalid turnout states (`ZZ = 11`)
  are rejected and `TryParseLocoInfo` documents and decodes 128 speed steps (`KKK = 4`)
  accurately (#584).
- Feedback from R-Bus modules 9 and 10 (InPort 65 to 80) now arrives, and modules 11 to 20 use
  InPort 81 to 160. Before, modules 9, 10, 19 and 20 were ignored and module 11 was reported as
  InPort 65. Inputs of modules 1 to 8 (InPort 1 to 64) keep their numbers. If your layout has
  more than 8 modules, check the InPort numbers everywhere you entered them, for example in
  **Event Manager**, the track plan, whistle rules and the interlocking (#595).
- A turnout command in the interlocking whose confirmation never arrives now ends as failed
  after 5 seconds, and the turnout can be commanded again. Before, it stayed pending and its
  buttons stayed disabled until the connection dropped or the project was switched. The 5
  seconds run on a steady clock, so changing the PC clock does not shorten or lengthen them.
  The status message names the turnout and says it did not confirm and asks to check it;
  it also tells when the command ended without a result (for example after a lost
  connection) or when the turnout reports another position. Nothing is sent
  again on its own; a complete matching report that arrives later still confirms the turnout
  (#590).
- After switching projects, the interlocking view shows the known turnout states of the new project
  at once. Before, they stayed empty until the next report from the layout (#590).
- In the interlocking, a confirmed turnout whose reports now contradict its position (for example a
  three-way turnout that was confirmed as left and then reports the right-hand value on one address)
  is shown as unknown instead of keeping the old position. The next complete matching report confirms it
  again. A report that is only missing does not change a confirmed turnout (#591).
- When a turnout command times out, the reports that already arrived in time are kept. Before, a
  turnout whose first report came before and whose second came after the 5 seconds stayed failed, and a
  timeout also erased the partial reports of another turnout on the same address. Reports from before a
  new command still never confirm it (#591).
- After a timeout, a new command in the other position shows its own status message, even when a
  report from the layout arrives just before the result of the command (#591).
- A raw Z21 command that is incomplete (for example a single placeholder byte) is no longer
  sent. Its workflow does not start and the workflow check names the action and its step. When
  the stored bytes can be read but are not a complete command, the command editor also says so
  and suggests entering a locomotive address or deleting the action; for empty or unreadable
  bytes the workflow is blocked without that hint. Complete raw commands are still sent exactly
  as stored (#582).
- Turnout feedback in the interlocking is now matched to the right turnout. The Z21 reports a turnout
  address one lower than the one in the project, so a reply for turnout 5 was applied to turnout 4, and
  the sample project's turnout 100 never got a confirmation. A reply that says a turnout was never switched
  now only makes the turnouts that use the reported address unknown, and a turnout with a command in progress
  keeps that command; before, it reset the state of every turnout. Found by code review;
  not checked on a real Z21 (#589).
- The request for a turnout's state announced a length one byte too long, so a Z21 could ignore
  it and the turnout state went unanswered. The request now has its real length (#585).
- Train Control and workflow drive commands now encode the speed step the way the Z21
  specification defines it, so a requested step is no longer off by one (#578).
- Drive actions saved in an older format are blocked until you confirm their
  direction in the action editor; the workflow validation names the action.
- The Automation Testbench recorder now records the speed step of a drive command.
- Commands with an unsupported format are now held back instead of being sent.

### Changed

- Undo and redo (Ctrl+Z / Ctrl+Y) no longer change the solution while a dialog is open, and a train card photo that
  cannot be decoded is now left out of the card dialog like a missing photo (no empty image announced to screen readers).
- Undo and redo follow-ups: a failed save after a CV backup import now says the backup was imported but not saved
  (instead of "CV import failed"), track plan edits made while auto-save is paused keep their undo step, track plan
  edits after the plan was replaced from outside show a status message, and function symbol or colour changes of
  locomotives from another project are undoable.
- A solution session owns loading, selection, dirty state and auto-save. Saved
  master-data changes refresh runtime definitions while keeping journey progress,
  current signal aspects and running workflows.
- MOBApi caches snapshots per project and validates the project named by remote
  commands. Global Z21 settings, runtime-settings endpoints and the phone's Z21
  discovery are removed.

- MOBApi validates remote locomotive, function, signal and journey-reset commands
  before they reach MOBAflow and rejects invalid values; its fallback command queue
  holds at most 128 commands and rejects further commands while full.
- Journeys now use explicit ordered feedback steps instead of one global
  `Journey.InPort` trigger.
- Stations remain physical project entities; the former virtual-station and
  station-list-mode concepts were removed.
- JSON validation and domain conversion for current workflow payloads and track
  layout data were tightened.
- Documentation was reconciled with the current apps, runtime, API and display
  firmware; the README now focuses on apps and features.

## 0.2.0 - 2026-07-18

### Added

- Locomotive maintenance plans and deterministic due-state calculation.
- Decoder/CV snapshots with validation, comparison and export.
- Printable, privacy-safe locomotive passports.
- Feedback-triggered locomotive whistle rules with delay, duration and
  cancellation handling.
- Digital-address conflict detection and structured project diagnostics.
- GitHub-native roadmap, Kanban guidance, issue forms, quality workflow and
  signed-tag Release Studio.
- Transitive dependency/vulnerability reporting and release-package checks.

### Changed

- Updated the repository to the .NET 10 SDK and current servicing package line.
- Consolidated shared UI control through `IMobaRuntime` and immutable runtime
  snapshots.
- Improved WinUI layout persistence, navigation and rolling-stock management.

## 0.1.1 - 2026-02-26

### Added

- MinVer-based version calculation from plain signed Semantic Version tags.
- Build and documentation updates for the Windows, Android and API projects.

### Changed

- Improved repository configuration and development guidance.

## Earlier preview history

Before the signed `0.1.1` tag, the repository established the initial MOBAflow
preview: direct Z21 UDP communication, journeys, workflows, track-plan and
signal-box experiments, Windows/Android hosts, MOBApi discovery, speech/audio,
runtime snapshots and the first display renderer.

Detailed commit-level history remains available in
[Git](https://github.com/ahuelsmann/MOBAflow/commits/main/).
