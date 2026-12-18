// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Service;

using Contracts.Runtime;
using Feedback;
using Interface;
using Microsoft.Extensions.Logging;
using Moba.Feedback.Base;

public sealed partial class InPortCounterService
{
    private IInPortCounterStore? _store;
    private readonly Queue<(ActiveSourceRegistration? Registration, FeedbackRawObservation Observation, DateTimeOffset ReceivedAtUtc, long InputRevision, long VehicleBindingRevision, bool BusEventDispatchedAtIntake)> _feedbackBeforeLoad = new();
    private Task<bool>? _loadTask;
    private bool _initialized;
    private bool _loadFailed;
    private bool _saving;
    private Dictionary<uint, ulong>? _pendingSave;
    private Task _saveTask = Task.CompletedTask;
    private TaskCompletionSource _saveProgress = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _saveVersion;
    private long _completedSaveVersion;
    private string? _persistenceError;

    /// <summary>An operator-visible load/save failure, cleared after successful persistence.</summary>
    public string? PersistenceError
    {
        get { lock (_sync) { return _persistenceError; } }
    }

    /// <summary>Restores counts before publishing any activations received during loading.</summary>
    /// <exception cref="InvalidOperationException">The saved counts could not be loaded.</exception>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (!await TryInitializeAsync(cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException(PersistenceError);
    }

    /// <summary>
    /// Restores counts, reporting an unreadable store through <see cref="PersistenceError"/> instead of throwing
    /// so the runtime can still start and connect. Counting stays disabled until a later load succeeds or
    /// <see cref="ResetAll"/> explicitly replaces the saved counts.
    /// </summary>
    public Task<bool> TryInitializeAsync(CancellationToken cancellationToken = default)
    {
        Task<bool> load;
        var restoredRetained = false;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_initialized) return Task.FromResult(true);
            if (_projectStoreFactory is null && TryRestoreRetainedUnsavedFixedLocked())
            {
                restoredRetained = true;
                load = Task.FromResult(true);
            }
            else
            {
                // Concurrent callers share one load; the next caller retries a failed load.
                // Task.Run keeps store continuations and subscriber callbacks outside this lock.
                // One caller's cancellation only ends its own wait, never the shared load.
                if (_loadTask is null || _loadTask.IsCompleted)
                    _loadTask = Task.Run(LoadSavedCountsAsync, CancellationToken.None);
                load = _loadTask;
            }
        }

        if (restoredRetained)
        {
            PublishSnapshotChanged();
        }

        return load.WaitAsync(cancellationToken);
    }

    private async Task<bool> LoadSavedCountsAsync()
    {
        IReadOnlyDictionary<uint, ulong> saved;
        try
        {
            saved = await _store!.LoadAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogCounterLoadFailed(_logger, ex);
            bool publishOnFailure;
            lock (_sync)
            {
                if (_disposed) return false;
                _loadFailed = true;
                _persistenceError = "Could not load InPort counters: " + ex.Message
                    + " Reset all counters to replace the saved counts.";
                // Activations cannot be counted against unknown saved values, while still-current raw
                // activations continue flowing to downstream whistle, platform, and track-plan consumers.
                while (_feedbackBeforeLoad.TryDequeue(out var pending))
                {
                    if (pending.BusEventDispatchedAtIntake
                        || !IsPendingObservationCurrentLocked(
                            pending.Registration,
                            pending.Observation,
                            pending.InputRevision,
                            pending.VehicleBindingRevision))
                    {
                        continue;
                    }

                    var guard = new ObservationGuard(pending.Observation.InPort, _generation, pending.InputRevision);
                    EnqueueObservationBusEventLocked(
                        CreateReceivedEvent(pending.Observation, pending.Observation.InPort),
                        guard,
                        pending.Registration);
                }

                publishOnFailure = !_publishingCounts && _pendingCounts.Count > 0;
                if (publishOnFailure) _publishingCounts = true;
            }

            if (publishOnFailure) PublishPendingCounts();
            PublishSnapshotChanged();
            return false;
        }

        bool startPublishing;
        lock (_sync)
        {
            if (_disposed) return false;
            // An explicit reset may already have replaced unreadable counts during this retry.
            if (_initialized) return true;
            ReconcileInputsLocked();
            foreach (var inPort in _counters.Keys.ToArray())
                _counters[inPort] = new InPortCounterSnapshot(inPort, saved.GetValueOrDefault(inPort), null, null);
            _initialized = true;
            _needsFixedStoreReload = false;
            _loadFailed = false;
            _persistenceError = null;
            while (_feedbackBeforeLoad.TryDequeue(out var pending))
            {
                if (IsPendingObservationCurrentLocked(
                        pending.Registration,
                        pending.Observation,
                        pending.InputRevision,
                        pending.VehicleBindingRevision))
                {
                    if (_holdingForActivation)
                    {
                        _heldActivationObservations.Enqueue(pending);
                    }
                    else
                    {
                        AcceptObservationLocked(
                            pending.Observation,
                            pending.ReceivedAtUtc,
                            pending.Registration,
                            skipBusEventDispatch: pending.BusEventDispatchedAtIntake);
                    }
                }
            }
            QueueSaveLocked();
            startPublishing = !_publishingCounts && _pendingCounts.Count > 0;
            if (startPublishing) _publishingCounts = true;
        }

        PublishSnapshotChanged();
        if (startPublishing) PublishPendingCounts();
        return true;
    }

    private bool IsPendingObservationCurrentLocked(
        ActiveSourceRegistration? registration,
        FeedbackRawObservation observation,
        long inputRevision,
        long vehicleBindingRevision)
    {
        if (registration is { IsDetached: true }
            || !_counters.ContainsKey(observation.InPort)
            || _inputRevisions.GetValueOrDefault(observation.InPort) != inputRevision)
        {
            return false;
        }

        if (registration?.Source is SimulatedFeedbackSourceBase
            && observation.BindingRevision != registration.ExpectedBindingRevision)
        {
            return false;
        }

        return registration?.Source.Capabilities.SupportsVehicleIdentity != true
            || vehicleBindingRevision == _vehicleBindingRevision;
    }

    private void EnsureInitialized()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_switchingProject) throw new InvalidOperationException("InPort counters are switching projects.");
        if (!_initialized)
            throw new InvalidOperationException(_loadFailed ? _persistenceError : "InPort counters have not been loaded yet.");
    }

    private void OnFeedbackPointsChanged(object? sender, EventArgs args)
    {
        bool startPublishing;
        List<Z21OccupancyFeedbackSource> z21SourcesToSeed = [];
        List<SimulatedFeedbackSourceBase> simulatedOccupancySourcesToSeed = [];
        HashSet<uint> addedPorts;
        lock (_sync)
        {
            if (_disposed) return;
            RefreshDefaultZ21PortMappingsLocked();
            addedPorts = ReconcileInputsLocked();
            if (!_switchingProject && addedPorts.Count > 0)
            {
                z21SourcesToSeed = _activeSources
                    .Select(entry => entry.Source)
                    .OfType<Z21OccupancyFeedbackSource>()
                    .ToList();
                simulatedOccupancySourcesToSeed = _activeSources
                    .Select(entry => entry.Source)
                    .OfType<SimulatedFeedbackSourceBase>()
                    .Where(source => source.Capabilities.SupportsOccupancyState)
                    .ToList();
            }

            if (_initialized && !_switchingProject) QueueSaveLocked();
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

        foreach (var z21Source in z21SourcesToSeed)
        {
            z21Source.SeedInitialOccupancy(addedPorts);
        }

        foreach (var simSource in simulatedOccupancySourcesToSeed)
        {
            simSource.SeedCurrentOccupancy(addedPorts);
        }

        PublishSnapshotChanged();
    }

    private HashSet<uint> ReconcileInputsLocked()
    {
        var count = _settings.Counter.CountOfFeedbackPoints;
        foreach (var inPort in _counters.Keys.Where(inPort => inPort > count).ToArray())
        {
            var hadOccupancy = _occupiedMappingsByPort.ContainsKey(inPort) || _clearMappingsByPort.ContainsKey(inPort);
            _counters.Remove(inPort);
            _configuredOccupancyContributorsByPort.Remove(inPort);
            _occupiedMappingsByPort.Remove(inPort);
            _clearMappingsByPort.Remove(inPort);
            _z21ConnectionEpochByPort.Remove(inPort);
            // Keep the revision after removal so re-adding cannot revive an old activation.
            _inputRevisions[inPort] = _inputRevisions.GetValueOrDefault(inPort) + 1;
            if (hadOccupancy && inPort <= int.MaxValue)
            {
                if (_switchingProject)
                {
                    _pendingSwitchAbortReplayPorts.Add(inPort);
                }
                else
                {
                    var orderGuard = NextOccupancyOrderGuardLocked(inPort, isQueued: false);
                    _pendingCounts.Enqueue(new PendingPublication(
                        null,
                        CreateStateChangedEventLocked(
                            inPort,
                            isActive: false,
                            Guid.NewGuid(),
                            isInvalidated: true),
                        OccupancyGuard: orderGuard));
                }
            }
        }

        var addedPorts = new HashSet<uint>();
        for (uint inPort = 1; inPort <= count; inPort++)
        {
            if (_counters.TryAdd(inPort, new InPortCounterSnapshot(inPort, 0, null, null)))
            {
                addedPorts.Add(inPort);
            }
        }

        RebuildConfiguredOccupancyContributorsLocked();
        return addedPorts;
    }

    // Only one writer runs. While it is busy, retain the latest complete snapshot.
    private void QueueSaveLocked()
    {
        if (_store is null || !_initialized) return;
        _pendingSave = _counters.ToDictionary(pair => pair.Key, pair => pair.Value.Count);
        _saveVersion++;
        if (_saving) return;
        _saving = true;
        _saveTask = Task.Run(SavePendingAsync);
    }

    private async Task SavePendingAsync()
    {
        while (true)
        {
            Dictionary<uint, ulong> next;
            long version;
            lock (_sync)
            {
                if (_pendingSave is null)
                {
                    _saving = false;
                    return;
                }

                next = _pendingSave;
                version = _saveVersion;
                _pendingSave = null;
            }

            string? error = null;
            try
            {
                await _store!.SaveAsync(next).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                error = "Could not save InPort counters: " + ex.Message;
                LogCounterSaveFailed(_logger, ex);
            }

            bool errorChanged;
            lock (_sync)
            {
                errorChanged = _persistenceError != error;
                _persistenceError = error;
                _completedSaveVersion = version;
                var progress = _saveProgress;
                _saveProgress = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                progress.TrySetResult();
            }

            if (errorChanged) PublishSnapshotChanged();
        }
    }

    /// <summary>Waits for queued writes and reports failure instead of claiming durability.</summary>
    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        long requiredVersion;
        lock (_sync) { requiredVersion = _saveVersion; }
        while (true)
        {
            Task progress;
            lock (_sync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_completedSaveVersion >= requiredVersion)
                {
                    if (_persistenceError is { } error) throw new IOException(error);
                    return;
                }

                progress = _saveProgress.Task;
            }

            await progress.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Stops accepting feedback and drains the final saved state.</summary>
    /// <remarks>
    /// Persistence errors are already logged and shown; rethrowing them here would abort the disposal of
    /// other services during application shutdown. No save is queued after <see cref="Dispose"/>, and the
    /// writer never faults, so awaiting it drains every accepted change.
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        Dispose();
        Task pending;
        lock (_sync) { pending = _saveTask; }
        await pending.ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Local InPort counter persistence failed")]
    private static partial void LogCounterSaveFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Local InPort counters could not be loaded; counting is disabled")]
    private static partial void LogCounterLoadFailed(ILogger logger, Exception exception);
}
