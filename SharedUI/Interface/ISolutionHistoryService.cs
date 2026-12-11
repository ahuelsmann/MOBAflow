// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.SharedUI.Interface;

using System.ComponentModel;

/// <summary>Outcome of attempting to record a mutation in <see cref="ISolutionHistoryService"/>.</summary>
public enum HistoryRecordResult
{
    /// <summary>A new undoable entry was pushed.</summary>
    Recorded,

    /// <summary>The mutation was merged into the open entry with the same coalesce key.</summary>
    Coalesced,

    /// <summary>The mutation was appended to an open transaction scope.</summary>
    DeferredToScope,

    /// <summary>The mutation was ignored because history replay is active.</summary>
    Ignored,
}

/// <summary>
/// Atomic transaction scope. <see cref="Complete"/> before disposing commits one undoable step; disposing without
/// it rolls the recorded mutations back (best effort, never throws, failures go to the status message).
/// </summary>
public interface ISolutionHistoryScope : IDisposable
{
    /// <summary>Marks the scope as complete so disposal commits its recorded mutations.</summary>
    void Complete();

    /// <summary>Rolls back now; every step is attempted and failures surface as one <see cref="AggregateException"/>.</summary>
    void Rollback();
}

/// <summary>Raised after an undo, redo or scope rollback was applied to the model.</summary>
/// <param name="isUndo">Whether the step was reverted (undo or rollback).</param>
/// <param name="description">Description of the applied step.</param>
/// <param name="owners">Distinct owner objects recorded with the affected edits (for example the owning project).</param>
public sealed class HistoryAppliedEventArgs(bool isUndo, string description, IReadOnlyList<object>? owners = null) : EventArgs
{
    /// <summary>Gets whether the applied step was an undo (or rollback).</summary>
    public bool IsUndo { get; } = isUndo;

    /// <summary>Gets the description of the applied step.</summary>
    public string Description { get; } = description;

    /// <summary>Gets the owners of the affected edits, so the right project runtime can be refreshed.</summary>
    public IReadOnlyList<object> Owners { get; } = owners ?? [];
}

/// <summary>Bounded, platform-neutral Undo/Redo history shared across a solution session.</summary>
public interface ISolutionHistoryService : INotifyPropertyChanged
{
    /// <summary>Raised whenever stacks, descriptions or the status message change.</summary>
    event EventHandler? HistoryChanged;

    /// <summary>Raised immediately before a step starts mutating the model.</summary>
    event EventHandler? StepApplying;

    /// <summary>Raised after a step (also a partially failed one or a scope rollback) mutated the model.</summary>
    event EventHandler<HistoryAppliedEventArgs>? StepApplied;

    /// <summary>Raised when a subscriber of a history notification threw; the history operation itself is unaffected.</summary>
    event EventHandler<System.IO.ErrorEventArgs>? SubscriberFailed;

    /// <summary>Gets the maximum number of retained undo steps (default 100).</summary>
    int MaxCapacity { get; }

    /// <summary>Gets whether an undoable step is available.</summary>
    bool CanUndo { get; }

    /// <summary>Gets whether a redoable step is available.</summary>
    bool CanRedo { get; }

    /// <summary>Gets the number of undo steps.</summary>
    int UndoCount { get; }

    /// <summary>Gets the number of redo steps.</summary>
    int RedoCount { get; }

    /// <summary>Gets the description of the next undo step, or <c>null</c>.</summary>
    string? UndoDescription { get; }

    /// <summary>Gets the description of the next redo step, or <c>null</c>.</summary>
    string? RedoDescription { get; }

    /// <summary>Gets whether an undo, redo or rollback is currently mutating the model.</summary>
    bool IsApplyingHistory { get; }

    /// <summary>Gets the latest user-facing status or warning message.</summary>
    string? StatusMessage { get; }

    /// <summary>Records an undoable edit; ignored while <see cref="IsApplyingHistory"/> is <c>true</c>.</summary>
    /// <param name="description">Short user-facing description.</param>
    /// <param name="undo">Restores the state before the edit.</param>
    /// <param name="redo">Reapplies the edit.</param>
    /// <param name="canApply">Optional check that the target still exists before replay.</param>
    /// <param name="coalesceKey">Optional key merging consecutive unsealed edits of the same target.</param>
    /// <param name="owner">Optional owner (for example the owning project) reported in <see cref="HistoryAppliedEventArgs.Owners"/>.</param>
    /// <param name="blockedReason">
    /// Optional check before a replay (argument: whether it is an undo) that returns a user-facing reason when the step
    /// must not run now, for example because a deletion would remove a runtime-controlled locomotive. The step is then
    /// skipped, stays where it is and the reason becomes <see cref="StatusMessage"/>.
    /// </param>
    HistoryRecordResult Record(
        string description,
        Action undo,
        Action redo,
        Func<bool>? canApply = null,
        string? coalesceKey = null,
        object? owner = null,
        Func<bool, string?>? blockedReason = null);

    /// <summary>
    /// Begins a transaction scope. Disposing an outer scope first rolls back inner scopes that were leaked
    /// (never disposed); disposing a scope twice or after that is a no-op.
    /// </summary>
    ISolutionHistoryScope BeginScope(string description);

    /// <summary>Seals the open coalescing entry so the next edit becomes a distinct step.</summary>
    void CommitCoalescing();

    /// <summary>
    /// Reverts the latest step, or skips it with <see cref="StatusMessage"/> when its target is gone. A failing step is
    /// compensated; throws <see cref="AggregateException"/> after the model was restored (or the history was reset).
    /// </summary>
    /// <returns><see langword="true"/> when a step was reverted; <see langword="false"/> when nothing was left or the step was skipped.</returns>
    bool Undo();

    /// <summary>Reapplies the latest undone step; same failure contract as <see cref="Undo"/>.</summary>
    /// <returns><see langword="true"/> when a step was reapplied; <see langword="false"/> when nothing was left or the step was skipped.</returns>
    bool Redo();

    /// <summary>Clears all history state and releases stored references.</summary>
    void Clear();

    /// <summary>Publishes a user-facing status or warning as <see cref="StatusMessage"/> (for example a refused edit).</summary>
    /// <param name="message">Non-empty message; ignored when empty.</param>
    void ReportStatus(string message);

    /// <summary>Clears the current <see cref="StatusMessage"/>.</summary>
    void DismissStatusMessage();
}
