// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Service;

using Common.Events;
using Contracts.Runtime;
using Domain;
using Feedback;
using Interface;
using Moba.Feedback.Base;

public sealed partial class InPortCounterService
{
    private readonly Func<Guid, IInPortCounterStore>? _projectStoreFactory;
    private readonly List<ActiveSourceRegistration> _activeSources = [];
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
        List<IFeedbackSource> sourcesToDispose;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _switchingProject = true;
            previousLoad = _loadTask;
            sourcesToDispose = DetachAllSourcesLocked();
            _configuredProjectId = null;
        }

        foreach (var source in sourcesToDispose)
        {
            source.Dispose();
        }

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
    public Task ConfigureProjectSourcesAsync(Project project, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        cancellationToken.ThrowIfCancellationRequested();

        List<IFeedbackSource> toDispose;
        List<(IFeedbackSource Source, IReadOnlyList<FeedbackVehicleBinding> Bindings)> toUpdateBindings;
        bool changed;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            (toDispose, toUpdateBindings, changed) = ReconcileSourcesLocked(project);
        }

        foreach (var source in toDispose)
        {
            source.Dispose();
        }

        foreach (var (source, bindings) in toUpdateBindings)
        {
            source.UpdateVehicleBindings(bindings);
        }

        if (changed)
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

            var source = plan.CreateSource();
            var entry = AttachSourceLocked(source, plan.SourceInstanceId, plan.ConfigFingerprint);
            nextEntries.Add(entry);
            changed = true;
        }

        foreach (var existing in _activeSources)
        {
            var key = (existing.SourceInstanceId, existing.ConfigFingerprint);
            if (!retainedKeys.Contains(key))
            {
                UnsubscribeSource(existing);
                toDispose.Add(existing.Source);
                changed = true;
            }
        }

        _activeSources.Clear();
        _activeSources.AddRange(nextEntries);
        _configuredProjectId = project?.Id;
        return (toDispose, toUpdateBindings, changed);
    }

    private ActiveSourceRegistration AttachSourceLocked(
        IFeedbackSource source,
        string sourceInstanceId,
        string configFingerprint)
    {
        Action<FeedbackRawObservation> onObservation = OnObservationProduced;
        Action<FeedbackOccupancyChanged> onOccupancy = OnSourceOccupancyChanged;
        Action<FeedbackSourceHealth> onHealth = OnSourceHealthChanged;

        source.ObservationProduced += onObservation;
        source.OccupancyChanged += onOccupancy;
        source.HealthChanged += onHealth;

        return new ActiveSourceRegistration(
            sourceInstanceId,
            configFingerprint,
            source,
            onObservation,
            onOccupancy,
            onHealth);
    }

    private List<IFeedbackSource> DetachAllSourcesLocked()
    {
        var disposedSources = new List<IFeedbackSource>(_activeSources.Count);
        foreach (var entry in _activeSources)
        {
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

    private void OnSourceOccupancyChanged(FeedbackOccupancyChanged occupancy)
    {
        if (occupancy.InPort == 0)
        {
            return;
        }

        bool startPublishing;
        var stateEvent = new FeedbackStateChangedEvent(
            checked((int)occupancy.InPort),
            occupancy.IsOccupied,
            occupancy.CorrelationId == Guid.Empty ? Guid.NewGuid() : occupancy.CorrelationId);

        lock (_sync)
        {
            if (_disposed || _switchingProject || (_projectStoreFactory is not null && _counterProjectId is null))
            {
                return;
            }

            if (_publishingCounts)
            {
                _pendingCounts.Enqueue((null, stateEvent));
                return;
            }

            _pendingCounts.Enqueue((null, stateEvent));
            _publishingCounts = true;
            startPublishing = true;
        }

        if (startPublishing)
        {
            PublishPendingCounts();
        }
    }

    private void OnSourceHealthChanged(FeedbackSourceHealth _)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }
        }

        PublishSnapshotChanged();
    }

    private sealed record ActiveSourceRegistration(
        string SourceInstanceId,
        string ConfigFingerprint,
        IFeedbackSource Source,
        Action<FeedbackRawObservation> OnObservation,
        Action<FeedbackOccupancyChanged> OnOccupancy,
        Action<FeedbackSourceHealth> OnHealth);
}
