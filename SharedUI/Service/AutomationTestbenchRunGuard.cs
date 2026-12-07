// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.SharedUI.Service;

using Backend.Service.AutomationTestbench;

using Interface;

/// <summary>
/// Default <see cref="IAutomationTestbenchRunGuard"/> backed directly by the private
/// <see cref="AutomationTestbenchService"/>.
/// </summary>
public sealed class AutomationTestbenchRunGuard(AutomationTestbenchService testbenchService) : IAutomationTestbenchRunGuard
{
    private readonly AutomationTestbenchService _testbenchService = testbenchService ?? throw new ArgumentNullException(nameof(testbenchService));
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
        cancellationToken.ThrowIfCancellationRequested();

        AutomationControlResult result;
        try
        {
            result = await _testbenchService.CancelIfActiveAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result = new AutomationControlResult
            {
                Accepted = false,
                State = _testbenchService.State,
                ControlErrorCode = "testbench.drain_failed",
                ControlErrorMessage = $"Isolated testbench drain failed: {ex.Message}"
            };
        }

        if (!result.Accepted || _testbenchService.HasRetainedDrainFailure)
        {
            var failure = result.Accepted
                ? new AutomationControlResult
                {
                    Accepted = false,
                    State = _testbenchService.State,
                    ControlErrorCode = "testbench.drain_failed",
                    ControlErrorMessage = "Previous isolated runtime drain failed; runtime ownership is retained."
                }
                : result;

            Volatile.Write(ref _lastDrainFailure, failure);
            DrainFailed?.Invoke(this, new AutomationTestbenchDrainFailedEventArgs(failure));
            return failure;
        }

        Volatile.Write(ref _lastDrainFailure, null);
        return result;
    }
}
