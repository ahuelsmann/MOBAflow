// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.SharedUI.Service;

using CommunityToolkit.Mvvm.ComponentModel;

using System.Runtime.ExceptionServices;

using Interface;

/// <summary>Bounded, zero-dependency in-house Undo/Redo history (<see cref="DefaultMaxCapacity"/> = 100 steps).</summary>
public sealed partial class SolutionHistoryService : ObservableObject, ISolutionHistoryService
{
    /// <summary>Default maximum number of undo steps retained per solution session.</summary>
    public const int DefaultMaxCapacity = 100;

    private readonly LinkedList<Entry> _undo = [];
    private readonly Stack<Entry> _redo = [];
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
        string description, Action undo, Action redo, Func<bool>? canApply = null, string? coalesceKey = null, object? owner = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(undo);
        ArgumentNullException.ThrowIfNull(redo);
        if (IsApplyingHistory)
        {
            return HistoryRecordResult.Ignored;
        }

        SetStatus(null);
        var step = new Step(description, undo, redo, canApply, owner);
        if (!string.IsNullOrEmpty(coalesceKey)
            && _undo.Last?.Value is { IsSealed: false, Steps.Count: 1 } top
            && string.Equals(top.CoalesceKey, coalesceKey, StringComparison.Ordinal))
        {
            ClearRedo();
            top.Description = description;
            top.Steps[0] = top.Steps[0] with { Description = description, Redo = redo, CanApply = canApply, Owner = owner };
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

    private bool Apply(Entry entry, bool isUndo)
    {
        var (action, description) = (isUndo ? "undo" : "redo", entry.Description);
        if (!entry.CanApply())
        {
            entry.Release();
            SetStatus($"Skipped {action} step '{description}' because its target no longer exists.");
            NotifyChanged();
            return false;
        }

        SetStatus(null);
        StepApplying?.Invoke(this, EventArgs.Empty);
        Exception? failure = null;
        _applyDepth++;
        OnPropertyChanged(nameof(IsApplyingHistory));
        try
        {
            Replay(entry.Steps, isUndo);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            failure = ex;
        }
        finally
        {
            _applyDepth--;
            OnPropertyChanged(nameof(IsApplyingHistory));
        }

        // A failed step keeps its place, so both stacks stay aligned with the model.
        if (failure is null)
        {
            entry.Seal();
        }

        if (isUndo == (failure is null))
        {
            _redo.Push(entry);
        }
        else if (isUndo)
        {
            _undo.AddLast(entry);
        }
        else
        {
            PushUndo(entry);
        }

        if (failure is not null)
        {
            SetStatus($"The {action} step '{description}' failed.");
        }

        try
        {
            NotifyChanged();
            StepApplied?.Invoke(this, new HistoryAppliedEventArgs(isUndo, description, OwnersOf(entry.Steps)));
        }
        catch (Exception ex) when (failure is not null && ex is not OutOfMemoryException)
        {
            // A notification failure must not replace the original failure.
        }

        if (failure is not null)
        {
            ExceptionDispatchInfo.Throw(failure);
        }

        return true;
    }

    private static void Replay(List<Step> steps, bool isUndo)
    {
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[isUndo ? steps.Count - 1 - i : i];
            (isUndo ? step.Undo : step.Redo)();
        }
    }

    private static IReadOnlyList<object> OwnersOf(IEnumerable<Step> steps) =>
        [.. steps.Select(static s => s.Owner).OfType<object>().Distinct()];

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

    private void SetStatus(string? message)
    {
        if (!string.Equals(StatusMessage, message, StringComparison.Ordinal))
        {
            StatusMessage = message;
            OnPropertyChanged(nameof(StatusMessage));
        }
    }

    private void NotifyChanged()
    {
        OnPropertyChanged(string.Empty);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed record Step(string Description, Action Undo, Action Redo, Func<bool>? CanApply, object? Owner);

    private sealed class Entry(string description, List<Step> steps, string? coalesceKey = null)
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
}
