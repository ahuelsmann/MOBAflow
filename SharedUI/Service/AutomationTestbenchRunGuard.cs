// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.SharedUI.Service;

using Backend.Service.AutomationTestbench;

using Interface;

/// <summary>
/// Default <see cref="IAutomationTestbenchRunGuard"/> backed directly by the private
/// <see cref="AutomationTestbenchService"/>.
/// </summary>
public sealed class AutomationTestbenchRunGuard(
    AutomationTestbenchService testbenchService,
    IUiDispatcher? uiDispatcher = null) : IAutomationTestbenchRunGuard
{
    private readonly AutomationTestbenchService _testbenchService = testbenchService ?? throw new ArgumentNullException(nameof(testbenchService));
    private readonly IUiDispatcher? _uiDispatcher = uiDispatcher;
    private AutomationControlResult? _lastDrainFailure;

    /// <inheritdoc />
    public bool RequiresDrainBeforeTransition =>
        _testbenchService.HasRetainedDrainFailure
        || _testbenchService.State is AutomationRunnerState.Validating
            or AutomationRunnerState.Running
            or AutomationRunnerState.Paused
            or AutomationRunnerState.Cancelling;

    /// <inheritdoc />
    public AutomationControlResult? LastDrainFailure => Volatile.Read(ref _lastDrainFailure);

    /// <inheritdoc />
    public event EventHandler<AutomationTestbenchDrainFailedEventArgs>? DrainFailed;

    /// <inheritdoc />
    public async Task<AutomationControlResult> EnsureDrainedAsync(CancellationToken cancellationToken = default)
    {
        using var transition = await BeginTransitionAsync(cancellationToken).ConfigureAwait(false);
        return transition.ControlResult;
    }

    /// <inheritdoc />
    public async Task<AutomationTransitionDrainResult> BeginTransitionAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        AutomationTransitionDrainResult drainOutcome;
        try
        {
            drainOutcome = await _testbenchService.BeginTransitionDrainAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var failureResult = new AutomationControlResult
            {
                Accepted = false,
                State = _testbenchService.State,
                ControlErrorCode = "testbench.drain_failed",
                ControlErrorMessage = $"Isolated testbench drain failed: {ex.Message}"
            };
            PublishDrainFailure(failureResult);
            return new AutomationTransitionDrainResult(failureResult);
        }

        if (!drainOutcome.ControlResult.Accepted || _testbenchService.HasRetainedDrainFailure)
        {
            var failure = drainOutcome.ControlResult.Accepted
                ? new AutomationControlResult
                {
                    Accepted = false,
                    State = _testbenchService.State,
                    ControlErrorCode = "testbench.drain_failed",
                    ControlErrorMessage = "Previous isolated runtime drain failed; runtime ownership is retained."
                }
                : drainOutcome.ControlResult;

            drainOutcome.Dispose();
            PublishDrainFailure(failure);
            return new AutomationTransitionDrainResult(failure);
        }

        Volatile.Write(ref _lastDrainFailure, null);
        return drainOutcome;
    }

    private void PublishDrainFailure(AutomationControlResult failure)
    {
        Volatile.Write(ref _lastDrainFailure, failure);
        var handler = DrainFailed;
        if (handler is null)
        {
            return;
        }

        var args = new AutomationTestbenchDrainFailedEventArgs(failure);
        if (_uiDispatcher is not null)
        {
            _uiDispatcher.InvokeOnUi(() => handler.Invoke(this, args));
        }
        else
        {
            handler.Invoke(this, args);
        }
    }
}
