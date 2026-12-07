// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service.AutomationTestbench;

using Common.Events;

using Domain;

using Manager;

/// <summary>
/// Owns the isolated runtime graph for a single testbench execution and seals trace capture on joined disposal.
/// </summary>
internal sealed class IsolatedAutomationRuntime : IAsyncDisposable
{
    private readonly Lock _faultSync = new();
    private readonly List<Guid> _subscriptionIds = [];
    private readonly AutomationPrivateEventBus _eventBus;
    private readonly SyntheticFeedbackSource _feedbackSource;
    private readonly InPortCounterService _counters;
    private readonly IJourneyManager _journeyManager;
    private readonly LocomotiveWhistleAutomationService _whistle;
    private readonly RecordingLocomotiveFunctionCommandGateway _whistleGateway;
    private readonly AutomationTraceRecorder _recorder;
    private readonly Project _capturedProject;

    private (Guid WorkflowId, Guid ActionId, Guid CorrelationId)? _activeStepAttribution;
    private Task? _drainTask;
    private Func<Task>? _additionalDrainAsync;
    private bool _inputAdmissionClosed;
    private bool _hasExecutionFault;
    private string? _executionErrorCode;
    private Guid? _failedWorkflowId;
    private Guid? _failedActionId;
    private Guid? _failedCorrelationId;
    private bool _hasTestbenchFault;
    private string? _testbenchErrorCode;
    private bool _hasDrainFailure;
    private bool _isDrained;

    public IsolatedAutomationRuntime(
        Guid runId,
        Project capturedProject,
        VirtualAutomationClock clock,
        DeterministicAutomationWorkScheduler scheduler,
        AutomationPrivateEventBus eventBus,
        SyntheticFeedbackSource feedbackSource,
        InPortCounterService counters,
        IJourneyManager journeyManager,
        LocomotiveWhistleAutomationService whistle,
        RecordingLocomotiveFunctionCommandGateway whistleGateway,
        AutomationTraceRecorder recorder)
    {
        RunId = runId;
        _capturedProject = capturedProject ?? throw new ArgumentNullException(nameof(capturedProject));
        Clock = clock ?? throw new ArgumentNullException(nameof(clock));
        Scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        _eventBus = eventBus ?? throw new ArgumentNullException(nameof(eventBus));
        _feedbackSource = feedbackSource ?? throw new ArgumentNullException(nameof(feedbackSource));
        _counters = counters ?? throw new ArgumentNullException(nameof(counters));
        _journeyManager = journeyManager ?? throw new ArgumentNullException(nameof(journeyManager));
        _whistle = whistle ?? throw new ArgumentNullException(nameof(whistle));
        _whistleGateway = whistleGateway ?? throw new ArgumentNullException(nameof(whistleGateway));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));

        _counters.Counted += OnCounterIncremented;
        _subscriptionIds.Add(_eventBus.Subscribe<WorkflowLifecycleEvent>(OnWorkflowLifecycle));
        _subscriptionIds.Add(_eventBus.Subscribe<JourneyRuntimeTransitionEvent>(OnJourneyTransition));
    }

    public Guid RunId { get; }

    public VirtualAutomationClock Clock { get; }

    public DeterministicAutomationWorkScheduler Scheduler { get; }

    public bool HasExecutionFault
    {
        get { lock (_faultSync) return _hasExecutionFault; }
    }

    public bool HasTestbenchFault
    {
        get { lock (_faultSync) return _hasTestbenchFault; }
    }

    public bool HasDrainFailure
    {
        get { lock (_faultSync) return _hasDrainFailure; }
    }

    public bool IsDrained
    {
        get { lock (_faultSync) return _isDrained; }
    }

    public bool IsInputAdmissionClosed
    {
        get { lock (_faultSync) return _inputAdmissionClosed; }
    }

    internal void RegisterDrainParticipant(Func<Task> drainAction)
    {
        ArgumentNullException.ThrowIfNull(drainAction);
        lock (_faultSync)
        {
            var previous = _additionalDrainAsync;
            _additionalDrainAsync = previous is null
                ? drainAction
                : async () =>
                {
                    await previous().ConfigureAwait(false);
                    await drainAction().ConfigureAwait(false);
                };
        }
    }

    public (string? ErrorCode, Guid? WorkflowId, Guid? ActionId, Guid? CorrelationId) GetFaultDetails()
    {
        lock (_faultSync)
        {
            return _hasTestbenchFault
                ? (_testbenchErrorCode ?? "testbench.internal_error", null, null, null)
                : (_executionErrorCode, _failedWorkflowId, _failedActionId, _failedCorrelationId);
        }
    }

    public void RecordTestbenchFault(string errorCode)
    {
        lock (_faultSync)
        {
            if (!_hasTestbenchFault)
            {
                _hasTestbenchFault = true;
                _testbenchErrorCode = errorCode;
            }
        }
    }

    public void DeliverInput(FeedbackSyntheticInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        lock (_faultSync)
        {
            if (_inputAdmissionClosed)
            {
                return;
            }
        }

        var correlationId = Guid.NewGuid();
        _recorder.TryRecord(
            correlationId,
            (seq, ticks, ts, corr) => new AutomationTraceEntry
            {
                Sequence = seq,
                VirtualTicks = ticks,
                TimestampUtc = ts,
                CorrelationId = corr,
                Kind = AutomationTraceEntryKind.InputDelivered,
                InputId = input.Id,
                InPort = input.InPort,
                InputIsActive = input.IsActive
            });

        if (input.IsActive)
        {
            _whistleGateway.RecordFeedbackTrigger(input.Id, checked((int)input.InPort));
        }

        _feedbackSource.Emit(input, correlationId);
    }

    public AutomationInitialStateSnapshot CaptureStateSnapshot()
    {
        var counters = _counters.GetSnapshot()
            .Select(c => new AutomationCounterSnapshot(c.InPort, c.Count))
            .ToArray();

        var journeys = _capturedProject.Journeys
            .Select(journey =>
            {
                var state = _journeyManager.GetState(journey.Id);
                return state is null
                    ? new AutomationJourneySnapshot(journey.Id, journey.IsActive, 0, null, string.Empty)
                    : new AutomationJourneySnapshot(state.JourneyId, state.IsActive, state.CurrentPos, state.CurrentStationId, state.CurrentStationName);
            })
            .ToArray();

        return new AutomationInitialStateSnapshot(counters, journeys);
    }

    public AutomationTrace SnapshotTrace() => _recorder.Snapshot();

    public void CloseInputAdmission()
    {
        lock (_faultSync)
        {
            _inputAdmissionClosed = true;
        }
    }

    public void CompleteAndSeal()
    {
        lock (_faultSync)
        {
            _inputAdmissionClosed = true;
        }

        _recorder.Seal();
    }

    public Task CancelAndDrainAsync()
    {
        lock (_faultSync)
        {
            _inputAdmissionClosed = true;
            _drainTask ??= CancelAndDrainCoreAsync();
            return _drainTask;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CancelAndDrainAsync().ConfigureAwait(false);
    }

    private async Task CancelAndDrainCoreAsync()
    {
        try
        {
            try
            {
                _journeyManager.CancelPendingWork();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                MarkDrainFailed();
                _ = ex;
            }

            try
            {
                _whistle.Dispose();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                MarkDrainFailed();
                _ = ex;
            }

            try
            {
                await Scheduler.CancelAndDrainAsync().ConfigureAwait(false);
                if (Scheduler.HasPendingWork)
                {
                    MarkDrainFailed();
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                MarkDrainFailed();
                _ = ex;
            }

            if (_additionalDrainAsync is { } additionalDrain)
            {
                try
                {
                    await additionalDrain().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    MarkDrainFailed();
                    _ = ex;
                }
            }

            try
            {
                _counters.Counted -= OnCounterIncremented;
                foreach (var subscriptionId in _subscriptionIds)
                {
                    _eventBus.Unsubscribe(subscriptionId);
                }

                _subscriptionIds.Clear();
                _journeyManager.Dispose();
                await _counters.DisposeAsync().ConfigureAwait(false);
                _feedbackSource.Dispose();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                MarkDrainFailed();
                _ = ex;
            }
        }
        finally
        {
            _recorder.Seal();
            lock (_faultSync)
            {
                _isDrained = !_hasDrainFailure;
            }
        }
    }

    private void MarkDrainFailed()
    {
        lock (_faultSync)
        {
            _hasDrainFailure = true;
            if (!_hasTestbenchFault)
            {
                _hasTestbenchFault = true;
                _testbenchErrorCode = "testbench.drain_failed";
            }
        }
    }

    private void OnCounterIncremented(object? sender, InPortCountedEventArgs args)
    {
        _recorder.TryRecord(
            args.CorrelationId,
            (seq, ticks, ts, corr) => new AutomationTraceEntry
            {
                Sequence = seq,
                VirtualTicks = ticks,
                TimestampUtc = ts,
                CorrelationId = corr,
                Kind = AutomationTraceEntryKind.CounterChanged,
                InPort = args.Snapshot.InPort,
                CounterValue = args.Snapshot.Count
            });
    }

    private void OnWorkflowLifecycle(WorkflowLifecycleEvent evt)
    {
        switch (evt.Kind)
        {
            case WorkflowLifecycleKind.StepStarted when evt.StepId is { } stepId:
                _activeStepAttribution = (evt.WorkflowId, stepId, evt.SourceCorrelationId);
                break;

            case WorkflowLifecycleKind.StepCompleted or WorkflowLifecycleKind.StepFailed:
                _activeStepAttribution = null;
                break;

            case WorkflowLifecycleKind.WorkflowStarted:
                _recorder.TryRecord(
                    evt.SourceCorrelationId,
                    (seq, ticks, ts, corr) => new AutomationTraceEntry
                    {
                        Sequence = seq,
                        VirtualTicks = ticks,
                        TimestampUtc = ts,
                        CorrelationId = corr,
                        Kind = AutomationTraceEntryKind.WorkflowInvoked,
                        WorkflowId = evt.WorkflowId,
                        WorkflowKind = evt.Kind
                    });
                break;

            case WorkflowLifecycleKind.WorkflowCompleted or WorkflowLifecycleKind.WorkflowCancelled:
                _recorder.TryRecord(
                    evt.SourceCorrelationId,
                    (seq, ticks, ts, corr) => new AutomationTraceEntry
                    {
                        Sequence = seq,
                        VirtualTicks = ticks,
                        TimestampUtc = ts,
                        CorrelationId = corr,
                        Kind = AutomationTraceEntryKind.WorkflowCompleted,
                        WorkflowId = evt.WorkflowId,
                        WorkflowKind = evt.Kind
                    });
                break;

            case WorkflowLifecycleKind.WorkflowFailed or WorkflowLifecycleKind.ValidationFailed:
                _activeStepAttribution = null;
                lock (_faultSync)
                {
                    if (!_hasExecutionFault)
                    {
                        _hasExecutionFault = true;
                        _executionErrorCode = evt.Kind == WorkflowLifecycleKind.ValidationFailed
                            ? "execution.workflow_validation_failed"
                            : "execution.action_failed";
                        _failedWorkflowId = evt.WorkflowId;
                        _failedActionId = evt.StepId;
                        _failedCorrelationId = evt.SourceCorrelationId;
                    }
                }

                _recorder.TryRecord(
                    evt.SourceCorrelationId,
                    (seq, ticks, ts, corr) => new AutomationTraceEntry
                    {
                        Sequence = seq,
                        VirtualTicks = ticks,
                        TimestampUtc = ts,
                        CorrelationId = corr,
                        Kind = AutomationTraceEntryKind.WorkflowCompleted,
                        WorkflowId = evt.WorkflowId,
                        ActionId = evt.StepId,
                        WorkflowKind = evt.Kind
                    });
                break;
        }
    }

    private void OnJourneyTransition(JourneyRuntimeTransitionEvent evt)
    {
        var activeStep = _activeStepAttribution;
        var correlationId = activeStep?.CorrelationId ?? Guid.Empty;

        _recorder.TryRecord(
            correlationId,
            (seq, ticks, ts, corr) => new AutomationTraceEntry
            {
                Sequence = seq,
                VirtualTicks = ticks,
                TimestampUtc = ts,
                CorrelationId = corr,
                Kind = AutomationTraceEntryKind.JourneyTransition,
                JourneyId = evt.JourneyId,
                TransitionKind = evt.Kind,
                InPort = evt.InPort is > 0 ? (uint)evt.InPort.Value : null,
                StationId = evt.StationId,
                StationIndex = evt.StationIndex,
                JourneyIsActive = evt.IsActive,
                WorkflowId = activeStep?.WorkflowId,
                ActionId = activeStep?.ActionId
            });

        if (evt.Kind == JourneyRuntimeTransitionKind.StopChanged)
        {
            _recorder.TryRecord(
                correlationId,
                (seq, ticks, ts, corr) => new AutomationTraceEntry
                {
                    Sequence = seq,
                    VirtualTicks = ticks,
                    TimestampUtc = ts,
                    CorrelationId = corr,
                    Kind = AutomationTraceEntryKind.EffectRecorded,
                    JourneyId = evt.JourneyId,
                    WorkflowId = activeStep?.WorkflowId,
                    ActionId = activeStep?.ActionId,
                    Effect = new AutomationRecordedEffect
                    {
                        Kind = AutomationEffectKind.ChangeJourneyStop,
                        WorkflowId = activeStep?.WorkflowId,
                        ActionId = activeStep?.ActionId,
                        JourneyId = evt.JourneyId,
                        TargetStationId = evt.StationId,
                        NewStopIndex = evt.StationIndex
                    }
                });
        }
    }
}
