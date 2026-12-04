# Issues #137 and #130: shared solution history preparation

**GitHub Issue**: #137
**Related Issue**: [#130](https://github.com/ahuelsmann/MOBAflow/issues/130)
**Spec Kit**: Feature: specs/025-solution-undo-redo
**Status**: Specified in [`specs/025-solution-undo-redo`](../specs/025-solution-undo-redo/spec.md); ready for sliced implementation.

## Current Baseline (Refreshed 2026-12-03)

- `RF-23` ([#191](https://github.com/ahuelsmann/MOBAflow/issues/191)) and `RF-24` ([#219](https://github.com/ahuelsmann/MOBAflow/issues/219)) are **complete and closed on `main`**.
- `#130` was **closed on 2026-11-16**; its `EventManagerViewModel` private JSON stacks remain to be folded into the shared history (`Slice 3B`).
- `VehicleUsage` was removed in `004-remove-maintenance` and MUST NOT be reintroduced.
- Binding maintainer COO decisions (2026-11-23 on `#137`):
  1. In-house implementation, zero external NuGet dependency (`DefaultUnDo`, `GuiLabs.Undo`, and `Memento` rejected).
  2. `TrackPlan` (`TrackPlanEditorService` / `TrackPlan.Editor/UndoRedoService<T>`) is part of v1 as the final code slice (`Slice 4`).
  3. Text edits count as one step per commit / lost focus.
  4. Missing undo/redo targets are skipped safely with a user-facing status message.
  5. Bounded history limit = `100` steps.
  6. `Ctrl+Z` / `Ctrl+Y` inside a focused `TextBox` (or `NumberBox` / `PasswordBox` / `RichEditBox`) only undoes/redoes that text box.

The authoritative specification, architecture plan, slice tasks (`T001`–`T025`), and validation commands now live in [`specs/025-solution-undo-redo/`](../specs/025-solution-undo-redo/spec.md). Delete this preparation file in Slice 5 upon `#137` completion and acceptance (matching [`ADR-0001`](../docs/developer/adr/ADR-0001-modularization-and-component-boundaries.md)).
