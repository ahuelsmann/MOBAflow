// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Service;

using Common.Events;
using Contracts.Runtime;
using Domain;
using Feedback;
using Interface;
using Microsoft.Extensions.Logging;
using Moba.Feedback.Base;

public sealed partial class InPortCounterService
{
    private readonly Func<Guid, IInPortCounterStore>? _projectStoreFactory;
    private readonly List<ActiveSourceRegistration> _activeSources = [];
    private readonly Dictionary<uint, HashSet<OccupancyContributor>> _configuredOccupancyContributorsByPort = [];
    private readonly Dictionary<uint, HashSet<OccupancyContributor>> _occupiedMappingsByPort = [];
    private readonly Dictionary<uint, HashSet<OccupancyContributor>> _clearMappingsByPort = [];
    private readonly Dictionary<uint, long> _z21ConnectionEpochByPort = [];
    private readonly HashSet<uint> _pendingSwitchAbortReplayPorts = [];
    private readonly Queue<(ActiveSourceRegistration? Registration, FeedbackRawObservation Observation, DateTimeOffset ReceivedAtUtc, long InputRevision, long VehicleBindingRevision, bool BusEventDispatchedAtIntake)> _heldActivationObservations = new();
    private readonly Dictionary<Guid, Dictionary<uint, ulong>> _retainedUnsavedCountsByProject = [];
    private Dictionary<uint, ulong>? _retainedUnsavedFixedCounts;
    private Guid? _counterProjectId;
    private Guid? _configuredProjectId;
    private long _activationRevision = 1;
    private bool _switchingProject;
    private bool _needsFixedStoreReload;
    private bool _holdingForActivation;
    private EventHandler<FeedbackCountedObservation>? _pendingActivationJourneyHandler;

    /// <summary>
    /// Flushes the previous mobile project's counts and restores the selected project's own store.
    /// Hosts with one counter service per runtime need no switch and retain their existing store.
    /// The owning runtime serializes project activation and closes the previous connection first.
    /// </summary>
    public Task SelectProjectAsync(Guid projectId, CancellationToken cancellationToken = default) =>
        SelectProjectAsync(projectId, onStoreCommitted: null, cancellationToken);

    internal async Task SelectProjectAsync(
        Guid projectId,
        Action? onStoreCommitted,
        CancellationToken cancellationToken = default)
    {
        if (_projectStoreFactory is null)
        {
            await EnsureFixedStoreReloadedAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        if (_counterProjectId == projectId) return;
        cancellationToken.ThrowIfCancellationRequested();
        Task<bool>? previousLoad;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _switchingProject = true;
            previousLoad = _loadTask;
        }

        List<IFeedbackSource> sourcesToDispose = [];
        var committedStoreSwap = false;
        try
        {
            if (previousLoad is not null)
                await previousLoad.WaitAsync(cancellationToken).ConfigureAwait(false);
            bool flushPrevious;
            lock (_sync) { flushPrevious = !_loadFailed; }
            // A failed load accepted no counts and must leave its unreadable file untouched.
            if (flushPrevious) await FlushAsync(cancellationToken).ConfigureAwait(false);
            Task previousWriter;
            lock (_sync) { previousWriter = _saveTask; }
            await previousWriter.WaitAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var store = _projectStoreFactory(projectId);
            var restoredRetained = false;
            lock (_sync)
            {
                if (_retainedUnsavedCountsByProject.Remove(projectId, out var retainedCounts))
                {
                    sourcesToDispose = ClearActiveProjectStateLocked(store, projectId, initialized: true);
                    foreach (var inPort in _counters.Keys.ToArray())
                    {
                        _counters[inPort] = new InPortCounterSnapshot(inPort, retainedCounts.GetValueOrDefault(inPort), null, null);
                    }

                    QueueSaveLocked();
                    restoredRetained = true;
                }
                else
                {
                    sourcesToDispose = ClearActiveProjectStateLocked(store, projectId, initialized: false);
                }

                // Old store drain is finished and the new project store is active; allow pre-load
                // feedback buffering while TryInitializeAsync loads the new project's saved counts.
                committedStoreSwap = true;
                _pendingSwitchAbortReplayPorts.Clear();
                _switchingProject = false;
            }

            DisposeSourcesIsolated(sourcesToDispose);
            onStoreCommitted?.Invoke();

            if (restoredRetained)
            {
                PublishSnapshotChanged();
            }
            else
            {
                // The store swap is committed. Finish its load so the runtime can activate the same project,
                // even if this caller cancels; cancellation remains honored before the swap.
                await TryInitializeAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            var startPublishingAfterAbort = false;
            lock (_sync)
            {
                _switchingProject = false;
                if (!committedStoreSwap && !_disposed && _pendingSwitchAbortReplayPorts.Count > 0)
                {
                    foreach (var inPort in _pendingSwitchAbortReplayPorts.Order())
                    {
                        EnqueueReconciledPortOccupancyLocked(inPort, enqueueBusDispatch: null, allowRemovedPortInvalidation: true);
                    }

                    _pendingSwitchAbortReplayPorts.Clear();
                    if (!_publishingCounts && _pendingCounts.Count > 0)
                    {
                        _publishingCounts = true;
                        startPublishingAfterAbort = true;
                    }
                }
            }

            if (startPublishingAfterAbort)
            {
                PublishPendingCounts();
            }
        }
    }

    internal async Task DeactivateProjectAsync(CancellationToken cancellationToken = default)
    {
        Task<bool>? previousLoad = null;
        var hasPerProjectStore = _projectStoreFactory is not null;
        var hasBackedStore = hasPerProjectStore || _store is not null;
        if (hasBackedStore)
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _switchingProject = true;
                previousLoad = _loadTask;
            }
        }

        List<IFeedbackSource> sourcesToDispose;
        Exception? flushFailure = null;
        try
        {
            if (hasBackedStore)
            {
                if (previousLoad is not null)
                {
                    await previousLoad.WaitAsync(cancellationToken).ConfigureAwait(false);
                }

                bool flushPrevious;
                lock (_sync) { flushPrevious = !_loadFailed; }
                if (flushPrevious)
                {
                    try
                    {
                        await FlushAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
                    {
                        flushFailure = ex;
                    }
                }

                Task previousWriter;
                lock (_sync) { previousWriter = _saveTask; }
                await previousWriter.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (flushFailure is not null && _initialized && !_loadFailed && _store is not null)
                {
                    var unsavedSnapshot = _counters.ToDictionary(pair => pair.Key, pair => pair.Value.Count);
                    if (hasPerProjectStore && _counterProjectId is { } failingProjectId)
                    {
                        _retainedUnsavedCountsByProject[failingProjectId] = unsavedSnapshot;
                    }
                    else if (!hasPerProjectStore)
                    {
                        _retainedUnsavedFixedCounts = unsavedSnapshot;
                    }
                }
                else if (flushFailure is null)
                {
                    if (hasPerProjectStore && _counterProjectId is { } flushedProjectId)
                    {
                        _retainedUnsavedCountsByProject.Remove(flushedProjectId);
                    }
                    else if (!hasPerProjectStore)
                    {
                        _retainedUnsavedFixedCounts = null;
                    }
                }

                var shouldMarkReload = !hasPerProjectStore && _store is not null && (_initialized || _needsFixedStoreReload);
                sourcesToDispose = ClearActiveProjectStateLocked(
                    store: hasPerProjectStore ? null : _store,
                    counterProjectId: null,
                    initialized: hasPerProjectStore || (!shouldMarkReload && _initialized));
                _needsFixedStoreReload = shouldMarkReload;
                _pendingSwitchAbortReplayPorts.Clear();
                _switchingProject = false;
            }

            DisposeSourcesIsolated(sourcesToDispose);
            PublishSnapshotChanged();
            if (flushFailure is not null)
            {
                throw flushFailure;
            }
        }
        finally
        {
            if (hasBackedStore)
            {
                lock (_sync)
                {
                    _switchingProject = false;
                }
            }
        }
    }

    private Task EnsureFixedStoreReloadedAsync(CancellationToken cancellationToken)
    {
        bool needsReload;
        var restoredRetained = false;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_projectStoreFactory is null && _store is not null && TryRestoreRetainedUnsavedFixedLocked())
            {
                restoredRetained = true;
                needsReload = false;
            }
            else
            {
                needsReload = _projectStoreFactory is null
                    && _store is not null
                    && _needsFixedStoreReload
                    && !_initialized
                    && !_loadFailed;
            }
        }

        if (restoredRetained)
        {
            PublishSnapshotChanged();
            return Task.CompletedTask;
        }

        return needsReload ? TryInitializeAsync(cancellationToken) : Task.CompletedTask;
    }

    private bool TryRestoreRetainedUnsavedFixedLocked()
    {
        if (_store is null || _retainedUnsavedFixedCounts is not { } retainedFixed)
        {
            return false;
        }

        _retainedUnsavedFixedCounts = null;
        ReconcileInputsLocked();
        foreach (var inPort in _counters.Keys.ToArray())
        {
            _counters[inPort] = new InPortCounterSnapshot(inPort, retainedFixed.GetValueOrDefault(inPort), null, null);
        }

        _initialized = true;
        _needsFixedStoreReload = false;
        _loadFailed = false;
        _persistenceError = null;
        QueueSaveLocked();
        return true;
    }

    private List<IFeedbackSource> ClearActiveProjectStateLocked(
        IInPortCounterStore? store,
        Guid? counterProjectId,
        bool initialized)
    {
        var sourcesToDispose = DetachAllSourcesLocked();
        _configuredProjectId = null;
        _configuredOccupancyContributorsByPort.Clear();
        _occupiedMappingsByPort.Clear();
        _clearMappingsByPort.Clear();
        _z21ConnectionEpochByPort.Clear();
        _nonQueuedOccupancySeqByPort.Clear();
        _queuedOccupancySeqByPort.Clear();
        _recentZ21CorrelationOrder.Clear();
        _recentZ21Correlations.Clear();
        _holdingForActivation = false;
        _pendingActivationJourneyHandler = null;
        _heldActivationObservations.Clear();
        _store = store;
        _counterProjectId = counterProjectId;
        _initialized = initialized;
        _loadFailed = false;
        _loadTask = null;
        _persistenceError = null;
        _counters.Clear();
        _inputRevisions.Clear();
        _pendingCounts.Clear();
        _feedbackBeforeLoad.Clear();
        _generation++;
        _occupancyEpoch++;
        _activationRevision++;
        ReconcileInputsLocked();
        return sourcesToDispose;
    }

    /// <summary>
    /// Reconciles active feedback sources for <paramref name="project"/> in place by
    /// <c>(SourceInstanceId, ConfigFingerprint)</c>, retaining unchanged sources across routine edits.
    /// </summary>
    public Task ConfigureProjectSourcesAsync(Project project, CancellationToken cancellationToken = default) =>
        ConfigureProjectSourcesAsync(project, publishSnapshot: true, seedRetainedOccupancy: false, cancellationToken);

    internal Task ConfigureProjectSourcesAsync(
        Project project,
        bool publishSnapshot,
        bool seedRetainedOccupancy = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var work = BeginProjectSourceUpdate(project, seedRetainedOccupancy);
        return CompleteProjectSourceUpdateAsync(work, publishSnapshot);
    }

    internal ReconciledSourcesWork BeginProjectSourceUpdate(
        Project project,
        bool seedRetainedOccupancy = false,
        bool advanceActivationRevision = false,
        EventHandler<FeedbackCountedObservation>? nextJourneyFeedbackHandler = null,
        bool holdObservationsUntilComplete = false)
    {
        ArgumentNullException.ThrowIfNull(project);

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (advanceActivationRevision)
            {
                _activationRevision++;
                _occupancyEpoch++;
            }

            if (holdObservationsUntilComplete)
            {
                _holdingForActivation = true;
                _pendingActivationJourneyHandler = nextJourneyFeedbackHandler;
                _journeyFeedbackHandler = null;
            }

            var (toDispose, toUpdateBindings, toSeedOccupancy, changed) = ReconcileSourcesLocked(project, seedRetainedOccupancy);
            // Apply updated vehicle bindings while _sync (and any caller's JourneyManager._stateSync)
            // is held so new journey rules never evaluate an observation resolved against old bindings.
            // Sources whose UpdateVehicleBindings throws are quarantined into a faulted placeholder.
            foreach (var (source, bindings) in toUpdateBindings)
            {
                var entryIndex = _activeSources.FindIndex(candidate => ReferenceEquals(candidate.Source, source));
                if (entryIndex < 0)
                {
                    continue;
                }

                var entry = _activeSources[entryIndex];
                try
                {
                    source.UpdateVehicleBindings(bindings);
                    if (source is SimulatedFeedbackSourceBase sim)
                    {
                        entry.ExpectedBindingRevision = sim.CurrentBindingRevision;
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    LogFeedbackProviderLifecycleFailed(_logger, ex, entry.SourceInstanceId, "update bindings");
                    QuarantineFailedBindingUpdateLocked(entryIndex, entry, toDispose, ex);
                    changed = true;
                }
            }

            if (!holdObservationsUntilComplete && nextJourneyFeedbackHandler is not null)
            {
                _journeyFeedbackHandler = nextJourneyFeedbackHandler;
            }

            var startPublishing = !_publishingCounts && _pendingCounts.Count > 0;
            if (startPublishing)
            {
                _publishingCounts = true;
            }

            return new ReconciledSourcesWork(
                toDispose,
                toSeedOccupancy,
                changed,
                startPublishing,
                ReplayObservedOccupancy: seedRetainedOccupancy,
                ActivationRevision: _activationRevision);
        }
    }

    internal Task CompleteProjectSourceUpdateAsync(
        ReconciledSourcesWork work,
        bool publishSnapshot,
        bool applyInterlockingOccupancy = true)
    {
        ArgumentNullException.ThrowIfNull(work);

        var startPublishing = work.StartPublishing;
        try
        {
            DisposeSourcesIsolated(work.ToDispose);

            lock (_sync)
            {
                _holdingForActivation = false;
                var pendingJourneyHandler = _pendingActivationJourneyHandler;
                _pendingActivationJourneyHandler = null;
                if (applyInterlockingOccupancy && !_disposed)
                {
                    if (pendingJourneyHandler is not null)
                    {
                        _journeyFeedbackHandler = pendingJourneyHandler;
                    }

                    while (_heldActivationObservations.TryDequeue(out var held))
                    {
                        if (!IsPendingObservationCurrentLocked(
                                held.Registration,
                                held.Observation,
                                held.InputRevision,
                                held.VehicleBindingRevision))
                        {
                            continue;
                        }

                        if (!_initialized)
                        {
                            if (!_loadFailed)
                            {
                                _feedbackBeforeLoad.Enqueue(held);
                            }
                            else
                            {
                                var guard = new ObservationGuard(held.Observation.InPort, _generation, held.InputRevision);
                                EnqueueObservationBusEventLocked(
                                    CreateReceivedEvent(held.Observation, held.Observation.InPort),
                                    guard,
                                    held.Registration);
                            }
                        }
                        else
                        {
                            AcceptObservationLocked(
                                held.Observation,
                                held.ReceivedAtUtc,
                                held.Registration,
                                skipBusEventDispatch: held.BusEventDispatchedAtIntake);
                        }
                    }

                    if (!_publishingCounts && _pendingCounts.Count > 0)
                    {
                        _publishingCounts = true;
                        startPublishing = true;
                    }
                }
                else
                {
                    _heldActivationObservations.Clear();
                }
            }

            if (applyInterlockingOccupancy)
            {
                foreach (var z21Source in work.ToSeedOccupancy)
                {
                    z21Source.SeedInitialOccupancy();
                }

                if (work.ReplayObservedOccupancy)
                {
                    lock (_sync)
                    {
                        if (!_disposed)
                        {
                            var observedPorts = _occupiedMappingsByPort.Keys
                                .Union(_clearMappingsByPort.Keys)
                                .Order()
                                .ToArray();
                            foreach (var inPort in observedPorts)
                            {
                                EnqueueReconciledPortOccupancyLocked(inPort, enqueueBusDispatch: null);
                            }

                            if (!_publishingCounts && _pendingCounts.Count > 0)
                            {
                                _publishingCounts = true;
                                startPublishing = true;
                            }
                        }
                    }
                }
            }
        }
        finally
        {
            if (startPublishing)
            {
                PublishPendingCounts();
            }
        }

        if (publishSnapshot && work.Changed)
        {
            PublishSnapshotChanged();
        }

        return Task.CompletedTask;
    }

    private void QuarantineFailedBindingUpdateLocked(
        int entryIndex,
        ActiveSourceRegistration entry,
        List<IFeedbackSource> toDispose,
        Exception ex)
    {
        entry.IsDetached = true;
        UnsubscribeSource(entry);
        toDispose.Add(entry.Source);
        InvalidateSourceOccupancyLocked(entry.ContributorKey, entry.EnqueueBusDispatch);

        var displayName = string.IsNullOrWhiteSpace(entry.Source.CurrentHealth.DisplayName)
            ? entry.SourceInstanceId
            : entry.Source.CurrentHealth.DisplayName;
        var health = new FeedbackSourceHealth(
            displayName,
            FeedbackSourceConnectionState.Faulted,
            "feedback.provider_binding_update_failed",
            ex.Message);
        var replacementPlan = new FeedbackSourceBindingPlan(
            entry.SourceInstanceId,
            displayName,
            entry.ConfiguredSourceType,
            $"{entry.ConfigFingerprint}#binding-fault",
            [],
            () => new NullFeedbackSource(entry.SourceInstanceId, displayName, entry.ConfiguredSourceType, health),
            entry.PortMappings,
            EnqueueBusDispatch: null,
            OccupancyContributorKey: entry.ContributorKey,
            ConfigurationFault: health);
        _activeSources[entryIndex] = AttachSourceLocked(CreateSourceIsolated(replacementPlan), replacementPlan);
    }

    internal sealed record ReconciledSourcesWork(
        List<IFeedbackSource> ToDispose,
        List<Z21OccupancyFeedbackSource> ToSeedOccupancy,
        bool Changed,
        bool StartPublishing,
        bool ReplayObservedOccupancy = false,
        long ActivationRevision = 1);

    /// <summary>
    /// Returns live health and fault snapshots for all active feedback sources in deterministic order.
    /// </summary>
    public IReadOnlyList<FeedbackSourceStatusSnapshot> GetSourceStatuses()
    {
        lock (_sync)
        {
            return GetSourceStatusesLocked();
        }
    }

    internal CounterRuntimeDataSnapshot GetRuntimeDataSnapshot()
    {
        lock (_sync)
        {
            return new CounterRuntimeDataSnapshot(
                _counterProjectId,
                _configuredProjectId,
                _switchingProject,
                Array.AsReadOnly(_counters.Values.OrderBy(counter => counter.InPort).ToArray()),
                _persistenceError,
                GetSourceStatusesLocked());
        }
    }

    private System.Collections.ObjectModel.ReadOnlyCollection<FeedbackSourceStatusSnapshot> GetSourceStatusesLocked() =>
        Array.AsReadOnly(_activeSources
            .Select(entry =>
            {
                var health = entry.Source.CurrentHealth;
                var effectiveHealth = entry.ConfigurationFault ?? health;
                return new FeedbackSourceStatusSnapshot(
                    entry.SourceInstanceId,
                    effectiveHealth.DisplayName,
                    entry.Source.SourceType,
                    effectiveHealth.State,
                    effectiveHealth.ErrorCode,
                    effectiveHealth.ErrorMessage);
            })
            .ToArray());

    internal sealed record CounterRuntimeDataSnapshot(
        Guid? CounterProjectId,
        Guid? ConfiguredProjectId,
        bool IsSwitchingProject,
        IReadOnlyList<InPortCounterSnapshot> Counters,
        string? PersistenceError,
        IReadOnlyList<FeedbackSourceStatusSnapshot> SourceStatuses);

    private (
        List<IFeedbackSource> ToDispose,
        List<(IFeedbackSource Source, IReadOnlyList<FeedbackVehicleBinding> Bindings)> ToUpdateBindings,
        List<Z21OccupancyFeedbackSource> ToSeedOccupancy,
        bool Changed) ReconcileSourcesLocked(Project? project, bool seedRetainedOccupancy = false)
    {
        var plans = _sourceComposer.Compose(project);
        var toDispose = new List<IFeedbackSource>();
        var toUpdateBindings = new List<(IFeedbackSource Source, IReadOnlyList<FeedbackVehicleBinding> Bindings)>();
        var toSeedOccupancy = new List<Z21OccupancyFeedbackSource>();

        var isProjectSwitch = project is not null
            && _configuredProjectId is { } previousProjectId
            && previousProjectId != project.Id;

        var oldContributorsByPort = _configuredOccupancyContributorsByPort.ToDictionary(
            pair => pair.Key,
            pair => new HashSet<OccupancyContributor>(pair.Value));
        var observedPorts = _occupiedMappingsByPort.Keys.Union(_clearMappingsByPort.Keys).ToHashSet();

        if (isProjectSwitch)
        {
            toDispose.AddRange(DetachAllSourcesLocked());
            _configuredOccupancyContributorsByPort.Clear();
            _occupiedMappingsByPort.Clear();
            _clearMappingsByPort.Clear();
            _nonQueuedOccupancySeqByPort.Clear();
            _queuedOccupancySeqByPort.Clear();
            _recentZ21CorrelationOrder.Clear();
            _recentZ21Correlations.Clear();
            _occupancyEpoch++;
            if (_projectStoreFactory is null && _store is null)
            {
                // Preserve numeric Count on standalone InMemory hosts unless explicitly reset
                // (see CountersSurviveProjectActivationAndResetOnlyExplicitly), while isolating
                // timestamps and modular source/vehicle metadata so A never leaks into B or suppresses
                // B's first activation through the timer filter.
                foreach (var inPort in _counters.Keys.ToArray())
                {
                    var currentCount = _counters[inPort].Count;
                    _counters[inPort] = new InPortCounterSnapshot(inPort, currentCount, null, null);
                    _inputRevisions[inPort] = _inputRevisions.GetValueOrDefault(inPort) + 1;
                }

                _generation++;
            }
        }

        var existingByKey = _activeSources.ToDictionary(
            entry => (entry.SourceInstanceId, entry.ConfigFingerprint),
            entry => entry);
        var retainedKeys = new HashSet<(string SourceInstanceId, string ConfigFingerprint)>();
        var nextEntries = new List<ActiveSourceRegistration>(plans.Count);
        var changed = toDispose.Count > 0;

        foreach (var plan in plans)
        {
            var key = (plan.SourceInstanceId, plan.ConfigFingerprint);
            if (!isProjectSwitch && existingByKey.TryGetValue(key, out var existing) && retainedKeys.Add(key))
            {
                existing.PortMappings = plan.PortMappings;
                existing.ConfigurationFault = plan.ConfigurationFault;

                nextEntries.Add(existing);
                toUpdateBindings.Add((existing.Source, plan.VehicleBindings));
                if (seedRetainedOccupancy && existing.Source is Z21OccupancyFeedbackSource retainedZ21)
                {
                    toSeedOccupancy.Add(retainedZ21);
                }

                continue;
            }

            var source = CreateSourceIsolated(plan);
            var entry = AttachSourceLocked(source, plan);
            if (source is Z21OccupancyFeedbackSource z21Source)
            {
                toSeedOccupancy.Add(z21Source);
            }

            nextEntries.Add(entry);
            changed = true;
        }

        var nextBindingsFingerprint = ComputeVehicleBindingsFingerprint(
            plans.Count > 0 ? plans[0].VehicleBindings : []);
        if (!isProjectSwitch
            && project is not null
            && _configuredProjectId == project.Id
            && _lastVehicleBindingsFingerprint is not null
            && !string.Equals(_lastVehicleBindingsFingerprint, nextBindingsFingerprint, StringComparison.Ordinal))
        {
            _vehicleBindingRevision++;
        }

        _lastVehicleBindingsFingerprint = nextBindingsFingerprint;

        var retiredObservedPorts = new HashSet<uint>();
        var remappedInPorts = new HashSet<uint>();
        foreach (var existing in _activeSources)
        {
            var key = (existing.SourceInstanceId, existing.ConfigFingerprint);
            if (!retainedKeys.Contains(key))
            {
                existing.IsDetached = true;
                UnsubscribeSource(existing);
                toDispose.Add(existing.Source);
                if (existing.PortMappings is not null)
                {
                    foreach (var mapping in existing.PortMappings)
                    {
                        if (mapping is not null && mapping.InPort > 0)
                        {
                            remappedInPorts.Add(mapping.InPort);
                        }
                    }
                }

                foreach (var inPort in observedPorts)
                {
                    var hadOccupied = _occupiedMappingsByPort.TryGetValue(inPort, out var occSet)
                        && occSet.Any(c => string.Equals(c.SourceInstanceId, existing.ContributorKey, StringComparison.Ordinal));
                    var hadClear = _clearMappingsByPort.TryGetValue(inPort, out var clearSet)
                        && clearSet.Any(c => string.Equals(c.SourceInstanceId, existing.ContributorKey, StringComparison.Ordinal));
                    if (hadOccupied || hadClear)
                    {
                        retiredObservedPorts.Add(inPort);
                    }

                    RemoveSourceContributors(_occupiedMappingsByPort, inPort, existing.ContributorKey);
                    RemoveSourceContributors(_clearMappingsByPort, inPort, existing.ContributorKey);
                }

                changed = true;
            }
        }

        foreach (var next in nextEntries)
        {
            var key = (next.SourceInstanceId, next.ConfigFingerprint);
            if (!retainedKeys.Contains(key) && next.PortMappings is not null)
            {
                foreach (var mapping in next.PortMappings)
                {
                    if (mapping is not null && mapping.InPort > 0)
                    {
                        remappedInPorts.Add(mapping.InPort);
                    }
                }
            }
        }

        foreach (var inPort in remappedInPorts)
        {
            _portMappingRevisions[inPort] = _portMappingRevisions.GetValueOrDefault(inPort) + 1;
        }

        _activeSources.Clear();
        _activeSources.AddRange(nextEntries);
        _configuredProjectId = project?.Id;

        // Rebuild configured occupancy contributors from the final active set so replaced or newly
        // added sources never race with retired entries sharing the same SourceInstanceId.
        // Failed occupancy/camera sources wrapped in NullFeedbackSource retain their configured
        // ports so healthy sibling detectors on shared InPorts cannot report Free unconfirmed.
        RebuildConfiguredOccupancyContributorsLocked();

        if (!seedRetainedOccupancy)
        {
            var portsToReconcile = (isProjectSwitch
                ? observedPorts
                : observedPorts
                    .Where(inPort =>
                        retiredObservedPorts.Contains(inPort)
                        || !ContributorSetsEqual(
                            oldContributorsByPort.GetValueOrDefault(inPort),
                            _configuredOccupancyContributorsByPort.GetValueOrDefault(inPort))))
                .Order()
                .ToHashSet();
            foreach (var inPort in portsToReconcile.Order())
            {
                EnqueueReconciledPortOccupancyLocked(inPort, enqueueBusDispatch: null);
            }
        }

        return (toDispose, toUpdateBindings, toSeedOccupancy, changed);
    }

    private IFeedbackSource CreateSourceIsolated(FeedbackSourceBindingPlan plan)
    {
        try
        {
            return plan.CreateSource();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogFeedbackProviderCreateFailed(_logger, ex, plan.SourceInstanceId);
            var health = new FeedbackSourceHealth(
                plan.DisplayName,
                FeedbackSourceConnectionState.Faulted,
                "feedback.provider_create_failed",
                ex.Message);
            return new NullFeedbackSource(plan.SourceInstanceId, plan.DisplayName, plan.SourceType, health);
        }
    }

    private ActiveSourceRegistration AttachSourceLocked(
        IFeedbackSource source,
        FeedbackSourceBindingPlan plan)
    {
        ActiveSourceRegistration? registration = null;
        void OnObservation(FeedbackRawObservation observation) => OnObservationProducedCore(registration!, observation);
        void OnOccupancy(FeedbackOccupancyChanged occupancy) => OnSourceOccupancyChangedCore(registration!, occupancy);
        void OnHealth(FeedbackSourceHealth health) => OnSourceHealthChanged(registration!, health);

        registration = new ActiveSourceRegistration(
            plan.SourceInstanceId,
            plan.OccupancyContributorKey ?? plan.SourceInstanceId,
            plan.ConfigFingerprint,
            plan.SourceType,
            source,
            plan.PortMappings,
            plan.EnqueueBusDispatch,
            OnObservation,
            OnOccupancy,
            OnHealth,
            plan.ConfigurationFault,
            source is SimulatedFeedbackSourceBase sim ? sim.CurrentBindingRevision : 0);

        source.ObservationProduced += OnObservation;
        source.OccupancyChanged += OnOccupancy;
        source.HealthChanged += OnHealth;

        return registration;
    }

    private List<IFeedbackSource> DetachAllSourcesLocked()
    {
        var disposedSources = new List<IFeedbackSource>(_activeSources.Count);
        foreach (var entry in _activeSources)
        {
            entry.IsDetached = true;
            UnsubscribeSource(entry);
            disposedSources.Add(entry.Source);
        }

        _activeSources.Clear();
        return disposedSources;
    }

    private static void UnsubscribeSource(ActiveSourceRegistration entry)
    {
        entry.Source.ObservationProduced -= entry.OnObservation;
        entry.Source.OccupancyChanged -= entry.OnOccupancy;
        entry.Source.HealthChanged -= entry.OnHealth;
    }

    private void OnSourceOccupancyChangedCore(ActiveSourceRegistration registration, FeedbackOccupancyChanged occupancy)
    {
        ArgumentNullException.ThrowIfNull(occupancy);

        bool startPublishing;
        lock (_sync)
        {
            if (_disposed
                || registration.IsDetached
                || (_projectStoreFactory is not null && _counterProjectId is null)
                || occupancy.InPort == 0
                || !_counters.ContainsKey(occupancy.InPort))
            {
                return;
            }

            var inPort = occupancy.InPort;
            if (!TryResolveOccupancyContributorLocked(registration, inPort, occupancy.TechnicalChannel, out var contributor))
            {
                LogAmbiguousOmittedChannel(_logger, registration.SourceInstanceId, inPort);
                return;
            }

            var correlationId = occupancy.CorrelationId == Guid.Empty ? Guid.NewGuid() : occupancy.CorrelationId;
            if (occupancy.SourceConnectionEpoch is { } connEpoch)
            {
                _z21ConnectionEpochByPort[inPort] = Math.Max(_z21ConnectionEpochByPort.GetValueOrDefault(inPort), connEpoch);
            }

            AddContributor(_configuredOccupancyContributorsByPort, inPort, contributor);

            var enqueue = registration.EnqueueBusDispatch;
            if (occupancy.IsOccupied)
            {
                RemoveContributor(_clearMappingsByPort, inPort, contributor);
                AddContributor(_occupiedMappingsByPort, inPort, contributor);
                if (_switchingProject)
                {
                    _pendingSwitchAbortReplayPorts.Add(inPort);
                    return;
                }

                if (_holdingForActivation)
                {
                    return;
                }

                var orderGuard = NextOccupancyOrderGuardLocked(inPort, isQueued: enqueue is not null);

                var sourceType = ResolveEffectiveSourceTypeLocked(inPort, registration.Source.SourceType);
                var isZ21Backed = IsPortZ21BackedLocked(inPort, registration.Source is Z21OccupancyFeedbackSource);
                var occupiedEvent = CreateStateChangedEventLocked(
                    inPort,
                    isActive: true,
                    correlationId,
                    sourceType: sourceType,
                    isZ21Backed: isZ21Backed);
                if (enqueue is null)
                {
                    _pendingCounts.Enqueue(new PendingPublication(
                        null,
                        occupiedEvent,
                        SourceRegistration: registration,
                        OccupancyGuard: orderGuard));
                }
                else if (!TryEnqueueQueuedBusDispatchLocked(enqueue, occupiedEvent, registration, observationGuard: null, orderGuard))
                {
                    EnqueueReconciledPortOccupancyLocked(inPort, enqueueBusDispatch: null);
                }
            }
            else
            {
                RemoveContributor(_occupiedMappingsByPort, inPort, contributor);
                AddContributor(_clearMappingsByPort, inPort, contributor);
                if (_switchingProject)
                {
                    _pendingSwitchAbortReplayPorts.Add(inPort);
                    return;
                }

                if (_holdingForActivation)
                {
                    return;
                }

                if (_occupiedMappingsByPort.TryGetValue(inPort, out var activeContributors) && activeContributors.Count > 0)
                {
                    return;
                }

                var orderGuard = NextOccupancyOrderGuardLocked(inPort, isQueued: enqueue is not null);

                var allConfiguredClear = _configuredOccupancyContributorsByPort.TryGetValue(inPort, out var configured)
                    && _clearMappingsByPort.TryGetValue(inPort, out var clearSet)
                    && configured.IsSubsetOf(clearSet);
                var sourceType = ResolveEffectiveSourceTypeLocked(inPort, registration.Source.SourceType);
                var isZ21Backed = IsPortZ21BackedLocked(inPort, registration.Source is Z21OccupancyFeedbackSource);
                var clearEvent = CreateStateChangedEventLocked(
                    inPort,
                    isActive: false,
                    correlationId,
                    isInvalidated: !allConfiguredClear,
                    sourceType: sourceType,
                    isZ21Backed: isZ21Backed);
                if (enqueue is null)
                {
                    _pendingCounts.Enqueue(new PendingPublication(
                        null,
                        clearEvent,
                        SourceRegistration: registration,
                        OccupancyGuard: orderGuard));
                }
                else if (!TryEnqueueQueuedBusDispatchLocked(enqueue, clearEvent, registration, observationGuard: null, orderGuard))
                {
                    EnqueueReconciledPortOccupancyLocked(inPort, enqueueBusDispatch: null);
                }
            }

            startPublishing = !_publishingCounts && _pendingCounts.Count > 0;
            if (startPublishing)
            {
                _publishingCounts = true;
            }
        }

        if (startPublishing)
        {
            PublishPendingCounts();
        }
    }

    private void OnSourceHealthChanged(ActiveSourceRegistration registration, FeedbackSourceHealth health)
    {
        bool startPublishing;
        lock (_sync)
        {
            if (_disposed || registration.IsDetached)
            {
                return;
            }

            if (health.State != FeedbackSourceConnectionState.Connected)
            {
                InvalidateSourceOccupancyLocked(registration.ContributorKey, registration.EnqueueBusDispatch);
            }

            startPublishing = !_publishingCounts && _pendingCounts.Count > 0;
            if (startPublishing)
            {
                _publishingCounts = true;
            }
        }

        if (startPublishing)
        {
            PublishPendingCounts();
        }

        PublishSnapshotChanged();
    }

    private void DisposeSourcesIsolated(IEnumerable<IFeedbackSource> sources)
    {
        foreach (var source in sources)
        {
            try
            {
                source.Dispose();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LogFeedbackProviderLifecycleFailed(_logger, ex, source.SourceInstanceId, "dispose");
            }
        }
    }

    private void InvalidateSourceOccupancyLocked(string sourceInstanceId, Func<Action, bool>? enqueueBusDispatch)
    {
        var affectedPorts = CollectSourcePorts(sourceInstanceId, includeConfigured: false);
        foreach (var inPort in affectedPorts)
        {
            RemoveSourceContributors(_occupiedMappingsByPort, inPort, sourceInstanceId);
            RemoveSourceContributors(_clearMappingsByPort, inPort, sourceInstanceId);
            if (_switchingProject)
            {
                _pendingSwitchAbortReplayPorts.Add(inPort);
                continue;
            }

            if (_holdingForActivation)
            {
                continue;
            }

            EnqueueReconciledPortOccupancyLocked(inPort, enqueueBusDispatch);
        }
    }

    private uint[] CollectSourcePorts(string sourceInstanceId, bool includeConfigured)
    {
        var affectedPorts = new HashSet<uint>();
        CollectMatchingPorts(_occupiedMappingsByPort, sourceInstanceId, affectedPorts);
        CollectMatchingPorts(_clearMappingsByPort, sourceInstanceId, affectedPorts);
        if (includeConfigured)
        {
            CollectMatchingPorts(_configuredOccupancyContributorsByPort, sourceInstanceId, affectedPorts);
        }

        return [.. affectedPorts.Order()];
    }

    private void EnqueueReconciledPortOccupancyLocked(
        uint inPort,
        Func<Action, bool>? enqueueBusDispatch,
        bool allowRemovedPortInvalidation = false)
    {
        if (inPort > int.MaxValue)
        {
            return;
        }

        if (!_counters.ContainsKey(inPort))
        {
            if (!allowRemovedPortInvalidation)
            {
                return;
            }

            var removedEvent = CreateStateChangedEventLocked(
                inPort,
                isActive: false,
                Guid.NewGuid(),
                isInvalidated: true);
            var removedGuard = NextOccupancyOrderGuardLocked(inPort, isQueued: enqueueBusDispatch is not null);
            if (enqueueBusDispatch is not null
                && TryEnqueueQueuedBusDispatchLocked(enqueueBusDispatch, removedEvent, sourceRegistration: null, observationGuard: null, removedGuard))
            {
                return;
            }

            var removedFallbackGuard = enqueueBusDispatch is null
                ? removedGuard
                : NextOccupancyOrderGuardLocked(inPort, isQueued: false);
            _pendingCounts.Enqueue(new PendingPublication(null, removedEvent, OccupancyGuard: removedFallbackGuard));
            return;
        }

        var orderGuard = NextOccupancyOrderGuardLocked(inPort, isQueued: enqueueBusDispatch is not null);

        FeedbackStateChangedEvent reconciledEvent;
        if (_occupiedMappingsByPort.TryGetValue(inPort, out var remainingOccupied) && remainingOccupied.Count > 0)
        {
            var occType = ResolveEffectiveSourceTypeLocked(inPort, FeedbackSourceType.Occupancy);
            var isZ21Backed = IsPortZ21BackedLocked(inPort, fallback: false);
            reconciledEvent = CreateStateChangedEventLocked(
                inPort,
                isActive: true,
                Guid.NewGuid(),
                sourceType: occType,
                isZ21Backed: isZ21Backed);
        }
        else
        {
            var allRemainingConfiguredClear = _configuredOccupancyContributorsByPort.TryGetValue(inPort, out var configured)
                && configured.Count > 0
                && _clearMappingsByPort.TryGetValue(inPort, out var remainingClear)
                && configured.IsSubsetOf(remainingClear);

            var clearType = ResolveEffectiveSourceTypeLocked(inPort, FeedbackSourceType.Occupancy);
            var clearZ21Backed = IsPortZ21BackedLocked(inPort, fallback: false);
            reconciledEvent = CreateStateChangedEventLocked(
                inPort,
                isActive: false,
                Guid.NewGuid(),
                isInvalidated: !allRemainingConfiguredClear,
                sourceType: clearType,
                isZ21Backed: clearZ21Backed);
        }

        if (enqueueBusDispatch is not null
            && TryEnqueueQueuedBusDispatchLocked(enqueueBusDispatch, reconciledEvent, sourceRegistration: null, observationGuard: null, orderGuard))
        {
            return;
        }

        var fallbackGuard = enqueueBusDispatch is null
            ? orderGuard
            : NextOccupancyOrderGuardLocked(inPort, isQueued: false);
        _pendingCounts.Enqueue(new PendingPublication(null, reconciledEvent, OccupancyGuard: fallbackGuard));
    }

    private OccupancyOrderGuard NextOccupancyOrderGuardLocked(uint inPort, bool isQueued)
    {
        if (isQueued)
        {
            var queuedSequence = _queuedOccupancySeqByPort.GetValueOrDefault(inPort) + 1;
            _queuedOccupancySeqByPort[inPort] = queuedSequence;
            return new OccupancyOrderGuard(
                inPort,
                _occupancyEpoch,
                _nonQueuedOccupancySeqByPort.GetValueOrDefault(inPort),
                queuedSequence,
                IsQueued: true);
        }

        var nonQueuedSequence = _nonQueuedOccupancySeqByPort.GetValueOrDefault(inPort) + 1;
        _nonQueuedOccupancySeqByPort[inPort] = nonQueuedSequence;
        return new OccupancyOrderGuard(
            inPort,
            _occupancyEpoch,
            nonQueuedSequence,
            _queuedOccupancySeqByPort.GetValueOrDefault(inPort),
            IsQueued: false);
    }

    private static bool ContributorSetsEqual(
        HashSet<OccupancyContributor>? left,
        HashSet<OccupancyContributor>? right)
    {
        if (left is null || left.Count == 0)
        {
            return right is null || right.Count == 0;
        }

        return right is not null && left.SetEquals(right);
    }

    private FeedbackStateChangedEvent CreateStateChangedEventLocked(
        uint inPort,
        bool isActive,
        Guid correlationId,
        bool isInvalidated = false,
        FeedbackSourceType sourceType = FeedbackSourceType.Occupancy,
        bool isZ21Backed = true) =>
        new(
            checked((int)inPort),
            IsActive: isActive,
            correlationId,
            IsInvalidated: isInvalidated,
            SourceType: sourceType,
            IsZ21Backed: isZ21Backed,
            ProjectId: ResolveCurrentProjectIdLocked(),
            TransitionId: Guid.NewGuid(),
            ActivationRevision: _activationRevision,
            Z21ConnectionEpoch: isZ21Backed && _z21ConnectionEpochByPort.TryGetValue(inPort, out var z21ConnEpoch)
                ? z21ConnEpoch
                : null);

    private Guid? ResolveCurrentProjectIdLocked() =>
        _counterProjectId ?? _configuredProjectId;

    private void RebuildConfiguredOccupancyContributorsLocked()
    {
        _configuredOccupancyContributorsByPort.Clear();
        foreach (var entry in _activeSources)
        {
            var participatesInOccupancy = entry.Source.Capabilities.SupportsOccupancyState
                || (entry.Source is NullFeedbackSource && entry.ConfiguredSourceType != FeedbackSourceType.Rfid);
            if (!participatesInOccupancy || entry.PortMappings is null)
            {
                continue;
            }

            foreach (var mapping in entry.PortMappings)
            {
                if (mapping is not null && mapping.InPort > 0)
                {
                    AddContributor(
                        _configuredOccupancyContributorsByPort,
                        mapping.InPort,
                        CreateContributor(entry.ContributorKey, NormalizeSourceChannel(entry.Source, mapping.TechnicalChannel)));
                }
            }
        }
    }

    private static bool TryResolveOccupancyContributorLocked(
        ActiveSourceRegistration registration,
        uint inPort,
        string? rawChannel,
        out OccupancyContributor contributor)
    {
        if (!string.IsNullOrWhiteSpace(rawChannel))
        {
            contributor = CreateContributor(
                registration.ContributorKey,
                NormalizeSourceChannel(registration.Source, rawChannel));
            return true;
        }

        if (registration.PortMappings is null)
        {
            contributor = CreateContributor(registration.ContributorKey, string.Empty);
            return true;
        }

        var matchingChannels = registration.PortMappings
            .Where(mapping => mapping is not null && mapping.InPort == inPort)
            .Select(mapping => NormalizeSourceChannel(registration.Source, mapping.TechnicalChannel))
            .Where(channel => !string.IsNullOrWhiteSpace(channel))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (matchingChannels.Length == 1)
        {
            contributor = CreateContributor(registration.ContributorKey, matchingChannels[0]);
            return true;
        }

        if (matchingChannels.Length > 1)
        {
            contributor = default;
            return false;
        }

        contributor = CreateContributor(registration.ContributorKey, string.Empty);
        return true;
    }

    private static string? NormalizeSourceChannel(IFeedbackSource source, string? technicalChannel) =>
        source is Z21OccupancyFeedbackSource
            ? Z21OccupancyFeedbackSource.NormalizeChannelKey(technicalChannel)
            : technicalChannel;

    private bool IsPortZ21BackedLocked(uint inPort, bool fallback)
    {
        IEnumerable<OccupancyContributor> active = [];
        if (_occupiedMappingsByPort.TryGetValue(inPort, out var occ) && occ.Count > 0)
        {
            active = occ;
        }
        else if (_clearMappingsByPort.TryGetValue(inPort, out var clr) && clr.Count > 0)
        {
            active = clr;
        }
        else if (_configuredOccupancyContributorsByPort.TryGetValue(inPort, out var cfg) && cfg.Count > 0)
        {
            active = cfg;
        }
        else
        {
            return fallback;
        }

        var foundAny = false;
        foreach (var contributor in active)
        {
            var entry = _activeSources.FirstOrDefault(e =>
                string.Equals(e.ContributorKey, contributor.SourceInstanceId, StringComparison.Ordinal));
            if (entry is null)
            {
                continue;
            }

            foundAny = true;
            if (entry.Source is Z21OccupancyFeedbackSource)
            {
                return true;
            }
        }

        return foundAny ? false : fallback;
    }

    private FeedbackSourceType ResolveEffectiveSourceTypeLocked(uint inPort, FeedbackSourceType fallback)
    {
        IEnumerable<OccupancyContributor> active = [];
        if (_occupiedMappingsByPort.TryGetValue(inPort, out var occ) && occ.Count > 0)
        {
            active = occ;
        }
        else if (_clearMappingsByPort.TryGetValue(inPort, out var clr) && clr.Count > 0)
        {
            active = clr;
        }
        else if (_configuredOccupancyContributorsByPort.TryGetValue(inPort, out var cfg) && cfg.Count > 0)
        {
            active = cfg;
        }

        FeedbackSourceType? resolved = null;
        foreach (var contributor in active)
        {
            var sourceType = _activeSources
                .FirstOrDefault(e => string.Equals(e.ContributorKey, contributor.SourceInstanceId, StringComparison.Ordinal))
                ?.Source.SourceType;
            if (sourceType == FeedbackSourceType.Occupancy)
            {
                return FeedbackSourceType.Occupancy;
            }

            resolved ??= sourceType;
        }

        return resolved ?? fallback;
    }

    private static void CollectMatchingPorts(
        Dictionary<uint, HashSet<OccupancyContributor>> map,
        string sourceInstanceId,
        HashSet<uint> target)
    {
        foreach (var (inPort, contributors) in map)
        {
            if (contributors.Any(c => string.Equals(c.SourceInstanceId, sourceInstanceId, StringComparison.Ordinal)))
            {
                target.Add(inPort);
            }
        }
    }

    private static OccupancyContributor CreateContributor(string sourceInstanceId, string? channel) =>
        new(sourceInstanceId, channel?.Trim().ToUpperInvariant() ?? string.Empty);

    private static void AddContributor(
        Dictionary<uint, HashSet<OccupancyContributor>> map,
        uint inPort,
        OccupancyContributor contributor)
    {
        if (!map.TryGetValue(inPort, out var set))
        {
            set = [];
            map[inPort] = set;
        }

        set.Add(contributor);
    }

    private static void RemoveContributor(
        Dictionary<uint, HashSet<OccupancyContributor>> map,
        uint inPort,
        OccupancyContributor contributor)
    {
        if (!map.TryGetValue(inPort, out var set))
        {
            return;
        }

        set.Remove(contributor);
        if (set.Count == 0)
        {
            map.Remove(inPort);
        }
    }

    private static void RemoveSourceContributors(
        Dictionary<uint, HashSet<OccupancyContributor>> map,
        uint inPort,
        string sourceInstanceId)
    {
        if (!map.TryGetValue(inPort, out var set))
        {
            return;
        }

        set.RemoveWhere(c => string.Equals(c.SourceInstanceId, sourceInstanceId, StringComparison.Ordinal));
        if (set.Count == 0)
        {
            map.Remove(inPort);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to initialize feedback source '{SourceInstanceId}'")]
    private static partial void LogFeedbackProviderCreateFailed(ILogger logger, Exception exception, string sourceInstanceId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Feedback source '{SourceInstanceId}' failed during {Operation}")]
    private static partial void LogFeedbackProviderLifecycleFailed(ILogger logger, Exception exception, string sourceInstanceId, string operation);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ignored occupancy update from source '{SourceInstanceId}' for InPort {InPort}: omitted channel is ambiguous across multiple configured channels")]
    private static partial void LogAmbiguousOmittedChannel(ILogger logger, string sourceInstanceId, uint inPort);

    private readonly record struct OccupancyContributor(string SourceInstanceId, string ChannelKey);

    private void RefreshDefaultZ21PortMappingsLocked()
    {
        var defaultEntry = _activeSources.FirstOrDefault(entry =>
            entry.Source is Z21OccupancyFeedbackSource
            && string.Equals(entry.SourceInstanceId, Z21OccupancyFeedbackSource.DefaultSourceInstanceId, StringComparison.Ordinal));
        if (defaultEntry is null)
        {
            return;
        }

        var count = Math.Max(0, _settings.Counter.CountOfFeedbackPoints);
        var refreshed = new List<FeedbackPortMapping>(count);
        for (uint inPort = 1; inPort <= count; inPort++)
        {
            refreshed.Add(new FeedbackPortMapping
            {
                TechnicalChannel = inPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
                InPort = inPort,
                AllowSharedInPort = false
            });
        }

        defaultEntry.PortMappings = refreshed;
    }

    private static string ComputeVehicleBindingsFingerprint(IReadOnlyList<FeedbackVehicleBinding> bindings)
    {
        if (bindings.Count == 0)
        {
            return string.Empty;
        }

        var builder = new System.Text.StringBuilder();
        foreach (var binding in bindings
                     .OrderBy(b => b.SourceType)
                     .ThenBy(b => b.RawIdentifier, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(b => b.LocomotiveId))
        {
            builder.Append(binding.SourceType is { } st ? (int)st : -1).Append('|')
                .Append(binding.RawIdentifier?.Length ?? 0).Append(':').Append(binding.RawIdentifier).Append('|')
                .Append(binding.LocomotiveId.ToString("N")).Append(';');
        }

        return builder.ToString();
    }

    private sealed class ActiveSourceRegistration(
        string sourceInstanceId,
        string contributorKey,
        string configFingerprint,
        FeedbackSourceType configuredSourceType,
        IFeedbackSource source,
        IReadOnlyList<FeedbackPortMapping>? portMappings,
        Func<Action, bool>? enqueueBusDispatch,
        Action<FeedbackRawObservation> onObservation,
        Action<FeedbackOccupancyChanged> onOccupancy,
        Action<FeedbackSourceHealth> onHealth,
        FeedbackSourceHealth? configurationFault,
        long expectedBindingRevision)
    {
        public string SourceInstanceId { get; } = sourceInstanceId;
        public string ContributorKey { get; } = contributorKey;
        public string ConfigFingerprint { get; } = configFingerprint;
        public FeedbackSourceType ConfiguredSourceType { get; } = configuredSourceType;
        public IFeedbackSource Source { get; } = source;
        public IReadOnlyList<FeedbackPortMapping>? PortMappings { get; set; } = portMappings;
        public Func<Action, bool>? EnqueueBusDispatch { get; } = enqueueBusDispatch;
        public Action<FeedbackRawObservation> OnObservation { get; } = onObservation;
        public Action<FeedbackOccupancyChanged> OnOccupancy { get; } = onOccupancy;
        public Action<FeedbackSourceHealth> OnHealth { get; } = onHealth;
        public FeedbackSourceHealth? ConfigurationFault { get; set; } = configurationFault;
        public long ExpectedBindingRevision { get; set; } = expectedBindingRevision;
        public bool IsDetached { get; set; }
    }
}
