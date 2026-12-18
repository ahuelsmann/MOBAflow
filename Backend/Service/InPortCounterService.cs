// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Service;

using Common.Configuration;
using Common.Events;
using Contracts.Runtime;
using Domain;
using Feedback;
using Microsoft.Extensions.Logging;
using Moba.Feedback.Base;

/// <summary>
/// Owns input counts independently of journeys and UI pages. Mobile hosts can select a separate persisted
/// store per project; desktop project runtimes each own their counter service.
/// </summary>
public sealed partial class InPortCounterService : IDisposable, IAsyncDisposable
{
    private const int RecentCorrelationCacheCapacity = 1024;
    private readonly Lock _sync = new();
    private readonly Lock _occupancyPublishSync = new();
    private readonly IFeedbackSourceComposer _sourceComposer;
    private readonly AppSettings _settings;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<InPortCounterService> _logger;
    private readonly IEventBus _eventBus;
    private readonly Dictionary<uint, InPortCounterSnapshot> _counters = [];
    private readonly Dictionary<uint, long> _inputRevisions = [];
    private readonly Dictionary<uint, long> _portMappingRevisions = [];
    private long _vehicleBindingRevision;
    private string? _lastVehicleBindingsFingerprint;
    private readonly Dictionary<uint, long> _nonQueuedOccupancySeqByPort = [];
    private readonly Dictionary<uint, long> _queuedOccupancySeqByPort = [];
    private readonly Queue<(uint InPort, Guid CorrelationId)> _recentZ21CorrelationOrder = new();
    private readonly HashSet<(uint InPort, Guid CorrelationId)> _recentZ21Correlations = [];
    private readonly Queue<PendingPublication> _pendingCounts = new();
    private EventHandler<FeedbackCountedObservation>? _journeyFeedbackHandler;
    private long _generation;
    private long _occupancyEpoch;
    private bool _publishingCounts;
    private bool _disposed;

    /// <summary>Subscribes to composed modular feedback sources for this runtime lifetime.</summary>
    public InPortCounterService(
        IFeedbackSourceComposer sourceComposer,
        AppSettings settings,
        TimeProvider timeProvider,
        ILogger<InPortCounterService> logger,
        InPortCounterPersistence persistence,
        IEventBus eventBus,
        Project? initialProject = null)
    {
        ArgumentNullException.ThrowIfNull(sourceComposer);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(persistence);
        ArgumentNullException.ThrowIfNull(eventBus);

        _sourceComposer = sourceComposer;
        _settings = settings;
        _timeProvider = timeProvider;
        _logger = logger;
        _eventBus = eventBus;
        _store = persistence.Store;
        _projectStoreFactory = persistence.ProjectStoreFactory;
        _initialized = _store is null;
        for (uint inPort = 1; inPort <= settings.Counter.CountOfFeedbackPoints; inPort++)
        {
            _counters[inPort] = new InPortCounterSnapshot(inPort, 0, null, null);
        }

        _settings.Counter.FeedbackPointsChanged += OnFeedbackPointsChanged;
        if (_projectStoreFactory is null)
        {
            List<Z21OccupancyFeedbackSource> toSeed;
            lock (_sync)
            {
                (_, _, toSeed, _) = ReconcileSourcesLocked(initialProject);
            }

            if (initialProject is null)
            {
                foreach (var z21Source in toSeed)
                {
                    z21Source.SeedInitialOccupancy();
                }
            }
        }
    }

    /// <summary>Raised once for each activation accepted by the configured timer filter.</summary>
    public event EventHandler<FeedbackCountedObservation>? Counted;

    /// <summary>Raised when counts or source health change.</summary>
    public event EventHandler? SnapshotChanged;

    /// <summary>Atomically replaces the sole journey evaluator for this application's active project.</summary>
    internal void SetJourneyFeedbackHandler(EventHandler<FeedbackCountedObservation> handler)
    {
        lock (_sync)
        {
            _journeyFeedbackHandler = handler;
        }
    }

    /// <summary>Releases an evaluator without removing a replacement installed by a newer project.</summary>
    internal void RemoveJourneyFeedbackHandler(EventHandler<FeedbackCountedObservation> handler)
    {
        lock (_sync)
        {
            if (_journeyFeedbackHandler == handler)
                _journeyFeedbackHandler = null;
        }
    }

    /// <summary>Changes with every explicit reset so queued counts from before the reset can be ignored.</summary>
    public long Generation
    {
        get
        {
            lock (_sync)
            {
                return _generation;
            }
        }
    }

    /// <summary>Returns detached, immutable statistics ordered by input number.</summary>
    public IReadOnlyList<InPortCounterSnapshot> GetSnapshot()
    {
        lock (_sync)
        {
            return Array.AsReadOnly(_counters.Values.OrderBy(counter => counter.InPort).ToArray());
        }
    }

    /// <summary>Queues work for a current activation atomically with respect to counter resets.</summary>
    internal void QueueIfCurrent(FeedbackCountedObservation activation, System.Action enqueue)
    {
        lock (_sync)
        {
            if (IsCurrent(activation))
            {
                enqueue();
            }
        }
    }

    /// <summary>Checks whether an activation still belongs to the current input value.</summary>
    internal bool IsCurrent(FeedbackCountedObservation activation)
    {
        lock (_sync)
        {
            return !_disposed && activation.Generation == _generation
                && _counters.ContainsKey(activation.InPort)
                && activation.InputRevision == _inputRevisions.GetValueOrDefault(activation.InPort)
                && activation.MappingRevision == _portMappingRevisions.GetValueOrDefault(activation.InPort)
                && (!activation.RequiresVehicleBindingMatch || activation.VehicleBindingRevision == _vehicleBindingRevision);
        }
    }

    /// <summary>Corrects one configured count without publishing a feedback activation.</summary>
    public void Set(uint inPort, ulong value)
    {
        lock (_sync)
        {
            EnsureInitialized();
            if (!_counters.ContainsKey(inPort))
                throw new ArgumentOutOfRangeException(nameof(inPort), "The input is not configured.");
            _counters[inPort] = new InPortCounterSnapshot(inPort, value, null, null);
            _inputRevisions[inPort] = _inputRevisions.GetValueOrDefault(inPort) + 1;
            QueueSaveLocked();
        }

        PublishSnapshotChanged();
    }

    /// <summary>Resets all counts and timer history; also replaces saved counts that could not be loaded.</summary>
    public void ResetAll()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_switchingProject) throw new InvalidOperationException("InPort counters are switching projects.");
            if (!_initialized && _loadFailed)
            {
                // The explicit reset is the operator's recovery from an unreadable counter file.
                ReconcileInputsLocked();
                _initialized = true;
                _needsFixedStoreReload = false;
                _loadFailed = false;
                _persistenceError = null;
            }

            if (_counterProjectId is { } activeProjectId)
            {
                _retainedUnsavedCountsByProject.Remove(activeProjectId);
            }
            else if (_projectStoreFactory is null)
            {
                _retainedUnsavedFixedCounts = null;
            }

            EnsureInitialized();
            foreach (var inPort in _counters.Keys.ToArray())
            {
                _counters[inPort] = new InPortCounterSnapshot(inPort, 0, null, null);
            }

            _generation++;
            RetainOccupancyNotificationsLocked();
            QueueSaveLocked();
        }

        PublishSnapshotChanged();
    }

    private void RetainOccupancyNotificationsLocked()
    {
        if (_pendingCounts.Count == 0)
        {
            return;
        }

        var retained = _pendingCounts.Where(item => item.BusEvent is FeedbackStateChangedEvent).ToArray();
        _pendingCounts.Clear();
        foreach (var item in retained)
        {
            _pendingCounts.Enqueue(item);
        }
    }

    /// <summary>
    /// Injects a normalized simulated occupancy observation directly into the unified feedback pipeline
    /// without mutating live interlocking occupancy state or calling Z21 hardware diagnostics.
    /// </summary>
    public void SimulateFeedback(int inPort) =>
        SimulateFeedback(inPort, expectedProjectId: null);

    internal void SimulateFeedback(int inPort, Guid? expectedProjectId)
    {
        if (inPort < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(inPort), "InPort must be at least 1.");
        }

        var observation = new FeedbackRawObservation(
            "__simulated__",
            FeedbackSourceType.Occupancy,
            checked((uint)inPort),
            FeedbackVehicleIdentity.None,
            Guid.NewGuid());

        bool startPublishing;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_switchingProject)
            {
                throw new InvalidOperationException("InPort counters are switching projects.");
            }

            if (_projectStoreFactory is not null && _counterProjectId is null)
            {
                throw new InvalidOperationException("No project counter store is active.");
            }

            if (expectedProjectId is { } expected
                && ((_projectStoreFactory is not null && _counterProjectId != expected)
                    || _configuredProjectId != expected))
            {
                throw new InvalidOperationException(
                    "Project switch in progress; simulated feedback rejected for stale project context.");
            }

            if (!_counters.ContainsKey(observation.InPort))
            {
                var rangeText = _settings.Counter.CountOfFeedbackPoints <= 0
                    ? "no feedback points configured"
                    : $"1..{_settings.Counter.CountOfFeedbackPoints}";
                throw new ArgumentOutOfRangeException(
                    nameof(inPort),
                    $"InPort {inPort} is outside the configured feedback inventory ({rangeText}).");
            }

            EnqueueOrAcceptObservationLocked(registration: null, observation);
            startPublishing = !_publishingCounts && _pendingCounts.Count > 0;
            if (startPublishing) _publishingCounts = true;
        }

        if (startPublishing)
        {
            PublishPendingCounts();
        }
    }

    private void OnObservationProducedCore(ActiveSourceRegistration? registration, FeedbackRawObservation observation)
    {
        ArgumentNullException.ThrowIfNull(observation);
        bool startPublishing;
        lock (_sync)
        {
            if (_disposed
                || observation.InPort == 0
                || _switchingProject
                || (registration is not null && registration.IsDetached)
                || (_projectStoreFactory is not null && _counterProjectId is null)
                || !_counters.ContainsKey(observation.InPort))
            {
                return;
            }

            // Reject queued/in-flight observations from SimulatedFeedbackSourceBase whose identity
            // was resolved against superseded vehicle bindings before UpdateVehicleBindings ran.
            if (registration?.Source is SimulatedFeedbackSourceBase
                && observation.BindingRevision != registration.ExpectedBindingRevision)
            {
                return;
            }

            // A single physical Z21 R-BUS edge carries one CorrelationId on the lease; if multiple
            // explicit Z21 sources map that physical channel to the same logical InPort, count it once.
            if (registration?.Source is Z21OccupancyFeedbackSource
                && observation.CorrelationId != Guid.Empty
                && !TryRegisterZ21CorrelationLocked(observation.InPort, observation.CorrelationId))
            {
                return;
            }

            EnqueueOrAcceptObservationLocked(registration, observation);

            startPublishing = !_publishingCounts && _pendingCounts.Count > 0;
            if (startPublishing) _publishingCounts = true;
        }

        if (startPublishing)
        {
            PublishPendingCounts();
        }
    }

    private void EnqueueOrAcceptObservationLocked(ActiveSourceRegistration? registration, FeedbackRawObservation observation)
    {
        var nowUtc = _timeProvider.GetUtcNow();

        if (_holdingForActivation)
        {
            var inPort = observation.InPort;
            _heldActivationObservations.Enqueue((
                registration,
                observation,
                nowUtc,
                _inputRevisions.GetValueOrDefault(inPort),
                _vehicleBindingRevision,
                false));
            return;
        }

        if (!_initialized)
        {
            var inPort = observation.InPort;
            if (!_loadFailed)
            {
                var inputRevision = _inputRevisions.GetValueOrDefault(inPort);
                var dispatchedAtIntake = false;
                if (registration?.EnqueueBusDispatch is { } intakeDispatch)
                {
                    // Reserve Z21 FIFO order at intake while deferring counter counting until saved counts load.
                    var intakeGuard = new ObservationGuard(inPort, _generation, inputRevision);
                    TryEnqueueQueuedBusDispatchLocked(
                        intakeDispatch,
                        CreateReceivedEvent(observation, inPort),
                        registration,
                        intakeGuard,
                        occupancyGuard: null);
                    dispatchedAtIntake = true;
                }

                _feedbackBeforeLoad.Enqueue((registration, observation, nowUtc,
                    inputRevision,
                    _vehicleBindingRevision,
                    dispatchedAtIntake));
                return;
            }

            // Persistence counting stays disabled on load failure, while raw whistle/track-plan activations keep flowing.
            var guard = new ObservationGuard(inPort, _generation, _inputRevisions.GetValueOrDefault(inPort));
            EnqueueObservationBusEventLocked(
                CreateReceivedEvent(observation, inPort),
                guard,
                registration);
            return;
        }

        AcceptObservationLocked(observation, nowUtc, registration);
    }

    private void EnqueueObservationBusEventLocked(
        FeedbackReceivedEvent receivedEvent,
        ObservationGuard guard,
        ActiveSourceRegistration? sourceRegistration)
    {
        if (sourceRegistration?.EnqueueBusDispatch is { } enqueueBusDispatch)
        {
            TryEnqueueQueuedBusDispatchLocked(enqueueBusDispatch, receivedEvent, sourceRegistration, guard, occupancyGuard: null);
            return;
        }

        _pendingCounts.Enqueue(new PendingPublication(
            null,
            receivedEvent,
            guard,
            sourceRegistration));
    }

    private void AcceptObservationLocked(
        FeedbackRawObservation observation,
        DateTimeOffset nowUtc,
        ActiveSourceRegistration? sourceRegistration = null,
        bool skipBusEventDispatch = false)
    {
        var inPort = observation.InPort;
        if (!_counters.TryGetValue(inPort, out var previous)) return;

        var enqueueBusDispatch = sourceRegistration?.EnqueueBusDispatch;
        var receivedEvent = CreateReceivedEvent(observation, inPort);
        var guard = new ObservationGuard(inPort, _generation, _inputRevisions.GetValueOrDefault(inPort));
        var mappingRevision = _portMappingRevisions.GetValueOrDefault(inPort);
        var vehicleBindingRevision = _vehicleBindingRevision;
        var requiresVehicleBindingMatch = sourceRegistration?.Source.Capabilities.SupportsVehicleIdentity == true;
        var elapsed = previous.LastFeedbackTime is DateTimeOffset lastFeedbackTime
            ? nowUtc - lastFeedbackTime
            : (TimeSpan?)null;
        if (_settings.Counter.UseTimerFilter
            && elapsed.HasValue
            && elapsed.Value.TotalSeconds < _settings.Counter.TimerIntervalSeconds)
        {
            if (!skipBusEventDispatch)
            {
                EnqueueObservationBusEventLocked(receivedEvent, guard, sourceRegistration);
            }

            return;
        }

        // Do not wrap a saturated counter back to zero and accidentally match a new event.
        if (previous.Count == ulong.MaxValue)
        {
            LogCounterSaturated(_logger, inPort);
            if (!skipBusEventDispatch)
            {
                EnqueueObservationBusEventLocked(receivedEvent, guard, sourceRegistration);
            }

            return;
        }

        var snapshot = new InPortCounterSnapshot(
            inPort,
            previous.Count + 1,
            nowUtc,
            elapsed,
            observation.SourceType,
            observation.VehicleIdentity.LocomotiveId);
        _counters[inPort] = snapshot;
        QueueSaveLocked();
        var counted = new FeedbackCountedObservation(
            inPort,
            snapshot.Count,
            nowUtc,
            elapsed,
            observation.SourceType,
            observation.SourceInstanceId,
            observation.CorrelationId,
            observation.VehicleIdentity,
            guard.Generation,
            guard.InputRevision,
            mappingRevision,
            vehicleBindingRevision,
            requiresVehicleBindingMatch);
        if (skipBusEventDispatch)
        {
            _pendingCounts.Enqueue(new PendingPublication(counted, null, guard, sourceRegistration));
            return;
        }

        if (enqueueBusDispatch is not null)
        {
            _pendingCounts.Enqueue(new PendingPublication(counted, null, guard, sourceRegistration));
            TryEnqueueQueuedBusDispatchLocked(enqueueBusDispatch, receivedEvent, sourceRegistration, guard, occupancyGuard: null);
            return;
        }

        _pendingCounts.Enqueue(new PendingPublication(counted, receivedEvent, guard, sourceRegistration));
    }

    private static FeedbackReceivedEvent CreateReceivedEvent(FeedbackRawObservation observation, uint inPort) =>
        new(
            checked((int)inPort),
            observation.CorrelationId,
            observation.SourceType,
            observation.VehicleIdentity.LocomotiveId);

    private void PublishPendingCounts()
    {
        var releasedOwnership = false;
        try
        {
            while (true)
            {
                PendingPublication? next;
                EventHandler<FeedbackCountedObservation>? journeyHandler;
                bool shouldPublishCounted;
                bool shouldPublishBusEvent;
                lock (_sync)
                {
                    if (!_pendingCounts.TryDequeue(out next))
                    {
                        _publishingCounts = false;
                        releasedOwnership = true;
                        return;
                    }

                    var sourceCurrent = next.SourceRegistration is not { IsDetached: true };
                    var guardValid = sourceCurrent && (next.Guard is not { } guard || IsGuardCurrentLocked(guard));
                    shouldPublishCounted = guardValid && next.Counted is not null;
                    shouldPublishBusEvent = guardValid && next.BusEvent is not null;
                    journeyHandler = _journeyFeedbackHandler;
                }

                if (shouldPublishCounted && next.Counted is { } counted)
                {
                    foreach (var subscriber in Delegate.EnumerateInvocationList(Counted))
                    {
                        InvokeCountedSubscriber(subscriber, counted);
                    }

                    if (journeyHandler is not null)
                        InvokeCountedSubscriber(journeyHandler, counted);

                    PublishSnapshotChanged();
                }

                if (shouldPublishBusEvent && next.BusEvent is { } busEvent)
                {
                    DispatchBusEventIfCurrent(busEvent, next.SourceRegistration, next.Guard, next.OccupancyGuard);
                }
            }
        }
        finally
        {
            if (!releasedOwnership)
            {
                lock (_sync)
                {
                    _publishingCounts = false;
                }
            }
        }
    }

    private bool TryEnqueueQueuedBusDispatchLocked(
        Func<Action, bool> enqueueBusDispatch,
        IEvent busEvent,
        ActiveSourceRegistration? sourceRegistration,
        ObservationGuard? observationGuard,
        OccupancyOrderGuard? occupancyGuard)
    {
        var accepted = enqueueBusDispatch(() =>
            DispatchBusEventIfCurrent(busEvent, sourceRegistration, observationGuard, occupancyGuard));
        if (!accepted && occupancyGuard is { IsQueued: true } rejectedGuard)
        {
            // Only supersede an earlier non-queued update once the Z21 queue actually accepts the dispatch.
            var previousSequence = rejectedGuard.QueuedSequence - 1;
            if (previousSequence <= 0)
            {
                _queuedOccupancySeqByPort.Remove(rejectedGuard.InPort);
            }
            else
            {
                _queuedOccupancySeqByPort[rejectedGuard.InPort] = previousSequence;
            }
        }

        return accepted;
    }

    private void DispatchBusEventIfCurrent(
        IEvent busEvent,
        ActiveSourceRegistration? sourceRegistration,
        ObservationGuard? observationGuard,
        OccupancyOrderGuard? occupancyGuard)
    {
        if (busEvent is FeedbackStateChangedEvent || occupancyGuard is not null)
        {
            // Serialize state-change validation + bus publication across _pendingCounts and
            // Z21EventPipeline so an older delayed clear can never land after a newer occupied state.
            lock (_occupancyPublishSync)
            {
                if (IsBusDispatchCurrent(sourceRegistration, observationGuard, occupancyGuard))
                {
                    PublishBusEvent(busEvent);
                }
            }

            return;
        }

        if (IsBusDispatchCurrent(sourceRegistration, observationGuard, occupancyGuard))
        {
            PublishBusEvent(busEvent);
        }
    }

    private bool IsBusDispatchCurrent(
        ActiveSourceRegistration? sourceRegistration,
        ObservationGuard? observationGuard,
        OccupancyOrderGuard? occupancyGuard)
    {
        lock (_sync)
        {
            if (_disposed || sourceRegistration is { IsDetached: true })
            {
                return false;
            }

            if (_switchingProject)
            {
                // Preserve queued occupancy transitions suppressed mid-switch so aborting before commit replays them.
                if (occupancyGuard is { } abortedOccGuard
                    && IsOccupancyOrderSequenceCurrentLocked(abortedOccGuard))
                {
                    _pendingSwitchAbortReplayPorts.Add(abortedOccGuard.InPort);
                }

                return false;
            }

            return (observationGuard is not { } obsGuard || IsGuardCurrentLocked(obsGuard))
                && (occupancyGuard is not { } occGuard || IsOccupancyOrderCurrentLocked(occGuard));
        }
    }

    private bool IsOccupancyOrderCurrentLocked(OccupancyOrderGuard guard) =>
        !_disposed
        && !_switchingProject
        && IsOccupancyOrderSequenceCurrentLocked(guard);

    private bool IsOccupancyOrderSequenceCurrentLocked(OccupancyOrderGuard guard) =>
        guard.OccupancyEpoch == _occupancyEpoch
        && (guard.IsQueued
            ? guard.NonQueuedSequence == _nonQueuedOccupancySeqByPort.GetValueOrDefault(guard.InPort)
            : guard.QueuedSequence == _queuedOccupancySeqByPort.GetValueOrDefault(guard.InPort));

    private bool IsGuardCurrentLocked(ObservationGuard guard) =>
        !_disposed
        && !_switchingProject
        && (_projectStoreFactory is null || _counterProjectId is not null)
        && guard.Generation == _generation
        && _counters.ContainsKey(guard.InPort)
        && guard.InputRevision == _inputRevisions.GetValueOrDefault(guard.InPort);

    private void PublishBusEvent(IEvent busEvent)
    {
        try
        {
            // EventBus dispatches by compile-time generic type TEvent, so pattern-match concrete types.
            switch (busEvent)
            {
                case FeedbackReceivedEvent received:
                    _eventBus.Publish(received);
                    break;
                case FeedbackStateChangedEvent stateChanged:
                    _eventBus.Publish(stateChanged);
                    break;
            }
        }
        catch (Exception ex)
        {
            LogBusEventFailed(_logger, ex, busEvent.GetType().Name);
        }
    }

    private void InvokeCountedSubscriber(EventHandler<FeedbackCountedObservation> subscriber, FeedbackCountedObservation next)
    {
        try
        {
            subscriber(this, next);
        }
        catch (Exception ex)
        {
            LogCountedSubscriberFailed(_logger, ex, next.InPort);
        }
    }

    private void PublishSnapshotChanged()
    {
        foreach (var subscriber in Delegate.EnumerateInvocationList(SnapshotChanged))
        {
            try
            {
                subscriber(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                LogSnapshotSubscriberFailed(_logger, ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "InPort counter subscriber failed for input {InPort}")]
    private static partial void LogCountedSubscriberFailed(ILogger logger, Exception exception, uint inPort);

    [LoggerMessage(Level = LogLevel.Warning, Message = "InPort counter snapshot subscriber failed")]
    private static partial void LogSnapshotSubscriberFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "InPort counter saturated at ulong.MaxValue for input {InPort}")]
    private static partial void LogCounterSaturated(ILogger logger, uint inPort);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Feedback event bus publication failed for {EventType}")]
    private static partial void LogBusEventFailed(ILogger logger, Exception exception, string eventType);

    /// <inheritdoc />
    public void Dispose()
    {
        List<IFeedbackSource> sourcesToDispose;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _occupancyEpoch++;
            _pendingCounts.Clear();
            _feedbackBeforeLoad.Clear();
            _heldActivationObservations.Clear();
            _holdingForActivation = false;
            _pendingActivationJourneyHandler = null;
            _retainedUnsavedCountsByProject.Clear();
            _retainedUnsavedFixedCounts = null;
            _configuredOccupancyContributorsByPort.Clear();
            _occupiedMappingsByPort.Clear();
            _clearMappingsByPort.Clear();
            _z21ConnectionEpochByPort.Clear();
            _nonQueuedOccupancySeqByPort.Clear();
            _queuedOccupancySeqByPort.Clear();
            _recentZ21CorrelationOrder.Clear();
            _recentZ21Correlations.Clear();
            _pendingSwitchAbortReplayPorts.Clear();
            _journeyFeedbackHandler = null;
            sourcesToDispose = DetachAllSourcesLocked();
        }

        DisposeSourcesIsolated(sourcesToDispose);

        _settings.Counter.FeedbackPointsChanged -= OnFeedbackPointsChanged;
        GC.SuppressFinalize(this);
    }

    private bool TryRegisterZ21CorrelationLocked(uint inPort, Guid correlationId)
    {
        var key = (inPort, correlationId);
        if (!_recentZ21Correlations.Add(key))
        {
            return false;
        }

        _recentZ21CorrelationOrder.Enqueue(key);
        while (_recentZ21CorrelationOrder.Count > RecentCorrelationCacheCapacity)
        {
            var oldest = _recentZ21CorrelationOrder.Dequeue();
            _recentZ21Correlations.Remove(oldest);
        }

        return true;
    }

    private sealed record PendingPublication(
        FeedbackCountedObservation? Counted,
        IEvent? BusEvent,
        ObservationGuard? Guard = null,
        ActiveSourceRegistration? SourceRegistration = null,
        OccupancyOrderGuard? OccupancyGuard = null);

    private readonly record struct ObservationGuard(uint InPort, long Generation, long InputRevision);

    private readonly record struct OccupancyOrderGuard(
        uint InPort,
        long OccupancyEpoch,
        long NonQueuedSequence,
        long QueuedSequence,
        bool IsQueued);
}
