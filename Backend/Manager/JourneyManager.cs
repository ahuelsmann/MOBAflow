// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Manager;

using Common.Events;
using Common.Extension;

using Domain;

using Interface;

using Microsoft.Extensions.Logging;
using Moba.Feedback.Base;

using Service;
using Service.AutomationScheduling;

/// <summary>
/// Collaborators of one <see cref="JourneyManager"/>. The manager owns <see cref="ExecutionCoordinator"/> and
/// disposes it; the caller owns every other member.
/// </summary>
public sealed class JourneyManagerDependencies
{
    /// <summary>Gets the service that applies stop transitions.</summary>
    public required IJourneyStopTransitionService StopTransitionService { get; init; }

    /// <summary>Gets the store used to persist journey runtime checkpoints.</summary>
    public required IJourneyRuntimeStateStore RuntimeStateStore { get; init; }

    /// <summary>Gets the event bus used to publish immutable journey runtime transitions.</summary>
    public required IEventBus EventBus { get; init; }

    /// <summary>Gets the workflow execution coordinator of this manager; the manager disposes it.</summary>
    public required IWorkflowExecutionCoordinator ExecutionCoordinator { get; init; }

    /// <summary>Gets the InPort counter service that reports feedback to the manager.</summary>
    public required InPortCounterService InPortCounterService { get; init; }

    /// <summary>Gets the time provider used for local-time session display conversions.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    internal IAutomationWorkScheduler? WorkScheduler { get; init; }

    internal bool DeferFeedbackHandlerAttachment { get; init; }
}

/// <summary>
/// Evaluates the events of all active journeys against the InPort session counters and runs their workflows.
/// Platform-independent: No UI thread dispatching (that's handled by platform-specific ViewModels).
/// Uses SessionState to separate runtime state from domain objects.
/// </summary>
public partial class JourneyManager : IJourneyManager
{
    private readonly Lock _stateSync = new();
    private readonly ActionExecutionContextFactory _executionContextFactory;
    private readonly IWorkflowExecutionCoordinator _executionCoordinator;
    private readonly Dictionary<Guid, JourneySessionState> _states = [];
    private Project _project;
    private readonly ILogger<JourneyManager> _logger;
    private readonly IJourneyStopTransitionService _stopTransitionService;
    private readonly IJourneyRuntimeStateStore _runtimeStateStore;
    private readonly IEventBus _eventBus;
    private readonly InPortCounterService _inPortCounterService;
    private readonly TimeProvider _timeProvider;
    private readonly IAutomationWorkScheduler _workScheduler;
    private bool _disposed;

    /// <summary>
    /// Event raised when a journey reaches a new station.
    /// ViewModels can subscribe to this event to update UI.
    /// </summary>
    public event EventHandler<StationChangedEventArgs>? StationChanged;

    /// <summary>
    /// Event raised when a journey event matched an InPort count or the journey state otherwise changed.
    /// </summary>
    public event EventHandler<JourneyFeedbackEventArgs>? FeedbackReceived;

    /// <summary>
    /// Raises the StationChanged event. Protected for testing purposes.
    /// </summary>
    protected virtual void OnStationChanged(StationChangedEventArgs e)
    {
        StationChanged?.Invoke(this, e);
    }

    /// <summary>
    /// Raises the FeedbackReceived event.
    /// </summary>
    protected virtual void OnFeedbackReceived(JourneyFeedbackEventArgs e)
    {
        FeedbackReceived?.Invoke(this, e);
    }

    /// <summary>
    /// Initializes a new instance of the JourneyManager class.
    /// </summary>
    /// <param name="project">Project containing journeys, stations, and workflows for reference resolution</param>
    /// <param name="executionContext">Execution context for the workflows of the journeys</param>
    /// <param name="dependencies">Collaborators of this manager</param>
    /// <param name="logger">Logger for structured diagnostics</param>
    public JourneyManager(
        Project project,
        ActionExecutionContext executionContext,
        JourneyManagerDependencies dependencies,
        ILogger<JourneyManager> logger)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(executionContext);
        ArgumentNullException.ThrowIfNull(dependencies);
        ArgumentNullException.ThrowIfNull(dependencies.StopTransitionService);
        ArgumentNullException.ThrowIfNull(dependencies.RuntimeStateStore);
        ArgumentNullException.ThrowIfNull(dependencies.EventBus);
        ArgumentNullException.ThrowIfNull(dependencies.ExecutionCoordinator);
        ArgumentNullException.ThrowIfNull(dependencies.InPortCounterService);
        ArgumentNullException.ThrowIfNull(logger);
        _project = project;
        _logger = logger;
        _stopTransitionService = dependencies.StopTransitionService;
        _runtimeStateStore = dependencies.RuntimeStateStore;
        _eventBus = dependencies.EventBus;
        _inPortCounterService = dependencies.InPortCounterService;
        _timeProvider = dependencies.TimeProvider ?? TimeProvider.System;
        _workScheduler = dependencies.WorkScheduler ?? new ProductionAutomationWorkScheduler(_timeProvider);
        _executionContextFactory = new ActionExecutionContextFactory(executionContext);
        _executionCoordinator = dependencies.ExecutionCoordinator;

        foreach (var journey in project.Journeys)
        {
            _states[journey.Id] = CreateInitialState(project.Id, journey);
        }

        if (!dependencies.DeferFeedbackHandlerAttachment)
        {
            _inPortCounterService.SetJourneyFeedbackHandler(OnInPortCounted);
        }
    }

    internal void AttachFeedbackHandler()
    {
        lock (_stateSync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }

        _inPortCounterService.SetJourneyFeedbackHandler(OnInPortCounted);
    }

    /// <inheritdoc />
    public void UpdateDefinitions(Project definitions) =>
        UpdateDefinitions(definitions, onBeforeUnlock: null);

    internal void UpdateDefinitions(Project definitions, Action? onBeforeUnlock)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        lock (_stateSync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (definitions.Id != _project.Id) return;

            var journeyIds = definitions.Journeys.Select(journey => journey.Id).ToHashSet();
            foreach (var removedId in _states.Keys.Where(id => !journeyIds.Contains(id)).ToList())
            {
                _executionCoordinator.CancelOwner(removedId);
                _states.Remove(removedId);
            }

            foreach (var journey in definitions.Journeys)
            {
                if (!_states.TryGetValue(journey.Id, out var state))
                {
                    _states[journey.Id] = CreateInitialState(definitions.Id, journey);
                    continue;
                }

                // Progress is kept by stop id; the stop's position and name follow the edited journey.
                state.IsActive = journey.IsActive;
                var position = journey.IndexOfStop(state.CurrentStationId, fallbackPosition: -1);
                if (position >= 0)
                {
                    state.CurrentPos = position;
                    state.CurrentStationName = journey.Stations[position].Name;
                }
            }

            // Accepted executions keep the snapshot they started with.
            _project = definitions;
            onBeforeUnlock?.Invoke();
        }
    }

    private JourneySessionState CreateInitialState(Guid projectId, Journey journey)
    {
        var checkpoint = _runtimeStateStore.Load(projectId, journey.Id);
        var checkpointPosition = journey.IndexOfStop(checkpoint?.CurrentStationId, fallbackPosition: -1);
        var position = checkpointPosition >= 0 ? checkpointPosition : 0;
        var station = journey.Stations.ElementAtOrDefault(position);
        return new JourneySessionState
        {
            JourneyId = journey.Id,
            RunId = checkpointPosition < 0 || checkpoint!.JourneyRunId == Guid.Empty ? Guid.NewGuid() : checkpoint.JourneyRunId,
            CurrentPos = position,
            CurrentStationId = station?.Id,
            CurrentStationName = station?.Name ?? string.Empty,
            IsActive = journey.IsActive
        };
    }

    private void OnInPortCounted(object? sender, FeedbackCountedObservation args)
    {
        var handle = _workScheduler.StartOwned(
            $"journey:feedback:{args.InPort}:{args.Count}:{args.CorrelationId:N}",
            _project.Id,
            (_, _) => ProcessCountedFeedbackAsync(args),
            CancellationToken.None);
        if (_workScheduler is ProductionAutomationWorkScheduler)
        {
            handle.Completion.Observe(ex =>
                LogEventProcessingFailed(_logger, ex, args.InPort));
        }
    }

    /// <summary>Starts the workflows of all enabled events of active journeys that match this InPort count.</summary>
    protected virtual async Task ProcessCountedFeedbackAsync(FeedbackCountedObservation args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var queuedExecutions = new List<Task<WorkflowExecutionResult>>();
        var queuedHandles = new List<AutomationWorkHandle>();
        var matches = new List<(Journey Journey, JourneySessionState State, JourneyEvent[] Events, JourneySessionState Snapshot, Project Definitions)>();
        lock (_stateSync)
        {
            // Counts queued before an explicit reset belong to the previous session.
            if (_disposed || !_inPortCounterService.IsCurrent(args))
            {
                return;
            }

            foreach (var journey in _project.Journeys)
            {
                if (_states.TryGetValue(journey.Id, out var state) && state.IsActive)
                {
                    var events = journey.EventPlan.Events.Where(item => item.Enabled
                        && item.InPort == args.InPort
                        && item.Count == args.Count
                        && (item.RequiredSourceType is null || item.RequiredSourceType == args.SourceType)
                        && (item.RequiredLocomotiveId is null
                            || (args.VehicleIdentity.Kind == FeedbackVehicleIdentityKind.Known
                                && args.VehicleIdentity.LocomotiveId == item.RequiredLocomotiveId))).ToArray();
                    if (events.Length == 0) continue;
                    state.LastFeedbackTime = TimeZoneInfo.ConvertTime(args.ObservedAtUtc, _timeProvider.LocalTimeZone).DateTime;
                    state.LastFeedbackObservedAtUtc = args.ObservedAtUtc;
                    matches.Add((journey, state, events, state.Snapshot(), _project));
                }
            }
        }

        foreach (var match in matches)
        {
            PublishTransition(match.Journey, match.Snapshot, JourneyRuntimeTransitionKind.FeedbackAccepted, (int)args.InPort);
            OnFeedbackReceived(new JourneyFeedbackEventArgs
            {
                JourneyId = match.Journey.Id,
                SessionState = match.Snapshot,
                IsCounterFeedback = true
            });
            lock (_stateSync)
            {
                if (_disposed || match.State.ResetVersion != match.Snapshot.ResetVersion) continue;
                QueueMatchingEvents(match.Journey, match.State, match.Events, match.Definitions, args, queuedExecutions, queuedHandles);
            }
        }

        if (queuedHandles.Count > 0)
        {
            await _workScheduler.WhenAllAsync(queuedHandles, CancellationToken.None);
        }

        if (queuedExecutions.Count > 0)
        {
            await Task.WhenAll(queuedExecutions).ConfigureAwait(false);
        }
    }

    private void QueueMatchingEvents(
        Journey journey,
        JourneySessionState state,
        JourneyEvent[] events,
        Project executionProject,
        FeedbackCountedObservation args,
        List<Task<WorkflowExecutionResult>> queuedExecutions,
        List<AutomationWorkHandle> queuedHandles)
    {
        foreach (var journeyEvent in events)
        {
            if (journeyEvent.WorkflowId is null)
            {
                continue;
            }

            var workflowId = journeyEvent.WorkflowId.Value;
            var workflow = executionProject.Workflows.FirstOrDefault(candidate => candidate.Id == workflowId);
            if (workflow is null)
            {
                LogWorkflowNotFound(_logger, workflowId, journey.Name);
                continue;
            }

            var inPort = journeyEvent.InPort;
            var resetVersion = state.ResetVersion;
            _inPortCounterService.QueueIfCurrent(args, () =>
            {
                var queued = new QueuedWorkflowExecution
                {
                    // Workflows of one journey share its stop state and run in order; other journeys stay independent.
                    SourceKey = $"journey:{journey.Id}",
                    OwnerId = journey.Id,
                    WorkflowId = workflow.Id,
                    SourceCorrelationId = args.CorrelationId,
                    RequestFactory = () => new WorkflowExecutionRequest
                    {
                        Project = executionProject,
                        Workflow = workflow,
                        Context = CreateWorkflowContext(executionProject, journey, state, inPort, resetVersion, journeyEvent.Id, args),
                        Mode = WorkflowRunMode.Live,
                        SourceCorrelationId = args.CorrelationId
                    }
                };
                if (_executionCoordinator is WorkflowExecutionCoordinator ownedCoordinator)
                {
                    queuedHandles.Add(ownedCoordinator.EnqueueOwned(queued));
                }
                else
                {
                    queuedExecutions.Add(_executionCoordinator.EnqueueAsync(queued));
                }
            });
        }
    }

    private ActionExecutionContext CreateWorkflowContext(
        Project executionProject,
        Journey journey,
        JourneySessionState state,
        uint inPort,
        long resetVersion,
        Guid eventId,
        FeedbackCountedObservation observation)
    {
        lock (_stateSync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var currentStation = GetCurrentStation(journey, state);
            if (state.ResetVersion != resetVersion) throw new OperationCanceledException("Journey was reset.");
            return _executionContextFactory.Create(new ActionExecutionContextState
            {
                CurrentProject = executionProject,
                CurrentJourney = journey,
                CurrentJourneySessionState = state,
                CurrentStation = currentStation,
                JourneyTemplateText = journey.Text,
                CurrentStationIndex = currentStation is null ? 1 : journey.Stations.IndexOf(currentStation) + 1,
                FeedbackInPort = inPort,
                SourceEvent = new FeedbackReceivedEvent((int)inPort, observation.CorrelationId, observation.SourceType, observation.VehicleIdentity.LocomotiveId),
                SourceFeedback = observation,
                SourceEventDefinitionId = eventId,
                ApplyJourneyStopTransition = transition => ApplyStopTransition(journey, state, transition, resetVersion)
            });
        }
    }

    private JourneyStopTransitionResult ApplyStopTransition(Journey journey, JourneySessionState state, JourneyStopTransition transition, long resetVersion)
    {
        JourneyStopTransitionResult result;
        JourneySessionState snapshot;
        lock (_stateSync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (state.ResetVersion != resetVersion) throw new OperationCanceledException("Journey was reset.");
            result = _stopTransitionService.Apply(journey, state, transition);
            _runtimeStateStore.Save(_project.Id, state);
            snapshot = state.Snapshot();
        }
        if (result.Changed && result.CurrentStation is not null)
        {
            PublishTransition(journey, snapshot, JourneyRuntimeTransitionKind.StopChanged);
            OnStationChanged(new StationChangedEventArgs
            {
                JourneyId = journey.Id,
                Station = result.CurrentStation,
                SessionState = snapshot
            });
        }
        return result;
    }

    private static Station? GetCurrentStation(Journey journey, JourneySessionState state)
    {
        var currentStationIndex = journey.IndexOfStop(state.CurrentStationId, state.CurrentPos);
        if (currentStationIndex < 0 || currentStationIndex >= journey.Stations.Count)
        {
            return null;
        }

        return journey.Stations[currentStationIndex];
    }

    /// <summary>
    /// Resets a specific journey to its first stop.
    /// </summary>
    /// <param name="journey">The journey to reset</param>
    public void Reset(Journey journey)
    {
        ArgumentNullException.ThrowIfNull(journey);
        JourneySessionState snapshot;
        lock (_stateSync)
        {
            if (!_states.TryGetValue(journey.Id, out var state))
            {
                return;
            }

            var station = journey.Stations.FirstOrDefault();
            state.CurrentPos = 0;
            state.CurrentStationId = station?.Id;
            state.CurrentStationName = station?.Name ?? string.Empty;
            state.LastFeedbackTime = null;
            state.LastFeedbackObservedAtUtc = null;
            state.RunId = Guid.NewGuid();
            state.ResetVersion++;
            _executionCoordinator.CancelOwner(journey.Id);
            _runtimeStateStore.Reset(_project.Id, journey.Id);
            LogJourneyReset(_logger, journey.Name, state.CurrentPos);
            snapshot = state.Snapshot();
        }
        PublishTransition(journey, snapshot, JourneyRuntimeTransitionKind.Reset);
    }

    private void PublishTransition(
        Journey journey,
        JourneySessionState state,
        JourneyRuntimeTransitionKind kind,
        int? inPort = null)
    {
        var stationIndex = journey.IndexOfStop(state.CurrentStationId, state.CurrentPos);
        _eventBus.Publish(new JourneyRuntimeTransitionEvent(
            _project.Id,
            journey.Id,
            state.RunId,
            kind,
            inPort,
            state.CurrentStationId,
            stationIndex >= 0 && stationIndex < journey.Stations.Count ? stationIndex : -1,
            state.IsActive));
    }

    /// <summary>
    /// Gets the current session state for a specific journey.
    /// </summary>
    /// <param name="journeyId">The journey ID</param>
    /// <returns>The journey session state, or null if not found</returns>
    public JourneySessionState? GetState(Guid journeyId)
    {
        lock (_stateSync)
        {
            return _states.GetValueOrDefault(journeyId);
        }
    }

    /// <inheritdoc/>
    public void ResetAll()
    {
        foreach (var journey in _project.Journeys)
        {
            Reset(journey);
        }
    }

    /// <inheritdoc />
    public void CancelPendingWork()
    {
        _executionCoordinator.CancelPending();
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases the subscriptions and managed resources owned by this manager.</summary>
    /// <param name="disposing">Whether managed resources should be released.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (!disposing)
        {
            return;
        }

        lock (_stateSync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _inPortCounterService.RemoveJourneyFeedbackHandler(OnInPortCounted);
            _executionCoordinator.Dispose();
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Journey event processing failed for InPort {InPort}")]
    private static partial void LogEventProcessingFailed(ILogger logger, Exception exception, uint inPort);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Workflow {WorkflowId} of journey '{Journey}' was not found")]
    private static partial void LogWorkflowNotFound(ILogger logger, Guid workflowId, string journey);

    [LoggerMessage(Level = LogLevel.Information, Message = "Journey '{Journey}' reset to position {Position}")]
    private static partial void LogJourneyReset(ILogger logger, string journey, int position);
}
