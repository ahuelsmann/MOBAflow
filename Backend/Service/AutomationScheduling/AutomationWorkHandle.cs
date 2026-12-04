// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service.AutomationScheduling;

/// <summary>Execution lifecycle state of an owned automation work item.</summary>
internal enum AutomationWorkState
{
    Ready,
    Running,
    WaitingTimer,
    WaitingChildren,
    Terminal,
}

/// <summary>
/// Tracks one registered unit of automation work owned by <see cref="Interface.IAutomationWorkScheduler"/>.
/// </summary>
internal abstract class AutomationWorkHandle
{
    protected AutomationWorkHandle(string stableWorkKey, Guid ownerId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stableWorkKey);
        StableWorkKey = stableWorkKey;
        OwnerId = ownerId;
        CancellationToken = cancellationToken;
    }

    /// <summary>Gets the deterministic key derived from logical scenario order.</summary>
    public string StableWorkKey { get; }

    /// <summary>Gets the owning journey, rule, or component identifier.</summary>
    public Guid OwnerId { get; }

    /// <summary>Gets the linked cancellation token for this work item.</summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>Gets the current lifecycle state.</summary>
    public AutomationWorkState State { get; internal set; } = AutomationWorkState.Ready;

    /// <summary>Gets the virtual or scheduled timer deadline while waiting on a delay.</summary>
    public DateTimeOffset? TimerDeadlineUtc { get; internal set; }

    /// <summary>Gets the captured fault if execution failed.</summary>
    public Exception? Fault { get; internal set; }

    /// <summary>Gets whether the handle reached terminal cancellation.</summary>
    public bool IsCancelled { get; internal set; }

    /// <summary>Gets whether the handle has reached <see cref="AutomationWorkState.Terminal"/>.</summary>
    public bool IsCompleted => State == AutomationWorkState.Terminal;

    /// <summary>Gets a task completing when this handle reaches <see cref="AutomationWorkState.Terminal"/>.</summary>
    public abstract Task Completion { get; }
}

/// <summary>
/// Strongly-typed <see cref="AutomationWorkHandle"/> producing <typeparamref name="TResult"/>.
/// </summary>
internal abstract class AutomationWorkHandle<TResult>(string stableWorkKey, Guid ownerId, CancellationToken cancellationToken)
    : AutomationWorkHandle(stableWorkKey, ownerId, cancellationToken)
{
    /// <summary>Gets the typed completion task for external callers.</summary>
    public abstract Task<TResult> ResultTask { get; }

    /// <summary>Gets the completed result once <see cref="AutomationWorkHandle.IsCompleted"/> is <c>true</c>.</summary>
    public abstract TResult GetResultValue();
}
