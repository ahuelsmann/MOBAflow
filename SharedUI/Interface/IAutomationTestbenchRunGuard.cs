// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.SharedUI.Interface;

using Backend.Service.AutomationTestbench;

/// <summary>
/// Event payload raised when draining the isolated automation testbench fails before a context transition.
/// </summary>
public sealed class AutomationTestbenchDrainFailedEventArgs(AutomationControlResult failure) : EventArgs
{
    /// <summary>Gets the failure control result that preserved the previous context.</summary>
    public AutomationControlResult Failure { get; } = failure ?? throw new ArgumentNullException(nameof(failure));
}

/// <summary>
/// Narrow guard that cancels and awaits complete drainage of any active isolated
/// automation testbench run before a context transition mutates navigation, project,
/// solution, or shutdown state.
/// </summary>
public interface IAutomationTestbenchRunGuard
{
    /// <summary>
    /// Gets whether an isolated testbench run is currently active or a previous drain failure
    /// retains runtime ownership, so synchronous project mutations cannot bypass drainage.
    /// </summary>
    bool RequiresDrainBeforeTransition { get; }

    /// <summary>
    /// Gets the latest recoverable error from a failed drain attempt, or <c>null</c> when clear.
    /// </summary>
    AutomationControlResult? LastDrainFailure { get; }

    /// <summary>
    /// Raised when a transition drain fails and runtime ownership is retained.
    /// </summary>
    event EventHandler<AutomationTestbenchDrainFailedEventArgs>? DrainFailed;

    /// <summary>
    /// Cancels any active isolated testbench run and awaits complete owned drainage.
    /// Returns <see cref="AutomationControlResult.Accepted"/>=<c>true</c> when idle, already terminal,
    /// or cleanly drained; returns <c>false</c> when drainage fails and ownership is retained.
    /// </summary>
    Task<AutomationControlResult> EnsureDrainedAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Cancels and awaits complete drainage of any active isolated run while holding a transition reservation
    /// until the returned <see cref="AutomationTransitionDrainResult"/> is disposed after committing the transition.
    /// </summary>
    Task<AutomationTransitionDrainResult> BeginTransitionAsync(CancellationToken cancellationToken = default);
}
