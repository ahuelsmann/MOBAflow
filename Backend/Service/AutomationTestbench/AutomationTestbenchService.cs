// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service.AutomationTestbench;

using Common.Configuration;

using Domain;

/// <summary>
/// Terminal outcome category of one isolated automation testbench run.
/// </summary>
public enum AutomationRunStatus
{
    InvalidScenario,
    CompletedWithoutExpectations,
    Passed,
    Mismatch,
    ExecutionFailed,
    Cancelled,
    TestbenchError
}

/// <summary>
/// Input parameters specifying a single isolated scenario execution request.
/// </summary>
public sealed class AutomationRunRequest
{
    /// <summary>Gets the project definitions to capture safely at run start.</summary>
    public required Project Project { get; init; }

    /// <summary>Gets the scenario definition to execute.</summary>
    public required AutomationScenario Scenario { get; init; }

    /// <summary>Gets the explicit execution target; must be <see cref="AutomationExecutionTarget.IsolatedTestbench"/>.</summary>
    public object? ExecutionTarget { get; init; }

    /// <summary>Gets optional sibling scenarios for project-wide unique-name checks.</summary>
    public IReadOnlyCollection<AutomationScenario>? SiblingScenarios { get; init; }

    /// <summary>Gets optional settings overrides (such as counter timer-filter thresholds).</summary>
    public AppSettings? BaseSettings { get; init; }

    /// <summary>Gets an optional non-silent trace entry capacity limit.</summary>
    public int? MaxTraceEntries { get; init; }
}

/// <summary>
/// Safe terminal result, snapshots, and complete available trace of one isolated scenario execution.
/// </summary>
public sealed class AutomationRunResult
{
    /// <summary>Gets the opaque per-run identifier.</summary>
    public required Guid RunId { get; init; }

    /// <summary>Gets the terminal run outcome category.</summary>
    public required AutomationRunStatus Status { get; init; }

    /// <summary>Gets whether execution ran exclusively inside the isolated synthetic graph.</summary>
    public bool IsIsolated { get; } = true;

    /// <summary>Gets pre-run validation issues when <see cref="Status"/> is <see cref="AutomationRunStatus.InvalidScenario"/>.</summary>
    public IReadOnlyList<AutomationValidationIssue> ValidationIssues { get; init; } = [];

    /// <summary>Gets the complete safe trace captured up to completion, failure, or cancellation.</summary>
    public AutomationTrace Trace { get; init; } = AutomationTrace.Empty;

    /// <summary>Gets the boundary snapshot captured immediately after seeding and before any synthetic input.</summary>
    public AutomationInitialStateSnapshot InitialState { get; init; } = AutomationInitialStateSnapshot.Empty;

    /// <summary>Gets the boundary snapshot captured at run end.</summary>
    public AutomationInitialStateSnapshot FinalState { get; init; } = AutomationInitialStateSnapshot.Empty;

    /// <summary>Gets a safe non-sensitive failure code when <see cref="Status"/> is an error or cancellation.</summary>
    public string? ErrorCode { get; init; }

    /// <summary>Gets the failing workflow identifier when a workflow execution fault occurred.</summary>
    public Guid? FailedWorkflowId { get; init; }

    /// <summary>Gets the failing action identifier when a workflow execution fault occurred.</summary>
    public Guid? FailedActionId { get; init; }

    /// <summary>Gets the correlation identifier of the failing workflow invocation.</summary>
    public Guid? FailedCorrelationId { get; init; }
}

/// <summary>
/// Executes validated <see cref="AutomationScenario"/> definitions deterministically against an isolated runtime graph
/// without touching live command stations, connections, persistence stores, filesystems, processes, audio, or displays.
/// </summary>
/// <param name="validator">Explicit scenario validator.</param>
public sealed class AutomationTestbenchService(AutomationScenarioValidator validator)
{
    private readonly AutomationScenarioValidator _validator = validator ?? throw new ArgumentNullException(nameof(validator));

    /// <summary>Initializes a new <see cref="AutomationTestbenchService"/>.</summary>
    public AutomationTestbenchService()
        : this(new AutomationScenarioValidator())
    {
    }

    /// <summary>
    /// Validates the scenario and target, captures a scenario-free project copy, seeds private state,
    /// executes all scheduled inputs and resulting workflows on virtual time, and returns the terminal outcome.
    /// </summary>
    public async Task<AutomationRunResult> RunAsync(AutomationRunRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Project);
        ArgumentNullException.ThrowIfNull(request.Scenario);

        var runId = Guid.NewGuid();
        var validation = _validator.Validate(
            request.Project,
            request.Scenario,
            request.ExecutionTarget,
            request.SiblingScenarios);

        if (!validation.IsValid)
        {
            return new AutomationRunResult
            {
                RunId = runId,
                Status = AutomationRunStatus.InvalidScenario,
                ValidationIssues = validation.Issues,
                ErrorCode = "validation.invalid_scenario"
            };
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return new AutomationRunResult
            {
                RunId = runId,
                Status = AutomationRunStatus.Cancelled,
                ErrorCode = "execution.cancelled"
            };
        }

        var captured = AutomationProjectCapture.Capture(request.Project, request.Scenario, request.BaseSettings);
        var runtime = IsolatedAutomationRuntimeFactory.Create(
            runId,
            captured,
            request.Scenario,
            request.MaxTraceEntries ?? 1_000_000);
        try
        {
            var initialState = runtime.CaptureStateSnapshot();
            var inputs = request.Scenario.Inputs
                .OfType<FeedbackSyntheticInput>()
                .OrderBy(i => i.AtTicks)
                .ThenBy(i => i.Order)
                .ToArray();

            try
            {
                await PumpScenarioAsync(runtime, inputs, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await runtime.CancelAndDrainAsync().ConfigureAwait(false);
                return BuildResult(runId, AutomationRunStatus.Cancelled, initialState, runtime, "execution.cancelled");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                runtime.RecordTestbenchFault("testbench.execution_error");
                _ = ex;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                await runtime.CancelAndDrainAsync().ConfigureAwait(false);
                return BuildResult(runId, AutomationRunStatus.Cancelled, initialState, runtime, "execution.cancelled");
            }

            if (runtime.HasTestbenchFault)
            {
                await runtime.CancelAndDrainAsync().ConfigureAwait(false);
                return BuildResult(runId, AutomationRunStatus.TestbenchError, initialState, runtime);
            }

            if (runtime.HasExecutionFault)
            {
                await runtime.CancelAndDrainAsync().ConfigureAwait(false);
                return BuildResult(runId, AutomationRunStatus.ExecutionFailed, initialState, runtime);
            }

            var finalState = runtime.CaptureStateSnapshot();
            runtime.CompleteAndSeal();
            var trace = runtime.SnapshotTrace();

            return new AutomationRunResult
            {
                RunId = runId,
                Status = AutomationRunStatus.CompletedWithoutExpectations,
                InitialState = initialState,
                FinalState = finalState,
                Trace = trace
            };
        }
        finally
        {
            await runtime.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task PumpScenarioAsync(
        IsolatedAutomationRuntime runtime,
        FeedbackSyntheticInput[] inputs,
        CancellationToken cancellationToken)
    {
        var inputIndex = 0;
        await runtime.Scheduler.DrainCurrentInstantAsync().ConfigureAwait(false);

        while (!cancellationToken.IsCancellationRequested
               && !runtime.HasTestbenchFault
               && !runtime.HasExecutionFault
               && (inputIndex < inputs.Length || runtime.Scheduler.HasPendingWork))
        {
            long? nextInputTick = inputIndex < inputs.Length ? inputs[inputIndex].AtTicks : null;
            long? nextTimerTick = runtime.Scheduler.NextTimerDeadlineUtc is { } deadline
                ? deadline.UtcTicks - VirtualAutomationClock.EpochUtc.UtcTicks
                : null;

            long nextTick;
            if (nextInputTick is { } it && nextTimerTick is { } tt)
            {
                nextTick = Math.Min(it, tt);
            }
            else if (nextInputTick is { } onlyInput)
            {
                nextTick = onlyInput;
            }
            else if (nextTimerTick is { } onlyTimer)
            {
                nextTick = onlyTimer;
            }
            else
            {
                await runtime.Scheduler.DrainCurrentInstantAsync().ConfigureAwait(false);
                continue;
            }

            var targetUtc = VirtualAutomationClock.EpochUtc + TimeSpan.FromTicks(nextTick);
            runtime.Clock.AdvanceTo(targetUtc);
            await runtime.Scheduler.DrainCurrentInstantAsync().ConfigureAwait(false);

            while (inputIndex < inputs.Length
                   && inputs[inputIndex].AtTicks == nextTick
                   && !cancellationToken.IsCancellationRequested
                   && !runtime.HasTestbenchFault
                   && !runtime.HasExecutionFault)
            {
                runtime.DeliverInput(inputs[inputIndex]);
                inputIndex++;
                await runtime.Scheduler.DrainCurrentInstantAsync().ConfigureAwait(false);
            }

            await runtime.Scheduler.DrainCurrentInstantAsync().ConfigureAwait(false);
        }
    }

    private static AutomationRunResult BuildResult(
        Guid runId,
        AutomationRunStatus status,
        AutomationInitialStateSnapshot initialState,
        IsolatedAutomationRuntime runtime,
        string? explicitErrorCode = null)
    {
        var (faultCode, workflowId, actionId, correlationId) = runtime.GetFaultDetails();
        return new AutomationRunResult
        {
            RunId = runId,
            Status = status,
            InitialState = initialState,
            FinalState = runtime.CaptureStateSnapshot(),
            Trace = runtime.SnapshotTrace(),
            ErrorCode = explicitErrorCode ?? faultCode,
            FailedWorkflowId = workflowId,
            FailedActionId = actionId,
            FailedCorrelationId = correlationId
        };
    }
}
