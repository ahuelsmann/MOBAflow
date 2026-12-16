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
    private readonly Dictionary<uint, HashSet<(string SourceInstanceId, string TechnicalChannel)>> _occupiedMappingsByPort = [];
    private readonly Dictionary<uint, HashSet<(string SourceInstanceId, string TechnicalChannel)>> _clearMappingsByPort = [];
    private Guid? _counterProjectId;
    private Guid? _configuredProjectId;
    private bool _switchingProject;

    /// <summary>
    /// Flushes the previous mobile project's counts and restores the selected project's own store.
    /// Hosts with one counter service per runtime need no switch and retain their existing store.
    /// The owning runtime serializes project activation and closes the previous connection first.
    /// </summary>
    public async Task SelectProjectAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        if (_projectStoreFactory is null || _counterProjectId == projectId) return;
        cancellationToken.ThrowIfCancellationRequested();
        Task<bool>? previousLoad;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _switchingProject = true;
            previousLoad = _loadTask;
        }

        List<IFeedbackSource> sourcesToDispose = [];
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
            lock (_sync)
            {
                sourcesToDispose = DetachAllSourcesLocked();
                _configuredProjectId = null;
                _occupiedMappingsByPort.Clear();
                _clearMappingsByPort.Clear();
                _store = store;
                _counterProjectId = projectId;
                _initialized = false;
                _loadFailed = false;
                _loadTask = null;
                _persistenceError = null;
                _counters.Clear();
                _inputRevisions.Clear();
                _pendingCounts.Clear();
                _feedbackBeforeLoad.Clear();
                _generation++;
                ReconcileInputsLocked();
                // Old store drain is finished and the new project store is active; allow pre-load
                // feedback buffering while TryInitializeAsync loads the new project's saved counts.
                _switchingProject = false;
            }

            foreach (var source in sourcesToDispose)
            {
                source.Dispose();
            }

            // The store swap is committed. Finish its load so the runtime can activate the same project,
            // even if this caller cancels; cancellation remains honored before the swap.
            await TryInitializeAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            lock (_sync) { _switchingProject = false; }
        }
    }

    /// <summary>
    /// Reconciles active feedback sources for <paramref name="project"/> in place by
    /// <c>(SourceInstanceId, ConfigFingerprint)</c>, retaining unchanged sources across routine edits.
    /// </summary>
    public Task ConfigureProjectSourcesAsync(Project project, CancellationToken cancellationToken = default) =>
        ConfigureProjectSourcesAsync(project, publishSnapshot: true, cancellationToken);

    internal Task ConfigureProjectSourcesAsync(Project project, bool publishSnapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        cancellationToken.ThrowIfCancellationRequested();

        List<IFeedbackSource> toDispose;
        List<(IFeedbackSource Source, IReadOnlyList<FeedbackVehicleBinding> Bindings)> toUpdateBindings;
        bool changed;
        bool startPublishing;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            (toDispose, toUpdateBindings, changed) = ReconcileSourcesLocked(project);
            startPublishing = !_publishingCounts && _pendingCounts.Count > 0;
            if (startPublishing)
            {
                _publishingCounts = true;
            }
        }

        foreach (var source in toDispose)
        {
            source.Dispose();
        }

        foreach (var (source, bindings) in toUpdateBindings)
        {
            source.UpdateVehicleBindings(bindings);
        }

        if (startPublishing)
        {
            PublishPendingCounts();
        }

        if (publishSnapshot && changed)
        {
            PublishSnapshotChanged();
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Returns live health and fault snapshots for all active feedback sources in deterministic order.
    /// </summary>
    public IReadOnlyList<FeedbackSourceStatusSnapshot> GetSourceStatuses()
    {
        lock (_sync)
        {
            return Array.AsReadOnly(_activeSources
                .Select(entry =>
                {
                    var health = entry.Source.CurrentHealth;
                    return new FeedbackSourceStatusSnapshot(
                        entry.SourceInstanceId,
                        health.DisplayName,
                        entry.Source.SourceType,
                        health.State,
                        health.ErrorCode,
                        health.ErrorMessage);
                })
                .ToArray());
        }
    }

    private (
        List<IFeedbackSource> ToDispose,
        List<(IFeedbackSource Source, IReadOnlyList<FeedbackVehicleBinding> Bindings)> ToUpdateBindings,
        bool Changed) ReconcileSourcesLocked(Project? project)
    {
        var plans = _sourceComposer.Compose(project);
        var toDispose = new List<IFeedbackSource>();
        var toUpdateBindings = new List<(IFeedbackSource Source, IReadOnlyList<FeedbackVehicleBinding> Bindings)>();

        var isProjectSwitch = project is not null
            && _configuredProjectId is { } previousProjectId
            && previousProjectId != project.Id;

        if (isProjectSwitch)
        {
            toDispose.AddRange(DetachAllSourcesLocked());
            _occupiedMappingsByPort.Clear();
            _clearMappingsByPort.Clear();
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
                nextEntries.Add(existing);
                toUpdateBindings.Add((existing.Source, plan.VehicleBindings));
                continue;
            }

            var source = CreateSourceIsolated(plan);
            var entry = AttachSourceLocked(source, plan.SourceInstanceId, plan.ConfigFingerprint);
            nextEntries.Add(entry);
            changed = true;
        }

        foreach (var existing in _activeSources)
        {
            var key = (existing.SourceInstanceId, existing.ConfigFingerprint);
            if (!retainedKeys.Contains(key))
            {
                existing.IsDetached = true;
                UnsubscribeSource(existing);
                toDispose.Add(existing.Source);
                InvalidateSourceOccupancyLocked(existing.SourceInstanceId);
                changed = true;
            }
        }

        _activeSources.Clear();
        _activeSources.AddRange(nextEntries);
        _configuredProjectId = project?.Id;
        return (toDispose, toUpdateBindings, changed);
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
        string sourceInstanceId,
        string configFingerprint)
    {
        ActiveSourceRegistration? registration = null;
        void OnObservation(FeedbackRawObservation observation) => OnObservationProducedCore(registration!, observation);
        void OnOccupancy(FeedbackOccupancyChanged occupancy) => OnSourceOccupancyChangedCore(registration!, occupancy);
        void OnHealth(FeedbackSourceHealth health) => OnSourceHealthChanged(registration!, health);

        registration = new ActiveSourceRegistration(
            sourceInstanceId,
            configFingerprint,
            source,
            OnObservation,
            OnOccupancy,
            OnHealth);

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
                || _switchingProject
                || registration.IsDetached
                || (_projectStoreFactory is not null && _counterProjectId is null)
                || occupancy.InPort == 0
                || !_counters.ContainsKey(occupancy.InPort))
            {
                return;
            }

            var inPort = occupancy.InPort;
            var contributor = (occupancy.SourceInstanceId, occupancy.TechnicalChannel?.Trim() ?? string.Empty);
            var correlationId = occupancy.CorrelationId == Guid.Empty ? Guid.NewGuid() : occupancy.CorrelationId;

            if (occupancy.IsOccupied)
            {
                RemoveContributor(_clearMappingsByPort, inPort, contributor);
                AddContributor(_occupiedMappingsByPort, inPort, contributor);
                _pendingCounts.Enqueue(new PendingPublication(
                    null,
                    new FeedbackStateChangedEvent(checked((int)inPort), IsActive: true, correlationId)));
            }
            else
            {
                RemoveContributor(_occupiedMappingsByPort, inPort, contributor);
                AddContributor(_clearMappingsByPort, inPort, contributor);
                if (_occupiedMappingsByPort.TryGetValue(inPort, out var activeContributors) && activeContributors.Count > 0)
                {
                    return;
                }

                _pendingCounts.Enqueue(new PendingPublication(
                    null,
                    new FeedbackStateChangedEvent(checked((int)inPort), IsActive: false, correlationId)));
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

            if (health.State is FeedbackSourceConnectionState.Disconnected or FeedbackSourceConnectionState.Faulted)
            {
                InvalidateSourceOccupancyLocked(registration.SourceInstanceId);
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

    private void InvalidateSourceOccupancyLocked(string sourceInstanceId)
    {
        var affectedPorts = new HashSet<uint>();
        foreach (var (inPort, contributors) in _occupiedMappingsByPort)
        {
            if (contributors.Any(c => string.Equals(c.SourceInstanceId, sourceInstanceId, StringComparison.Ordinal)))
            {
                affectedPorts.Add(inPort);
            }
        }

        foreach (var (inPort, contributors) in _clearMappingsByPort)
        {
            if (contributors.Any(c => string.Equals(c.SourceInstanceId, sourceInstanceId, StringComparison.Ordinal)))
            {
                affectedPorts.Add(inPort);
            }
        }

        foreach (var inPort in affectedPorts.Order())
        {
            RemoveSourceContributors(_occupiedMappingsByPort, inPort, sourceInstanceId);
            RemoveSourceContributors(_clearMappingsByPort, inPort, sourceInstanceId);

            if (!_counters.ContainsKey(inPort))
            {
                continue;
            }

            if (_occupiedMappingsByPort.TryGetValue(inPort, out var remainingOccupied) && remainingOccupied.Count > 0)
            {
                continue;
            }

            if (_clearMappingsByPort.TryGetValue(inPort, out var remainingClear) && remainingClear.Count > 0)
            {
                _pendingCounts.Enqueue(new PendingPublication(
                    null,
                    new FeedbackStateChangedEvent(checked((int)inPort), IsActive: false, Guid.NewGuid())));
                continue;
            }

            _pendingCounts.Enqueue(new PendingPublication(
                null,
                new FeedbackStateChangedEvent(checked((int)inPort), IsActive: false, Guid.NewGuid(), IsInvalidated: true)));
        }
    }

    private static void AddContributor(
        Dictionary<uint, HashSet<(string SourceInstanceId, string TechnicalChannel)>> map,
        uint inPort,
        (string SourceInstanceId, string TechnicalChannel) contributor)
    {
        if (!map.TryGetValue(inPort, out var set))
        {
            set = [];
            map[inPort] = set;
        }

        set.Add(contributor);
    }

    private static void RemoveContributor(
        Dictionary<uint, HashSet<(string SourceInstanceId, string TechnicalChannel)>> map,
        uint inPort,
        (string SourceInstanceId, string TechnicalChannel) contributor)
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
        Dictionary<uint, HashSet<(string SourceInstanceId, string TechnicalChannel)>> map,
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

    private sealed class ActiveSourceRegistration(
        string sourceInstanceId,
        string configFingerprint,
        IFeedbackSource source,
        Action<FeedbackRawObservation> onObservation,
        Action<FeedbackOccupancyChanged> onOccupancy,
        Action<FeedbackSourceHealth> onHealth)
    {
        public string SourceInstanceId { get; } = sourceInstanceId;
        public string ConfigFingerprint { get; } = configFingerprint;
        public IFeedbackSource Source { get; } = source;
        public Action<FeedbackRawObservation> OnObservation { get; } = onObservation;
        public Action<FeedbackOccupancyChanged> OnOccupancy { get; } = onOccupancy;
        public Action<FeedbackSourceHealth> OnHealth { get; } = onHealth;
        public bool IsDetached { get; set; }
    }
}
