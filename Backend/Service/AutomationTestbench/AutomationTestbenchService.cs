// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service.AutomationTestbench;

using Common.Configuration;

using Domain;

/// <summary>
/// Execution lifecycle state of the stateful <see cref="AutomationTestbenchService"/> runner.
/// </summary>
public enum AutomationRunnerState
{
    Idle,
    Validating,
    Running,
    Paused,
    Cancelling,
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
/// Outcome of one control operation against <see cref="AutomationTestbenchService"/>.
/// Invalid controls return <see cref="Accepted"/> as <c>false</c> with a safe recoverable error code
/// and leave the current runner state unchanged.
/// </summary>
public sealed class AutomationControlResult
{
    /// <summary>Gets whether the requested control transition was accepted.</summary>
    public required bool Accepted { get; init; }

    /// <summary>Gets the runner state observed after the control operation.</summary>
    public required AutomationRunnerState State { get; init; }

    /// <summary>Gets a safe recoverable error code when <see cref="Accepted"/> is <c>false</c>.</summary>
    public string? ControlErrorCode { get; init; }

    /// <summary>Gets a safe operator-facing message when <see cref="Accepted"/> is <c>false</c>.</summary>
    public string? ControlErrorMessage { get; init; }

    /// <summary>Gets the terminal run result when execution has reached a terminal state.</summary>
    public AutomationRunResult? RunResult { get; init; }
}

/// <summary>
/// Outcome of draining and reserving the isolated testbench across a guarded context transition.
/// Disposing the result releases the transition reservation and allows new isolated runs again.
/// </summary>
public sealed class AutomationTransitionDrainResult(AutomationControlResult controlResult) : IDisposable
{
    private AutomationTestbenchService? _owner;
    private int _disposed;

    internal AutomationTransitionDrainResult(AutomationControlResult controlResult, AutomationTestbenchService? owner)
        : this(controlResult)
    {
        _owner = owner;
    }

    /// <summary>Gets the underlying drain control outcome.</summary>
    public AutomationControlResult ControlResult { get; } = controlResult ?? throw new ArgumentNullException(nameof(controlResult));

    /// <summary>Releases any active transition reservation so new isolated runs may start.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            Interlocked.Exchange(ref _owner, null)?.ReleaseTransitionReservation();
        }
    }
}

/// <summary>
/// Event payload raised when <see cref="AutomationTestbenchService.State"/> transitions.
/// </summary>
public sealed class AutomationRunnerStateChangedEventArgs : EventArgs
{
    /// <summary>Gets the state before the transition.</summary>
    public required AutomationRunnerState PreviousState { get; init; }

    /// <summary>Gets the state after the transition.</summary>
    public required AutomationRunnerState CurrentState { get; init; }

    /// <summary>Gets the associated run identifier, if a run is active or just completed.</summary>
    public Guid? RunId { get; init; }

    /// <summary>Gets the current virtual clock ticks relative to the virtual epoch.</summary>
    public long VirtualTicks { get; init; }

    /// <summary>Gets the terminal result when <see cref="CurrentState"/> is terminal.</summary>
    public AutomationRunResult? Result { get; init; }
}

/// <summary>
/// Executes validated <see cref="AutomationScenario"/> definitions deterministically against an isolated runtime graph
/// without touching live command stations, connections, persistence stores, filesystems, processes, audio, or displays.
/// Supports both stateless one-shot execution (<see cref="RunAsync"/>) and stateful Play, Pause, Single-Step,
/// Cancel, Restart, and playback speed controls.
/// </summary>
public sealed class AutomationTestbenchService
{
    private readonly Lock _sync = new();
    private readonly AutomationScenarioValidator _validator;
    private readonly AutomationPlaybackPacer _pacer;
    private AutomationRunnerState _state = AutomationRunnerState.Idle;
    private AutomationRunResult? _currentResult;
    private ActiveRunSession? _activeSession;
    private IsolatedAutomationRuntime? _retainedUndrainedRuntime;
    private int _activeTransitionCount;

    /// <summary>Initializes a new <see cref="AutomationTestbenchService"/>.</summary>
    public AutomationTestbenchService()
        : this(new AutomationScenarioValidator(), new AutomationPlaybackPacer())
    {
    }

    /// <summary>Initializes a new <see cref="AutomationTestbenchService"/> with an explicit validator.</summary>
    /// <param name="validator">Explicit scenario validator.</param>
    public AutomationTestbenchService(AutomationScenarioValidator validator)
        : this(validator, new AutomationPlaybackPacer())
    {
    }

    internal AutomationTestbenchService(AutomationScenarioValidator validator, AutomationPlaybackPacer pacer)
    {
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _pacer = pacer ?? throw new ArgumentNullException(nameof(pacer));
    }

    /// <summary>
    /// Raised synchronously whenever <see cref="State"/> transitions.
    /// Subscribers may inspect state or invoke runner control methods reentrantly; the runner publishes
    /// state transitions in strict causal order and resolves/unblocks gates safely even if a handler throws.
    /// </summary>
    public event EventHandler<AutomationRunnerStateChangedEventArgs>? StateChanged;

    /// <summary>Gets the current runner lifecycle state.</summary>
    public AutomationRunnerState State
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    /// <summary>Gets the most recent terminal run result, or <c>null</c> before completion.</summary>
    public AutomationRunResult? CurrentResult
    {
        get
        {
            lock (_sync)
            {
                return _currentResult;
            }
        }
    }

    /// <summary>Gets the active playback speed multiplier used for wall-time pacing.</summary>
    public double CurrentPlaybackSpeed => _pacer.Speed;

    /// <summary>Gets the current virtual clock ticks relative to the virtual epoch.</summary>
    public long CurrentVirtualTicks
    {
        get
        {
            lock (_sync)
            {
                return _activeSession?.Runtime?.Clock.GetTimestamp()
                    ?? _retainedUndrainedRuntime?.Clock.GetTimestamp()
                    ?? (_currentResult?.Trace.Entries is { Count: > 0 } entries ? entries[^1].VirtualTicks : 0L);
            }
        }
    }

    /// <summary>Gets whether a prior drain failure retained ownership of an undrained runtime and blocks replacement.</summary>
    public bool HasRetainedDrainFailure
    {
        get
        {
            lock (_sync)
            {
                return _retainedUndrainedRuntime is not null;
            }
        }
    }

    internal Action<IsolatedAutomationRuntime>? RuntimeCreatedHook { get; set; }

    internal Func<Guid, AutomationCapturedProject, AutomationScenario, int, IsolatedAutomationRuntime>? RuntimeFactoryHook { get; set; }

    /// <summary>
    /// Returns a safe snapshot of the trace recorded so far for the active run,
    /// or the most recent terminal trace when idle/terminal.
    /// </summary>
    public AutomationTrace SnapshotCurrentTrace()
    {
        lock (_sync)
        {
            if (_activeSession?.Runtime is { } activeRuntime)
            {
                return activeRuntime.SnapshotTrace();
            }

            if (_retainedUndrainedRuntime is { } retainedRuntime)
            {
                return retainedRuntime.SnapshotTrace();
            }

            return _currentResult?.Trace ?? AutomationTrace.Empty;
        }
    }

    /// <summary>
    /// Returns a safe snapshot of current isolated counters and journeys for the active run,
    /// or the most recent terminal final state when idle/terminal.
    /// </summary>
    public AutomationInitialStateSnapshot SnapshotCurrentState()
    {
        lock (_sync)
        {
            if (_activeSession?.Runtime is { } activeRuntime)
            {
                return activeRuntime.CaptureStateSnapshot();
            }

            if (_retainedUndrainedRuntime is { } retainedRuntime)
            {
                return retainedRuntime.CaptureStateSnapshot();
            }

            return _currentResult?.FinalState ?? AutomationInitialStateSnapshot.Empty;
        }
    }

    /// <summary>
    /// Validates the scenario and target, captures a scenario-free project copy, seeds private state,
    /// executes all scheduled inputs and resulting workflows on virtual time without wall-time pacing,
    /// and returns the terminal outcome.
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
            var inputs = OrderInputs(request.Scenario);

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
            await runtime.DisposeAsync().ConfigureAwait(false);

            if (runtime.HasDrainFailure || runtime.HasTestbenchFault || trace.HasCaptureFailure)
            {
                return BuildResult(
                    runId,
                    AutomationRunStatus.TestbenchError,
                    initialState,
                    runtime,
                    trace.CaptureFailureCode ?? (runtime.HasDrainFailure ? "testbench.drain_failed" : null));
            }

            var comparison = AutomationScenarioComparer.Compare(request.Scenario, trace, initialState, finalState);
            var terminalStatus = !comparison.HasExpectations
                ? AutomationRunStatus.CompletedWithoutExpectations
                : comparison.AllPassed
                    ? AutomationRunStatus.Passed
                    : AutomationRunStatus.Mismatch;

            return new AutomationRunResult
            {
                RunId = runId,
                Status = terminalStatus,
                InitialState = initialState,
                FinalState = finalState,
                Trace = trace,
                ComparisonOutcomes = comparison.Outcomes,
                FirstMismatch = comparison.FirstMismatch
            };
        }
        finally
        {
            await runtime.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Starts a new isolated scenario run from <see cref="AutomationRunnerState.Idle"/> or a terminal state,
    /// or resumes execution when currently <see cref="AutomationRunnerState.Paused"/> for the same scenario.
    /// Completes when the current execution epoch reaches <see cref="AutomationRunnerState.Paused"/> or a terminal state.
    /// Signalling <paramref name="cancellationToken"/> cancels only the run session started or resumed by this call
    /// and never affects a later replacement run. Synchronous <see cref="StateChanged"/> handlers may invoke controls reentrantly.
    /// </summary>
    public Task<AutomationControlResult> PlayAsync(AutomationRunRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Project);
        ArgumentNullException.ThrowIfNull(request.Scenario);

        TaskCompletionSource<AutomationControlResult>? resumeEpochWaiter = null;
        TaskCompletionSource<bool>? resumeGate = null;
        AutomationRunnerState previousState = AutomationRunnerState.Idle;
        Guid? runId = null;
        long virtualTicks = 0;

        lock (_sync)
        {
            if (_retainedUndrainedRuntime is not null)
            {
                return Task.FromResult(BuildDrainBlockedResult());
            }

            if (_activeTransitionCount > 0)
            {
                return Task.FromResult(RejectTransitionInProgress());
            }

            if (_state == AutomationRunnerState.Paused && _activeSession is { } pausedSession)
            {
                if (pausedSession.ScenarioId != request.Scenario.Id)
                {
                    return Task.FromResult(RejectInvalidControl("control.active_run_paused", "Another scenario is currently paused; cancel or restart first."));
                }

                previousState = _state;
                pausedSession.PauseRequested = false;
                pausedSession.StepOnceRequested = false;
                resumeEpochWaiter = pausedSession.SetEpochWaiter();
                resumeGate = pausedSession.ResumeGate;
                pausedSession.ResumeGate = null;
                _state = AutomationRunnerState.Running;
                runId = pausedSession.RunId;
                virtualTicks = pausedSession.Runtime?.Clock.GetTimestamp() ?? 0L;
            }
            else if (!IsIdleOrTerminal(_state))
            {
                return Task.FromResult(RejectInvalidControl("control.invalid_transition", $"Cannot start playback while runner state is '{_state}'."));
            }
        }

        if (resumeEpochWaiter is not null)
        {
            return ResumePausedSessionAsync(previousState, runId!.Value, virtualTicks, resumeEpochWaiter, resumeGate, cancellationToken);
        }

        return StartNewRunAsync(request, singleStepInitial: false, cancellationToken);
    }

    /// <summary>
    /// Resumes an already <see cref="AutomationRunnerState.Paused"/> run without revalidating or restarting.
    /// Completes when the resumed epoch reaches <see cref="AutomationRunnerState.Paused"/> again or reaches a terminal state.
    /// Signalling <paramref name="cancellationToken"/> cancels only this resumed run session.
    /// Synchronous <see cref="StateChanged"/> handlers may invoke controls reentrantly.
    /// </summary>
    public Task<AutomationControlResult> PlayAsync(CancellationToken cancellationToken = default)
    {
        TaskCompletionSource<AutomationControlResult> epochWaiter;
        TaskCompletionSource<bool>? resumeGate;
        AutomationRunnerState previousState;
        Guid runId;
        long virtualTicks;

        lock (_sync)
        {
            if (_retainedUndrainedRuntime is not null)
            {
                return Task.FromResult(BuildDrainBlockedResult());
            }

            if (_activeTransitionCount > 0)
            {
                return Task.FromResult(RejectTransitionInProgress());
            }

            if (_state != AutomationRunnerState.Paused || _activeSession is not { } session)
            {
                return Task.FromResult(RejectInvalidControl("control.invalid_transition", $"Cannot resume playback while runner state is '{_state}'."));
            }

            previousState = _state;
            session.PauseRequested = false;
            session.StepOnceRequested = false;
            epochWaiter = session.SetEpochWaiter();
            resumeGate = session.ResumeGate;
            session.ResumeGate = null;
            _state = AutomationRunnerState.Running;
            runId = session.RunId;
            virtualTicks = session.Runtime?.Clock.GetTimestamp() ?? 0L;
        }

        return ResumePausedSessionAsync(previousState, runId, virtualTicks, epochWaiter, resumeGate, cancellationToken);
    }

    /// <summary>
    /// Requests the active <see cref="AutomationRunnerState.Running"/> execution to finish any already-committed instant,
    /// interrupt any pending playback wait, and enter <see cref="AutomationRunnerState.Paused"/>.
    /// Rejects atomically once non-cancelled finalization has begun.
    /// </summary>
    public Task<AutomationControlResult> PauseAsync()
    {
        TaskCompletionSource<AutomationControlResult> pauseWaiter;
        CancellationTokenSource? waitInterruptCts;

        lock (_sync)
        {
            if (_retainedUndrainedRuntime is not null)
            {
                return Task.FromResult(BuildDrainBlockedResult());
            }

            if (_state != AutomationRunnerState.Running
                || _activeSession is not { } session
                || session.IsFinalizingNonCancelledOutcome)
            {
                return Task.FromResult(RejectInvalidControl("control.invalid_transition", $"Cannot pause while runner state is '{_state}'."));
            }

            session.PauseRequested = true;
            pauseWaiter = session.GetOrCreatePauseWaiter();
            waitInterruptCts = session.StepWaitInterruptCts;
        }

        CancelTokenSafely(waitInterruptCts);
        return pauseWaiter.Task;
    }

    /// <summary>
    /// Initializes a new run if <see cref="AutomationRunnerState.Idle"/> or terminal and executes exactly the next
    /// virtual instant, returning to <see cref="AutomationRunnerState.Paused"/> (or terminal when no work remains).
    /// When already <see cref="AutomationRunnerState.Paused"/>, advances exactly one virtual instant.
    /// Signalling <paramref name="cancellationToken"/> cancels only the active run session owned by this call.
    /// </summary>
    public Task<AutomationControlResult> SingleStepAsync(AutomationRunRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Project);
        ArgumentNullException.ThrowIfNull(request.Scenario);

        TaskCompletionSource<AutomationControlResult>? resumeEpochWaiter = null;
        TaskCompletionSource<bool>? resumeGate = null;
        AutomationRunnerState previousState = AutomationRunnerState.Idle;
        Guid? runId = null;
        long virtualTicks = 0;

        lock (_sync)
        {
            if (_retainedUndrainedRuntime is not null)
            {
                return Task.FromResult(BuildDrainBlockedResult());
            }

            if (_activeTransitionCount > 0)
            {
                return Task.FromResult(RejectTransitionInProgress());
            }

            if (_state == AutomationRunnerState.Paused && _activeSession is { } pausedSession)
            {
                if (pausedSession.ScenarioId != request.Scenario.Id)
                {
                    return Task.FromResult(RejectInvalidControl("control.active_run_paused", "Another scenario is currently paused; cancel or restart first."));
                }

                previousState = _state;
                pausedSession.PauseRequested = false;
                pausedSession.StepOnceRequested = true;
                resumeEpochWaiter = pausedSession.SetEpochWaiter();
                resumeGate = pausedSession.ResumeGate;
                pausedSession.ResumeGate = null;
                _state = AutomationRunnerState.Running;
                runId = pausedSession.RunId;
                virtualTicks = pausedSession.Runtime?.Clock.GetTimestamp() ?? 0L;
            }
            else if (!IsIdleOrTerminal(_state))
            {
                return Task.FromResult(RejectInvalidControl("control.invalid_transition", $"Cannot single-step while runner state is '{_state}'."));
            }
        }

        if (resumeEpochWaiter is not null)
        {
            return ResumePausedSessionAsync(previousState, runId!.Value, virtualTicks, resumeEpochWaiter, resumeGate, cancellationToken);
        }

        return StartNewRunAsync(request, singleStepInitial: true, cancellationToken);
    }

    /// <summary>
    /// Advances an already <see cref="AutomationRunnerState.Paused"/> run by exactly one virtual instant,
    /// returning to <see cref="AutomationRunnerState.Paused"/> or terminal if no further inputs or timers remain.
    /// Signalling <paramref name="cancellationToken"/> cancels only this active run session.
    /// </summary>
    public Task<AutomationControlResult> SingleStepAsync(CancellationToken cancellationToken = default)
    {
        TaskCompletionSource<AutomationControlResult> epochWaiter;
        TaskCompletionSource<bool>? resumeGate;
        AutomationRunnerState previousState;
        Guid runId;
        long virtualTicks;

        lock (_sync)
        {
            if (_retainedUndrainedRuntime is not null)
            {
                return Task.FromResult(BuildDrainBlockedResult());
            }

            if (_activeTransitionCount > 0)
            {
                return Task.FromResult(RejectTransitionInProgress());
            }

            if (_state != AutomationRunnerState.Paused || _activeSession is not { } session)
            {
                return Task.FromResult(RejectInvalidControl("control.invalid_transition", $"Cannot single-step while runner state is '{_state}'."));
            }

            previousState = _state;
            session.PauseRequested = false;
            session.StepOnceRequested = true;
            epochWaiter = session.SetEpochWaiter();
            resumeGate = session.ResumeGate;
            session.ResumeGate = null;
            _state = AutomationRunnerState.Running;
            runId = session.RunId;
            virtualTicks = session.Runtime?.Clock.GetTimestamp() ?? 0L;
        }

        return ResumePausedSessionAsync(previousState, runId, virtualTicks, epochWaiter, resumeGate, cancellationToken);
    }

    /// <summary>
    /// Atomically stops input admission, interrupts playback waits, cancels pending owned work, and joins complete cleanup
    /// before reporting cancellation completion. Repeated calls while cancelling join the same drain operation.
    /// If non-cancelled completion has already crossed the atomic finalization cutoff, rejects with
    /// <see cref="AutomationControlResult.Accepted"/>=<c>false</c>.
    /// </summary>
    public Task<AutomationControlResult> CancelAsync()
    {
        return CancelSessionCoreAsync(expectedRunId: null);
    }

    private Task<AutomationControlResult> CancelSessionCoreAsync(Guid? expectedRunId)
    {
        ActiveRunSession? session;
        AutomationRunnerState previousState;
        Task<AutomationControlResult> drainTask;
        CancellationTokenSource? runCancelCts;
        CancellationTokenSource? waitInterruptCts;
        TaskCompletionSource<bool>? resumeGate;
        long virtualTicks;
        bool alreadyCancelling;

        lock (_sync)
        {
            if (_retainedUndrainedRuntime is not null)
            {
                return Task.FromResult(BuildDrainBlockedResult());
            }

            if (_state is not (AutomationRunnerState.Validating or AutomationRunnerState.Running or AutomationRunnerState.Paused or AutomationRunnerState.Cancelling)
                || _activeSession is null
                || (expectedRunId.HasValue && _activeSession.RunId != expectedRunId.Value)
                || _activeSession.IsFinalizingNonCancelledOutcome)
            {
                return Task.FromResult(RejectInvalidControl("control.invalid_transition", $"Cannot cancel while runner state is '{_state}'."));
            }

            session = _activeSession;
            previousState = _state;
            alreadyCancelling = _state == AutomationRunnerState.Cancelling;
            session.CancelRequested = true;
            session.PauseRequested = false;
            session.StepOnceRequested = false;
            drainTask = session.GetOrCreateDrainWaiter().Task;

            if (!alreadyCancelling)
            {
                _state = AutomationRunnerState.Cancelling;
            }

            runCancelCts = session.RunCancelCts;
            waitInterruptCts = session.StepWaitInterruptCts;
            resumeGate = session.ResumeGate;
            session.ResumeGate = null;
            session.Runtime?.CloseInputAdmission();
            virtualTicks = session.Runtime?.Clock.GetTimestamp() ?? 0L;
        }

        if (!alreadyCancelling)
        {
            try
            {
                RaiseStateChanged(previousState, AutomationRunnerState.Cancelling, session.RunId, virtualTicks, null);
            }
            finally
            {
                CancelTokenSafely(waitInterruptCts);
                CancelTokenSafely(runCancelCts);
                resumeGate?.TrySetResult(false);
            }
        }

        return drainTask;
    }

    /// <summary>
    /// Completely disposes and drains any active run first, blocks if drain fails,
    /// then revalidates current project/scenario definitions and starts a fresh isolated run.
    /// </summary>
    public async Task<AutomationControlResult> RestartAsync(AutomationRunRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Project);
        ArgumentNullException.ThrowIfNull(request.Scenario);

        var needsCancel = false;
        Task? finalizingLoopTask = null;
        lock (_sync)
        {
            if (_retainedUndrainedRuntime is not null)
            {
                return BuildDrainBlockedResult();
            }

            if (_activeTransitionCount > 0)
            {
                return RejectTransitionInProgress();
            }

            if (_state is AutomationRunnerState.Validating or AutomationRunnerState.Running or AutomationRunnerState.Paused or AutomationRunnerState.Cancelling)
            {
                if (_activeSession is { IsFinalizingNonCancelledOutcome: true } active)
                {
                    finalizingLoopTask = active.LoopTask;
                }
                else
                {
                    needsCancel = true;
                }
            }
        }

        if (finalizingLoopTask is not null)
        {
            await finalizingLoopTask.ConfigureAwait(false);
            if (HasRetainedDrainFailure)
            {
                return BuildDrainBlockedResult();
            }
        }
        else if (needsCancel)
        {
            var cancelOutcome = await CancelAsync().ConfigureAwait(false);
            if (HasRetainedDrainFailure || (!cancelOutcome.Accepted && cancelOutcome.State == AutomationRunnerState.TestbenchError))
            {
                return cancelOutcome.State == AutomationRunnerState.TestbenchError
                    ? cancelOutcome
                    : BuildDrainBlockedResult();
            }

            if (!cancelOutcome.Accepted)
            {
                Task? trailingLoopTask;
                lock (_sync)
                {
                    trailingLoopTask = _activeSession?.LoopTask;
                }

                if (trailingLoopTask is not null)
                {
                    await trailingLoopTask.ConfigureAwait(false);
                }

                if (HasRetainedDrainFailure)
                {
                    return BuildDrainBlockedResult();
                }
            }
        }

        return await PlayAsync(request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Updates the finite positive wall-time playback speed multiplier without changing virtual timestamps,
    /// input ordering, or deterministic execution outcomes.
    /// </summary>
    public AutomationControlResult SetPlaybackSpeed(double playbackSpeed)
    {
        if (!AutomationPlaybackPacer.IsValidSpeed(playbackSpeed))
        {
            return RejectInvalidControl(
                "control.invalid_speed",
                "Playback speed must be finite and greater than zero.");
        }

        _pacer.SetSpeed(playbackSpeed);
        return new AutomationControlResult
        {
            Accepted = true,
            State = State,
            RunResult = CurrentResult
        };
    }

    /// <summary>
    /// Reserves a guarded context transition, cancels and drains any active isolated run, and holds
    /// new run admission until the returned reservation is disposed (releasing immediately on failure).
    /// </summary>
    public async Task<AutomationTransitionDrainResult> BeginTransitionDrainAsync()
    {
        lock (_sync)
        {
            _activeTransitionCount++;
        }

        AutomationControlResult result;
        try
        {
            result = await CancelIfActiveAsync().ConfigureAwait(false);
        }
        catch
        {
            ReleaseTransitionReservation();
            throw;
        }

        if (!result.Accepted || HasRetainedDrainFailure)
        {
            ReleaseTransitionReservation();
            var failure = result.Accepted ? BuildDrainBlockedResult() : result;
            return new AutomationTransitionDrainResult(failure);
        }

        return CreateTransitionDrainSuccess(result);
    }

    /// <summary>
    /// Cancels and drains any active run if one is currently running, paused, or validating, or awaits completion
    /// if the active run has already crossed the non-cancelled finalization cutoff.
    /// Intended for transition/departure guards; returns <see cref="AutomationControlResult.Accepted"/>=<c>true</c>
    /// when already idle or cleanly terminal.
    /// </summary>
    public async Task<AutomationControlResult> CancelIfActiveAsync()
    {
        AutomationRunnerState currentState;
        AutomationRunResult? currentResult;
        Task? finalizingLoopTask = null;
        lock (_sync)
        {
            if (_retainedUndrainedRuntime is not null)
            {
                return BuildDrainBlockedResult();
            }

            if (_activeSession is { IsFinalizingNonCancelledOutcome: true } active)
            {
                finalizingLoopTask = active.LoopTask;
            }

            currentState = _state;
            currentResult = _currentResult;
        }

        if (finalizingLoopTask is not null)
        {
            await finalizingLoopTask.ConfigureAwait(false);
            return BuildSettledActiveGuardResult();
        }

        if (currentState is AutomationRunnerState.Validating or AutomationRunnerState.Running or AutomationRunnerState.Paused or AutomationRunnerState.Cancelling)
        {
            var outcome = await CancelAsync().ConfigureAwait(false);
            if (!outcome.Accepted)
            {
                Task? trailingLoopTask;
                lock (_sync)
                {
                    trailingLoopTask = _activeSession?.LoopTask;
                }

                if (trailingLoopTask is not null)
                {
                    await trailingLoopTask.ConfigureAwait(false);
                    return BuildSettledActiveGuardResult();
                }
            }

            return outcome;
        }

        return new AutomationControlResult
        {
            Accepted = true,
            State = currentState,
            RunResult = currentResult
        };
    }

    private AutomationControlResult BuildSettledActiveGuardResult()
    {
        lock (_sync)
        {
            return _retainedUndrainedRuntime is not null
                ? BuildDrainBlockedResult()
                : new AutomationControlResult
                {
                    Accepted = true,
                    State = _state,
                    RunResult = _currentResult
                };
        }
    }

    private Task<AutomationControlResult> ResumePausedSessionAsync(
        AutomationRunnerState previousState,
        Guid runId,
        long virtualTicks,
        TaskCompletionSource<AutomationControlResult> epochWaiter,
        TaskCompletionSource<bool>? resumeGate,
        CancellationToken cancellationToken)
    {
        try
        {
            RaiseStateChanged(previousState, AutomationRunnerState.Running, runId, virtualTicks, null);
        }
        finally
        {
            resumeGate?.TrySetResult(true);
        }

        return AwaitWithCancellationAsync(epochWaiter.Task, runId, cancellationToken);
    }

    private async Task<AutomationControlResult> StartNewRunAsync(
        AutomationRunRequest request,
        bool singleStepInitial,
        CancellationToken cancellationToken)
    {
        var runId = Guid.NewGuid();
        var session = new ActiveRunSession(runId, request.Scenario.Id)
        {
            StepOnceRequested = singleStepInitial
        };
        var epochWaiter = session.SetEpochWaiter();

        AutomationRunnerState previousState;
        lock (_sync)
        {
            if (_retainedUndrainedRuntime is not null)
            {
                session.ReleaseCancellationSources();
                return BuildDrainBlockedResult();
            }

            if (_activeTransitionCount > 0)
            {
                session.ReleaseCancellationSources();
                return RejectTransitionInProgress();
            }

            if (!IsIdleOrTerminal(_state))
            {
                session.ReleaseCancellationSources();
                return RejectInvalidControl("control.invalid_transition", $"Cannot start playback while runner state is '{_state}'.");
            }

            previousState = _state;
            _state = AutomationRunnerState.Validating;
            _activeSession = session;
        }

        try
        {
            RaiseStateChanged(previousState, AutomationRunnerState.Validating, runId, 0L, null);

            var validation = _validator.Validate(
                request.Project,
                request.Scenario,
                request.ExecutionTarget,
                request.SiblingScenarios);

            if (!validation.IsValid)
            {
                var cancelledDuringValidation = false;
                lock (_sync)
                {
                    if (session.CancelRequested || cancellationToken.IsCancellationRequested)
                    {
                        cancelledDuringValidation = true;
                    }
                    else
                    {
                        _activeSession = null;
                        _state = AutomationRunnerState.InvalidScenario;
                    }
                }

                if (cancelledDuringValidation)
                {
                    return CompleteCancelledWithoutRuntime(session, runId, epochWaiter);
                }

                var invalidResult = new AutomationRunResult
                {
                    RunId = runId,
                    Status = AutomationRunStatus.InvalidScenario,
                    ValidationIssues = validation.Issues,
                    ErrorCode = "validation.invalid_scenario"
                };
                lock (_sync)
                {
                    _currentResult = invalidResult;
                }

                var controlResult = new AutomationControlResult
                {
                    Accepted = true,
                    State = AutomationRunnerState.InvalidScenario,
                    RunResult = invalidResult
                };
                try
                {
                    RaiseStateChanged(AutomationRunnerState.Validating, AutomationRunnerState.InvalidScenario, runId, 0L, invalidResult);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _ = ex;
                }
                finally
                {
                    session.ResolveAllWaiters(controlResult);
                    session.ReleaseCancellationSources();
                }

                return controlResult;
            }

            if (session.CancelRequested || cancellationToken.IsCancellationRequested)
            {
                return CompleteCancelledWithoutRuntime(session, runId, epochWaiter);
            }

            var captured = AutomationProjectCapture.Capture(request.Project, request.Scenario, request.BaseSettings);
            _pacer.SetSpeed(request.Scenario.PlaybackSpeed);
            var inputs = OrderInputs(request.Scenario);

            session.LoopTask = RunSessionLoopAsync(session, runId, captured, request.Scenario, request.MaxTraceEntries ?? 1_000_000, inputs, cancellationToken);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _ = ex;
            return PublishSessionStartupFault(session, "testbench.initialization_error");
        }

        return await AwaitWithCancellationAsync(epochWaiter.Task, runId, cancellationToken).ConfigureAwait(false);
    }

    private AutomationControlResult PublishSessionStartupFault(ActiveRunSession session, string errorCode)
    {
        var errorResult = new AutomationRunResult
        {
            RunId = session.RunId,
            Status = AutomationRunStatus.TestbenchError,
            ErrorCode = errorCode
        };

        AutomationRunnerState priorState;
        bool ownedSession;
        lock (_sync)
        {
            priorState = _state;
            ownedSession = ReferenceEquals(_activeSession, session);
            if (ownedSession)
            {
                _activeSession = null;
                _currentResult = errorResult;
                _state = AutomationRunnerState.TestbenchError;
            }
        }

        var controlResult = new AutomationControlResult
        {
            Accepted = false,
            State = AutomationRunnerState.TestbenchError,
            ControlErrorCode = errorCode,
            ControlErrorMessage = "Isolated scenario startup failed.",
            RunResult = errorResult
        };

        try
        {
            if (ownedSession)
            {
                RaiseStateChanged(priorState, AutomationRunnerState.TestbenchError, session.RunId, 0L, errorResult);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _ = ex;
        }
        finally
        {
            session.ResolveAllWaiters(controlResult);
            session.ReleaseCancellationSources();
        }

        return controlResult;
    }

    private AutomationControlResult CompleteCancelledWithoutRuntime(
        ActiveRunSession session,
        Guid runId,
        TaskCompletionSource<AutomationControlResult> epochWaiter)
    {
        var cancelledResult = new AutomationRunResult
        {
            RunId = runId,
            Status = AutomationRunStatus.Cancelled,
            ErrorCode = "execution.cancelled"
        };
        AutomationRunnerState priorState;
        lock (_sync)
        {
            priorState = _state;
            _activeSession = null;
            _currentResult = cancelledResult;
            _state = AutomationRunnerState.Cancelled;
        }

        var outcome = new AutomationControlResult
        {
            Accepted = true,
            State = AutomationRunnerState.Cancelled,
            RunResult = cancelledResult
        };
        _ = epochWaiter;
        try
        {
            RaiseStateChanged(priorState, AutomationRunnerState.Cancelled, runId, 0L, cancelledResult);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _ = ex;
        }
        finally
        {
            session.ResolveAllWaiters(outcome);
            session.ReleaseCancellationSources();
        }

        return outcome;
    }

    private async Task RunSessionLoopAsync(
        ActiveRunSession session,
        Guid runId,
        AutomationCapturedProject captured,
        AutomationScenario scenario,
        int maxTraceEntries,
        FeedbackSyntheticInput[] inputs,
        CancellationToken callerCancellationToken)
    {
        IsolatedAutomationRuntime runtime;
        try
        {
            runtime = (RuntimeFactoryHook ?? IsolatedAutomationRuntimeFactory.Create).Invoke(
                runId,
                captured,
                scenario,
                maxTraceEntries);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _ = ex;
            PublishSessionStartupFault(session, "testbench.initialization_error");
            return;
        }

        try
        {
            var initialState = AutomationInitialStateSnapshot.Empty;
            var inputIndex = 0;
            try
            {
                RuntimeCreatedHook?.Invoke(runtime);
                initialState = runtime.CaptureStateSnapshot();

                bool cancelledBeforeRunning;
                AutomationRunnerState stateBeforeRun;
                lock (_sync)
                {
                    session.Runtime = runtime;
                    session.InitialState = initialState;
                    stateBeforeRun = _state;
                    cancelledBeforeRunning = session.CancelRequested || callerCancellationToken.IsCancellationRequested;
                    if (!cancelledBeforeRunning)
                    {
                        _state = AutomationRunnerState.Running;
                    }
                    else if (_state != AutomationRunnerState.Cancelling)
                    {
                        session.CancelRequested = true;
                        _state = AutomationRunnerState.Cancelling;
                    }
                }

                if (!cancelledBeforeRunning)
                {
                    RaiseStateChanged(stateBeforeRun, AutomationRunnerState.Running, runId, 0L, null);
                }
                else if (stateBeforeRun != AutomationRunnerState.Cancelling)
                {
                    RaiseStateChanged(stateBeforeRun, AutomationRunnerState.Cancelling, runId, 0L, null);
                }

                if (!session.CancelRequested)
                {
                    await runtime.Scheduler.DrainCurrentInstantAsync().ConfigureAwait(false);
                }

                while (true)
                {
                    long? nextTick;
                    lock (_sync)
                    {
                        if (session.CancelRequested || runtime.HasTestbenchFault || runtime.HasExecutionFault)
                        {
                            break;
                        }

                        if (session.PauseRequested)
                        {
                            // Fall through to pause handling below without advancing virtual time.
                            nextTick = null;
                        }
                        else if (inputIndex >= inputs.Length && !runtime.Scheduler.HasPendingWork)
                        {
                            break;
                        }
                        else
                        {
                            long? nextInputTick = inputIndex < inputs.Length ? inputs[inputIndex].AtTicks : null;
                            nextTick = runtime.Scheduler.GetNextInstantTicks(nextInputTick);
                        }
                    }

                    if (session.PauseRequested)
                    {
                        var resumed = await EnterPausedAndWaitAsync(session, runtime).ConfigureAwait(false);
                        if (!resumed)
                        {
                            break;
                        }

                        continue;
                    }

                    if (nextTick is null)
                    {
                        await runtime.Scheduler.DrainCurrentInstantAsync().ConfigureAwait(false);
                        continue;
                    }

                    if (!session.StepOnceRequested)
                    {
                        var currentTicks = runtime.Clock.GetTimestamp();
                        if (nextTick.Value > currentTicks)
                        {
                            var virtualDelta = TimeSpan.FromTicks(nextTick.Value - currentTicks);
                            using var linkedWaitCts = CancellationTokenSource.CreateLinkedTokenSource(session.RunCancelCts.Token);
                            lock (_sync)
                            {
                                session.StepWaitInterruptCts = linkedWaitCts;
                            }

                            try
                            {
                                bool shouldWait;
                                lock (_sync)
                                {
                                    shouldWait = !session.PauseRequested && !session.CancelRequested;
                                }

                                if (shouldWait)
                                {
                                    await _pacer.WaitForVirtualDeltaAsync(virtualDelta, linkedWaitCts.Token).ConfigureAwait(false);
                                }
                            }
                            catch (OperationCanceledException) when (session.PauseRequested || session.CancelRequested)
                            {
                                // Interrupted by Pause or Cancel before advancing virtual time.
                            }
                            finally
                            {
                                lock (_sync)
                                {
                                    if (ReferenceEquals(session.StepWaitInterruptCts, linkedWaitCts))
                                    {
                                        session.StepWaitInterruptCts = null;
                                    }
                                }
                            }
                        }
                    }

                    // Atomically check control flags before committing the virtual instant.
                    bool pauseBeforeCommit;
                    bool cancelBeforeCommit;
                    lock (_sync)
                    {
                        cancelBeforeCommit = session.CancelRequested || runtime.HasTestbenchFault || runtime.HasExecutionFault;
                        pauseBeforeCommit = !cancelBeforeCommit && session.PauseRequested;
                        if (!cancelBeforeCommit && !pauseBeforeCommit)
                        {
                            session.IsExecutingInstant = true;
                        }
                    }

                    if (cancelBeforeCommit)
                    {
                        break;
                    }

                    if (pauseBeforeCommit)
                    {
                        var resumed = await EnterPausedAndWaitAsync(session, runtime).ConfigureAwait(false);
                        if (!resumed)
                        {
                            break;
                        }

                        continue;
                    }

                    try
                    {
                        await runtime.Scheduler.ProcessInstantAsync(
                            nextTick.Value,
                            () => ShouldContinueInstant(session, runtime),
                            tick =>
                            {
                                if (!ShouldContinueInstant(session, runtime))
                                {
                                    return false;
                                }

                                if (inputIndex < inputs.Length && inputs[inputIndex].AtTicks == tick)
                                {
                                    runtime.DeliverInput(inputs[inputIndex]);
                                    inputIndex++;
                                    return true;
                                }

                                return false;
                            }).ConfigureAwait(false);
                    }
                    finally
                    {
                        lock (_sync)
                        {
                            session.IsExecutingInstant = false;
                        }
                    }

                    bool hasRemaining;
                    bool shouldPauseAfterInstant;
                    bool abortAfterInstant;
                    lock (_sync)
                    {
                        abortAfterInstant = session.CancelRequested || runtime.HasTestbenchFault || runtime.HasExecutionFault;
                        hasRemaining = inputIndex < inputs.Length || runtime.Scheduler.HasPendingWork;
                        shouldPauseAfterInstant = !abortAfterInstant && hasRemaining && (session.StepOnceRequested || session.PauseRequested);
                    }

                    if (abortAfterInstant)
                    {
                        break;
                    }

                    if (shouldPauseAfterInstant)
                    {
                        var resumed = await EnterPausedAndWaitAsync(session, runtime).ConfigureAwait(false);
                        if (!resumed)
                        {
                            break;
                        }
                    }
                    else if (!hasRemaining)
                    {
                        break;
                    }
                }
            }
            catch (OperationCanceledException) when (session.CancelRequested)
            {
                // Cancelled cleanly; drain and seal below.
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                runtime.RecordTestbenchFault("testbench.execution_error");
                _ = ex;
            }

            // Atomically lock down cancellation acceptance before transitioning into non-cancelled finalization/disposal.
            bool finalizeAsCancelled;
            bool finalizeAsTestbenchFault;
            bool finalizeAsExecutionFault;
            lock (_sync)
            {
                finalizeAsCancelled = session.CancelRequested;
                finalizeAsTestbenchFault = !finalizeAsCancelled && runtime.HasTestbenchFault;
                finalizeAsExecutionFault = !finalizeAsCancelled && !finalizeAsTestbenchFault && runtime.HasExecutionFault;
                if (!finalizeAsCancelled)
                {
                    session.IsFinalizingNonCancelledOutcome = true;
                }
            }

            AutomationRunStatus terminalStatus;
            string? explicitErrorCode = null;
            AutomationComparisonResult? comparison = null;
            AutomationInitialStateSnapshot? completedFinalState = null;
            try
            {
                if (finalizeAsCancelled)
                {
                    await runtime.CancelAndDrainAsync().ConfigureAwait(false);
                    if (runtime.HasDrainFailure)
                    {
                        terminalStatus = AutomationRunStatus.TestbenchError;
                    }
                    else
                    {
                        terminalStatus = AutomationRunStatus.Cancelled;
                        explicitErrorCode = "execution.cancelled";
                    }
                }
                else if (finalizeAsTestbenchFault)
                {
                    await runtime.CancelAndDrainAsync().ConfigureAwait(false);
                    terminalStatus = AutomationRunStatus.TestbenchError;
                }
                else if (finalizeAsExecutionFault)
                {
                    await runtime.CancelAndDrainAsync().ConfigureAwait(false);
                    terminalStatus = runtime.HasDrainFailure
                        ? AutomationRunStatus.TestbenchError
                        : AutomationRunStatus.ExecutionFailed;
                }
                else
                {
                    completedFinalState = runtime.CaptureStateSnapshot();
                    runtime.CompleteAndSeal();
                    var completedTrace = runtime.SnapshotTrace();
                    if (runtime.HasTestbenchFault || completedTrace.HasCaptureFailure)
                    {
                        terminalStatus = AutomationRunStatus.TestbenchError;
                        explicitErrorCode = completedTrace.CaptureFailureCode;
                    }
                    else
                    {
                        comparison = AutomationScenarioComparer.Compare(
                            scenario,
                            completedTrace,
                            initialState,
                            completedFinalState);
                        terminalStatus = !comparison.HasExpectations
                            ? AutomationRunStatus.CompletedWithoutExpectations
                            : comparison.AllPassed
                                ? AutomationRunStatus.Passed
                                : AutomationRunStatus.Mismatch;
                    }
                }

                if (!runtime.HasDrainFailure)
                {
                    await runtime.DisposeAsync().ConfigureAwait(false);
                    if (runtime.HasDrainFailure)
                    {
                        terminalStatus = AutomationRunStatus.TestbenchError;
                        explicitErrorCode = "testbench.drain_failed";
                        comparison = null;
                    }
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                runtime.RecordTestbenchFault("testbench.drain_failed");
                terminalStatus = AutomationRunStatus.TestbenchError;
                explicitErrorCode = "testbench.drain_failed";
                comparison = null;
                _ = ex;
            }

            var terminalResult = BuildResult(
                session.RunId,
                terminalStatus,
                initialState,
                runtime,
                explicitErrorCode,
                completedFinalState,
                comparison);

            var terminalRunnerState = MapTerminalState(terminalStatus);
            AutomationRunnerState previousState;
            var drainFailed = runtime.HasDrainFailure;
            var finalTicks = runtime.Clock.GetTimestamp();

            lock (_sync)
            {
                previousState = _state;
                _activeSession = null;
                if (drainFailed)
                {
                    _retainedUndrainedRuntime = runtime;
                }

                _currentResult = terminalResult;
                _state = terminalRunnerState;
            }

            var controlResult = drainFailed
                ? new AutomationControlResult
                {
                    Accepted = false,
                    State = terminalRunnerState,
                    ControlErrorCode = "testbench.drain_failed",
                    ControlErrorMessage = "Isolated runtime drain failed; runtime ownership retained.",
                    RunResult = terminalResult
                }
                : new AutomationControlResult
                {
                    Accepted = true,
                    State = terminalRunnerState,
                    RunResult = terminalResult
                };
            try
            {
                RaiseStateChanged(previousState, terminalRunnerState, session.RunId, finalTicks, terminalResult);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _ = ex;
            }
            finally
            {
                session.ResolveAllWaiters(controlResult);
            }
        }
        finally
        {
            await runtime.DisposeAsync().ConfigureAwait(false);
            AutomationRunnerState? fallbackPrevState = null;
            AutomationRunResult? fallbackResult = null;
            lock (_sync)
            {
                if (ReferenceEquals(_activeSession, session))
                {
                    fallbackPrevState = _state;
                    _activeSession = null;
                    if (runtime.HasDrainFailure)
                    {
                        _retainedUndrainedRuntime = runtime;
                    }

                    fallbackResult = BuildResult(
                        session.RunId,
                        AutomationRunStatus.TestbenchError,
                        session.InitialState,
                        runtime,
                        runtime.HasDrainFailure ? "testbench.drain_failed" : "testbench.execution_error");
                    _currentResult = fallbackResult;
                    _state = AutomationRunnerState.TestbenchError;
                }
            }

            if (fallbackPrevState is { } prev && fallbackResult is not null)
            {
                var fallbackControlResult = new AutomationControlResult
                {
                    Accepted = false,
                    State = AutomationRunnerState.TestbenchError,
                    ControlErrorCode = fallbackResult.ErrorCode,
                    ControlErrorMessage = "Isolated run failed during cleanup.",
                    RunResult = fallbackResult
                };
                try
                {
                    RaiseStateChanged(prev, AutomationRunnerState.TestbenchError, session.RunId, runtime.Clock.GetTimestamp(), fallbackResult);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _ = ex;
                }
                finally
                {
                    session.ResolveAllWaiters(fallbackControlResult);
                }
            }

            session.ReleaseCancellationSources();
        }
    }

    private bool ShouldContinueInstant(ActiveRunSession session, IsolatedAutomationRuntime runtime)
    {
        lock (_sync)
        {
            return !session.CancelRequested && !runtime.HasTestbenchFault && !runtime.HasExecutionFault;
        }
    }

    private async Task<bool> EnterPausedAndWaitAsync(ActiveRunSession session, IsolatedAutomationRuntime runtime)
    {
        TaskCompletionSource<bool> resumeGate;
        AutomationRunnerState previousState;
        long currentTicks;
        TaskCompletionSource<AutomationControlResult>? detachedEpochWaiter;
        TaskCompletionSource<AutomationControlResult>? detachedPauseWaiter;

        lock (_sync)
        {
            if (session.CancelRequested)
            {
                return false;
            }

            session.PauseRequested = false;
            session.StepOnceRequested = false;
            resumeGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            session.ResumeGate = resumeGate;
            previousState = _state;
            _state = AutomationRunnerState.Paused;
            currentTicks = runtime.Clock.GetTimestamp();
            (detachedEpochWaiter, detachedPauseWaiter) = session.DetachStepAndPauseWaiters();
        }

        var pausedControlResult = new AutomationControlResult
        {
            Accepted = true,
            State = AutomationRunnerState.Paused
        };

        // Publish Paused to subscribers BEFORE resolving waiters so async continuations cannot resume
        // and notify Running out of order; finally still resolves waiters if a subscriber throws.
        try
        {
            RaiseStateChanged(previousState, AutomationRunnerState.Paused, session.RunId, currentTicks, null);
        }
        finally
        {
            detachedEpochWaiter?.TrySetResult(pausedControlResult);
            detachedPauseWaiter?.TrySetResult(pausedControlResult);
        }

        var shouldContinue = await resumeGate.Task.ConfigureAwait(false);
        lock (_sync)
        {
            return shouldContinue && !session.CancelRequested;
        }
    }

    private async Task<AutomationControlResult> AwaitWithCancellationAsync(
        Task<AutomationControlResult> epochTask,
        Guid runId,
        CancellationToken cancellationToken)
    {
        if (!cancellationToken.CanBeCanceled)
        {
            return await epochTask.ConfigureAwait(false);
        }

        using var registration = cancellationToken.Register(state =>
        {
            var (service, targetRunId) = ((AutomationTestbenchService Service, Guid RunId))state!;
            _ = service.CancelSessionCoreAsync(targetRunId);
        }, (this, runId));

        return await epochTask.ConfigureAwait(false);
    }

    private AutomationControlResult RejectInvalidControl(string errorCode, string message)
    {
        return new AutomationControlResult
        {
            Accepted = false,
            State = State,
            ControlErrorCode = errorCode,
            ControlErrorMessage = message,
            RunResult = CurrentResult
        };
    }

    private AutomationControlResult BuildDrainBlockedResult()
    {
        return new AutomationControlResult
        {
            Accepted = false,
            State = AutomationRunnerState.TestbenchError,
            ControlErrorCode = "testbench.drain_failed",
            ControlErrorMessage = "Previous isolated runtime drain failed; runtime ownership is retained and replacement is blocked.",
            RunResult = CurrentResult
        };
    }

    private void RaiseStateChanged(
        AutomationRunnerState previousState,
        AutomationRunnerState currentState,
        Guid? runId,
        long virtualTicks,
        AutomationRunResult? result)
    {
        StateChanged?.Invoke(this, new AutomationRunnerStateChangedEventArgs
        {
            PreviousState = previousState,
            CurrentState = currentState,
            RunId = runId,
            VirtualTicks = virtualTicks,
            Result = result
        });
    }

    private static bool IsIdleOrTerminal(AutomationRunnerState state) =>
        state is AutomationRunnerState.Idle
            or AutomationRunnerState.InvalidScenario
            or AutomationRunnerState.CompletedWithoutExpectations
            or AutomationRunnerState.Passed
            or AutomationRunnerState.Mismatch
            or AutomationRunnerState.ExecutionFailed
            or AutomationRunnerState.Cancelled
            or AutomationRunnerState.TestbenchError;

    private static AutomationRunnerState MapTerminalState(AutomationRunStatus status) => status switch
    {
        AutomationRunStatus.InvalidScenario => AutomationRunnerState.InvalidScenario,
        AutomationRunStatus.CompletedWithoutExpectations => AutomationRunnerState.CompletedWithoutExpectations,
        AutomationRunStatus.Passed => AutomationRunnerState.Passed,
        AutomationRunStatus.Mismatch => AutomationRunnerState.Mismatch,
        AutomationRunStatus.ExecutionFailed => AutomationRunnerState.ExecutionFailed,
        AutomationRunStatus.Cancelled => AutomationRunnerState.Cancelled,
        AutomationRunStatus.TestbenchError => AutomationRunnerState.TestbenchError,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
    };

    private static FeedbackSyntheticInput[] OrderInputs(AutomationScenario scenario) =>
        scenario.Inputs
            .OfType<FeedbackSyntheticInput>()
            .OrderBy(i => i.AtTicks)
            .ThenBy(i => i.Order)
            .ToArray();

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
            var nextTick = runtime.Scheduler.GetNextInstantTicks(nextInputTick);
            if (nextTick is null)
            {
                await runtime.Scheduler.DrainCurrentInstantAsync().ConfigureAwait(false);
                continue;
            }

            await runtime.Scheduler.ProcessInstantAsync(
                nextTick.Value,
                () => !cancellationToken.IsCancellationRequested && !runtime.HasTestbenchFault && !runtime.HasExecutionFault,
                tick =>
                {
                    if (inputIndex < inputs.Length && inputs[inputIndex].AtTicks == tick)
                    {
                        runtime.DeliverInput(inputs[inputIndex]);
                        inputIndex++;
                        return true;
                    }

                    return false;
                }).ConfigureAwait(false);
        }
    }

    private static AutomationRunResult BuildResult(
        Guid runId,
        AutomationRunStatus status,
        AutomationInitialStateSnapshot initialState,
        IsolatedAutomationRuntime runtime,
        string? explicitErrorCode = null,
        AutomationInitialStateSnapshot? finalState = null,
        AutomationComparisonResult? comparison = null)
    {
        var (faultCode, workflowId, actionId, correlationId) = runtime.GetFaultDetails();
        return new AutomationRunResult
        {
            RunId = runId,
            Status = status,
            InitialState = initialState,
            FinalState = finalState ?? runtime.CaptureStateSnapshot(),
            Trace = runtime.SnapshotTrace(),
            ComparisonOutcomes = comparison?.Outcomes ?? [],
            FirstMismatch = comparison?.FirstMismatch,
            ErrorCode = explicitErrorCode ?? faultCode,
            FailedWorkflowId = workflowId,
            FailedActionId = actionId,
            FailedCorrelationId = correlationId
        };
    }

    private static void CancelTokenSafely(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Run already completed or disposed.
        }
    }

    private sealed class ActiveRunSession(Guid runId, Guid scenarioId)
    {
        public Guid RunId { get; } = runId;
        public Guid ScenarioId { get; } = scenarioId;
        public CancellationTokenSource RunCancelCts { get; } = new();
        public CancellationTokenSource? StepWaitInterruptCts { get; set; }
        public IsolatedAutomationRuntime? Runtime { get; set; }
        public AutomationInitialStateSnapshot InitialState { get; set; } = AutomationInitialStateSnapshot.Empty;
        public Task? LoopTask { get; set; }
        public TaskCompletionSource<bool>? ResumeGate { get; set; }
        public TaskCompletionSource<AutomationControlResult>? EpochWaiter { get; set; }
        public TaskCompletionSource<AutomationControlResult>? PauseWaiter { get; set; }
        public TaskCompletionSource<AutomationControlResult>? DrainWaiter { get; set; }
        public bool PauseRequested { get; set; }
        public bool StepOnceRequested { get; set; }
        public bool CancelRequested { get; set; }
        public bool IsExecutingInstant { get; set; }
        public bool IsFinalizingNonCancelledOutcome { get; set; }

        public TaskCompletionSource<AutomationControlResult> SetEpochWaiter()
        {
            var waiter = new TaskCompletionSource<AutomationControlResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            EpochWaiter = waiter;
            return waiter;
        }

        public TaskCompletionSource<AutomationControlResult> GetOrCreatePauseWaiter()
        {
            return PauseWaiter ??= new TaskCompletionSource<AutomationControlResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public TaskCompletionSource<AutomationControlResult> GetOrCreateDrainWaiter()
        {
            return DrainWaiter ??= new TaskCompletionSource<AutomationControlResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public (TaskCompletionSource<AutomationControlResult>? Epoch, TaskCompletionSource<AutomationControlResult>? Pause) DetachStepAndPauseWaiters()
        {
            var epoch = EpochWaiter;
            EpochWaiter = null;
            var pause = PauseWaiter;
            PauseWaiter = null;
            return (epoch, pause);
        }

        public void ResolveAllWaiters(AutomationControlResult result)
        {
            EpochWaiter?.TrySetResult(result);
            EpochWaiter = null;
            PauseWaiter?.TrySetResult(result);
            PauseWaiter = null;
            DrainWaiter?.TrySetResult(result);
            DrainWaiter = null;
        }

        public void ReleaseCancellationSources()
        {
            RunCancelCts.Dispose();
        }
    }

    private AutomationTransitionDrainResult CreateTransitionDrainSuccess(AutomationControlResult result) =>
        new(result, this);

    private AutomationControlResult RejectTransitionInProgress() =>
        RejectInvalidControl(
            "testbench.transition_in_progress",
            "Cannot start an isolated testbench run while a guarded context transition is in progress.");

    internal void ReleaseTransitionReservation()
    {
        lock (_sync)
        {
            if (_activeTransitionCount > 0)
            {
                _activeTransitionCount--;
            }
        }
    }
}
