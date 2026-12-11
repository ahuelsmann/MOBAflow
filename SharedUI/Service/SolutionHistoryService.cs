// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.SharedUI.Service;

using CommunityToolkit.Mvvm.ComponentModel;

using Interface;

/// <summary>Bounded, zero-dependency in-house Undo/Redo history (<see cref="DefaultMaxCapacity"/> = 100 steps).</summary>
public sealed partial class SolutionHistoryService : ObservableObject, ISolutionHistoryService
{
    /// <summary>Default maximum number of undo steps retained per solution session.</summary>
    public const int DefaultMaxCapacity = 100;

    private readonly LinkedList<Entry> _undo = [];
    private readonly Stack<Entry> _redo = [];
    private readonly List<Scope> _scopes = [];
    private int _applyDepth;

    /// <summary>Initializes a new instance of the <see cref="SolutionHistoryService"/> class.</summary>
    /// <param name="maxCapacity">Maximum number of undo steps to retain.</param>
    public SolutionHistoryService(int maxCapacity = DefaultMaxCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxCapacity, 1);
        MaxCapacity = maxCapacity;
    }

    /// <inheritdoc />
    public event EventHandler? HistoryChanged;

    /// <inheritdoc />
    public event EventHandler? StepApplying;

    /// <inheritdoc />
    public event EventHandler<HistoryAppliedEventArgs>? StepApplied;

    /// <inheritdoc />
    public event EventHandler<System.IO.ErrorEventArgs>? SubscriberFailed;

    /// <summary>Raised when a user-triggered command runner finishes Undo or Redo cleanly (no skipped/failed step).</summary>
    internal event EventHandler<HistoryAppliedEventArgs>? CommandCompleted;

    /// <inheritdoc />
    public int MaxCapacity { get; }

    /// <inheritdoc />
    public bool CanUndo => _undo.Count > 0;

    /// <inheritdoc />
    public bool CanRedo => _redo.Count > 0;

    /// <inheritdoc />
    public int UndoCount => _undo.Count;

    /// <inheritdoc />
    public int RedoCount => _redo.Count;

    /// <inheritdoc />
    public string? UndoDescription => _undo.Last?.Value.Description;

    /// <inheritdoc />
    public string? RedoDescription => _redo.Count > 0 ? _redo.Peek().Description : null;

    /// <inheritdoc />
    public bool IsApplyingHistory => _applyDepth > 0;

    /// <inheritdoc />
    public string? StatusMessage { get; private set; }

    /// <inheritdoc />
    public HistoryRecordResult Record(
        string description, Action undo, Action redo, Func<bool>? canApply = null, string? coalesceKey = null, object? owner = null,
        Func<bool, string?>? blockedReason = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(undo);
        ArgumentNullException.ThrowIfNull(redo);
        if (IsApplyingHistory)
        {
            return HistoryRecordResult.Ignored;
        }

        SetStatus(null);
        var step = new Step(description, undo, redo, canApply, owner, blockedReason);
        if (_scopes.Count > 0)
        {
            _scopes[^1].Steps.Add(step);
            return HistoryRecordResult.DeferredToScope;
        }

        if (!string.IsNullOrEmpty(coalesceKey)
            && _undo.Last?.Value is { IsSealed: false, Steps.Count: 1 } top
            && string.Equals(top.CoalesceKey, coalesceKey, StringComparison.Ordinal))
        {
            ClearRedo();
            top.Description = description;
            top.Steps[0] = top.Steps[0] with { Description = description, Redo = redo, CanApply = canApply, Owner = owner, BlockedReason = blockedReason };
            NotifyChanged();
            return HistoryRecordResult.Coalesced;
        }

        CommitCoalescing();
        ClearRedo();
        PushUndo(new Entry(description, [step], coalesceKey));
        NotifyChanged();
        return HistoryRecordResult.Recorded;
    }

    /// <inheritdoc />
    public ISolutionHistoryScope BeginScope(string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        if (IsApplyingHistory)
        {
            return new Scope(this, description) { IsClosed = true };
        }

        CommitCoalescing();
        var scope = new Scope(this, description);
        _scopes.Add(scope);
        return scope;
    }

    /// <inheritdoc />
    public void CommitCoalescing() => _undo.Last?.Value.Seal();

    /// <inheritdoc />
    public bool Undo()
    {
        if (IsApplyingHistory || _undo.Last is not { Value: var entry })
        {
            return false;
        }

        _undo.RemoveLast();
        CommitCoalescing();
        return Apply(entry, isUndo: true);
    }

    /// <inheritdoc />
    public bool Redo() => !IsApplyingHistory && _redo.Count > 0 && Apply(_redo.Pop(), isUndo: false);

    /// <inheritdoc />
    public void Clear()
    {
        foreach (var scope in _scopes)
        {
            scope.IsClosed = true;
            scope.Steps.Clear();
        }

        _scopes.Clear();
        foreach (var entry in _undo)
        {
            entry.Release();
        }

        _undo.Clear();
        ClearRedo();
        SetStatus(null);
        NotifyChanged();
    }

    /// <inheritdoc />
    public void DismissStatusMessage()
    {
        if (StatusMessage is not null)
        {
            SetStatus(null);
            NotifyChanged();
        }
    }

    private static IReadOnlyList<object> OwnersOf(IEnumerable<Step> steps) => [.. steps.Select(static s => s.Owner).OfType<object>().Distinct()];

    private bool Apply(Entry entry, bool isUndo)
    {
        var (action, description, owners) = (isUndo ? "undo" : "redo", entry.Description, OwnersOf(entry.Steps));
        if (!entry.CanApply())
        {
            entry.Release();
            SetStatus($"Skipped {action} step '{description}' because its target no longer exists.");
            NotifyChanged();
            return false;
        }

        // A blocked step stays where it was, so the operator can retry once the reason is gone.
        if (entry.Steps.Select(step => step.BlockedReason?.Invoke(isUndo)).FirstOrDefault(static reason => !string.IsNullOrWhiteSpace(reason)) is { } blockedReason)
        {
            if (isUndo)
            {
                _undo.AddLast(entry);
            }
            else
            {
                _redo.Push(entry);
            }

            SetStatus(blockedReason);
            NotifyChanged();
            return false;
        }

        SetStatus(null);
        var (compensated, error) = Replay(entry.Steps, isUndo);
        if (error is null)
        {
            entry.Seal();
            if (isUndo)
            {
                _redo.Push(entry);
            }
            else
            {
                PushUndo(entry);
            }
        }
        else if (compensated)
        {
            // The model is back at its pre-step state, so both stacks stay consistent.
            if (isUndo)
            {
                _undo.AddLast(entry);
            }
            else
            {
                _redo.Push(entry);
            }

            SetStatus($"The {action} step '{description}' failed and was reverted.");
        }
        else
        {
            // The model is in an unknown state: no stored step can be trusted any more.
            entry.Release();
            Clear();
            SetStatus($"The {action} step '{description}' failed; the history was reset.");
        }

        try
        {
            NotifyChanged();
            StepApplied?.Invoke(this, new HistoryAppliedEventArgs(isUndo, description, owners));
        }
        catch (Exception ex) when (error is not null && ex is not OutOfMemoryException)
        {
            // Keep the original failure; a notification failure must not replace it.
        }

        if (error is not null)
        {
            throw error;
        }

        return true;
    }

    /// <summary>
    /// Replays all steps in order; on the first failure the already applied steps are compensated. A failing step is
    /// assumed to have made no change itself.
    /// </summary>
    private (bool Compensated, AggregateException? Error) Replay(List<Step> steps, bool isUndo)
    {
        Raise(() => StepApplying?.Invoke(this, EventArgs.Empty));
        var (n, applied, errors) = (steps.Count, 0, new List<Exception>());
        BeginApply();
        try
        {
            try
            {
                for (; applied < n; applied++)
                {
                    var step = steps[isUndo ? n - 1 - applied : applied];
                    (isUndo ? step.Undo : step.Redo)();
                }

                return (true, null);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                errors.Add(ex);
            }

            var compensated = true;
            for (var i = applied - 1; i >= 0; i--)
            {
                var step = steps[isUndo ? n - 1 - i : i];
                try
                {
                    (isUndo ? step.Redo : step.Undo)();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    errors.Add(ex);
                    compensated = false;
                }
            }

            return (compensated, new AggregateException(errors));
        }
        finally
        {
            EndApply();
        }
    }

    /// <summary>Undoes every step in reverse order even when some fail, then throws one <see cref="AggregateException"/>.</summary>
    private void RollbackSteps(string description, List<Step> steps)
    {
        if (steps.Count == 0)
        {
            return;
        }

        Raise(() => StepApplying?.Invoke(this, EventArgs.Empty));
        var errors = new List<Exception>();
        BeginApply();
        try
        {
            for (var i = steps.Count - 1; i >= 0; i--)
            {
                try
                {
                    if (steps[i].CanApply?.Invoke() ?? true)
                    {
                        steps[i].Undo();
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    errors.Add(ex);
                }
            }
        }
        finally
        {
            EndApply();
        }

        // The rolled-back state must be persisted and applied to the runtime like an undo.
        try
        {
            StepApplied?.Invoke(this, new HistoryAppliedEventArgs(true, description, OwnersOf(steps)));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            errors.Add(ex);
        }

        if (errors.Count > 0)
        {
            throw new AggregateException(errors);
        }
    }

    private void TryRollback(string description, List<Step> steps, bool rethrow = false)
    {
        try
        {
            RollbackSteps(description, steps);
        }
        catch (AggregateException ex) when (!rethrow)
        {
            SetStatus($"Rolling back '{description}' failed for {ex.InnerExceptions.Count} step(s).");
            NotifyChanged();
        }
        finally
        {
            steps.Clear();
        }
    }

    private void CloseScope(Scope scope, bool rollback, bool throwOnFailure)
    {
        var index = _scopes.IndexOf(scope);
        if (index < 0)
        {
            return;
        }

        // Scopes opened inside this one that were never disposed are aborted first (innermost first).
        for (var i = _scopes.Count - 1; i > index; i--)
        {
            var leaked = _scopes[i];
            _scopes.RemoveAt(i);
            leaked.IsClosed = true;
            TryRollback(leaked.Description, leaked.Steps);
        }

        _scopes.RemoveAt(index);
        if (rollback)
        {
            TryRollback(scope.Description, scope.Steps, throwOnFailure);
            return;
        }

        if (scope.Steps.Count == 0)
        {
            return;
        }

        if (index > 0)
        {
            _scopes[index - 1].Steps.AddRange(scope.Steps);
            return;
        }

        ClearRedo();
        PushUndo(new Entry(scope.Description, [.. scope.Steps], null));
        scope.Steps.Clear();
        NotifyChanged();
    }

    private void PushUndo(Entry entry)
    {
        _undo.AddLast(entry);
        while (_undo.Count > MaxCapacity)
        {
            _undo.First!.Value.Release();
            _undo.RemoveFirst();
        }
    }

    private void ClearRedo()
    {
        while (_redo.Count > 0)
        {
            _redo.Pop().Release();
        }
    }

    // The counter changes before any subscriber runs and subscriber failures never escape, so a throwing
    // PropertyChanged or StepApplying handler can neither leave IsApplyingHistory stuck nor lose the entry.
    private void BeginApply()
    {
        _applyDepth++;
        Raise(() => OnPropertyChanged(nameof(IsApplyingHistory)));
    }

    private void EndApply()
    {
        _applyDepth--;
        Raise(() => OnPropertyChanged(nameof(IsApplyingHistory)));
    }

    private void Raise(Action notify)
    {
        try
        {
            notify();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A faulty subscriber must not corrupt or mask the history operation; it is reported instead.
            ReportSubscriberFailure(ex);
        }
    }

    private void ReportSubscriberFailure(Exception failure)
    {
        try
        {
            SubscriberFailed?.Invoke(this, new System.IO.ErrorEventArgs(failure));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A failing failure handler has nowhere left to report to.
        }
    }

    internal void ReportCommandCompleted(bool isUndo, string description) =>
        Raise(() => CommandCompleted?.Invoke(this, new HistoryAppliedEventArgs(isUndo, description)));

    /// <inheritdoc />
    public void ReportStatus(string message)
    {
        if (!string.IsNullOrWhiteSpace(message))
        {
            SetStatus(message);
        }
    }

    internal void ReportFailureStatus(string message)
    {
        if (string.IsNullOrEmpty(StatusMessage))
        {
            SetStatus(message);
        }
    }

    private void SetStatus(string? message)
    {
        if (!string.Equals(StatusMessage, message, StringComparison.Ordinal))
        {
            StatusMessage = message;
            Raise(() => OnPropertyChanged(nameof(StatusMessage)));
        }
    }

    private void NotifyChanged()
    {
        foreach (var name in (string[])[nameof(CanUndo), nameof(CanRedo), nameof(UndoCount), nameof(RedoCount), nameof(UndoDescription), nameof(RedoDescription)])
        {
            Raise(() => OnPropertyChanged(name));
        }

        Raise(() => HistoryChanged?.Invoke(this, EventArgs.Empty));
    }

    private sealed record Step(string Description, Action Undo, Action Redo, Func<bool>? CanApply, object? Owner, Func<bool, string?>? BlockedReason = null);

    private sealed class Entry(string description, List<Step> steps, string? coalesceKey)
    {
        public string Description { get; set; } = description;
        public List<Step> Steps { get; } = steps;
        public string? CoalesceKey { get; private set; } = coalesceKey;
        public bool IsSealed { get; private set; } = coalesceKey is null;

        public void Seal()
        {
            IsSealed = true;
            CoalesceKey = null;
        }

        public bool CanApply() => Steps.Count > 0 && Steps.All(static s => s.CanApply?.Invoke() ?? true);

        public void Release()
        {
            Steps.Clear();
            Seal();
        }
    }

    private sealed class Scope(SolutionHistoryService owner, string description) : ISolutionHistoryScope
    {
        private bool _completed;

        public string Description { get; } = description;
        public List<Step> Steps { get; } = [];
        public bool IsClosed { get; set; }

        public void Complete() => _completed |= !IsClosed;

        public void Rollback()
        {
            if (!IsClosed)
            {
                IsClosed = true;
                owner.CloseScope(this, rollback: true, throwOnFailure: true);
            }
        }

        public void Dispose()
        {
            if (!IsClosed)
            {
                IsClosed = true;
                owner.CloseScope(this, rollback: !_completed, throwOnFailure: false);
            }
        }
    }
}
