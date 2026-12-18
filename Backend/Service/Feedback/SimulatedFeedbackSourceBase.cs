// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Service.Feedback;

using Domain;
using Moba.Feedback.Base;

/// <summary>
/// Shared deterministic base for simulated non-Z21 <see cref="IFeedbackSource"/> implementations (RFID, Camera).
/// Handles port mapping, TimeProvider-driven pass coalescing, channel sequence filtering, reconnect suppression,
/// in-place vehicle binding updates, and health transitions.
/// </summary>
public abstract class SimulatedFeedbackSourceBase : IFeedbackSource
{
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _coalescingWindow;
    private readonly Lock _sync = new();
    private readonly Dictionary<string, uint[]> _channelToInPorts;
    private readonly Dictionary<string, ChannelDeduplicationState> _channelStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<(FeedbackRawObservation? Observation, FeedbackOccupancyChanged? Occupancy, FeedbackSourceHealth? Health, long ConnectionEpoch)> _pendingNotifications = new();

    private FeedbackVehicleBinding[] _vehicleBindings;
    private FeedbackSourceHealth _currentHealth;
    private long _connectionEpoch;
    private long _vehicleBindingRevision;
    private bool _disposed;
    private bool _drainingNotifications;

    protected SimulatedFeedbackSourceBase(
        FeedbackSourceConfig config,
        TimeProvider timeProvider,
        FeedbackSourceCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(capabilities);

        _timeProvider = timeProvider;
        _coalescingWindow = config.CoalescingWindow < TimeSpan.Zero ? TimeSpan.Zero : config.CoalescingWindow;
        _vehicleBindings = CloneBindings(config.VehicleBindings);

        SourceInstanceId = config.SourceInstanceId;
        SourceType = config.SourceType;
        Capabilities = capabilities;
        _currentHealth = new FeedbackSourceHealth(config.DisplayName, FeedbackSourceConnectionState.Connected);

        _channelToInPorts = config.PortMappings
            .Where(mapping => mapping.InPort > 0 && !string.IsNullOrWhiteSpace(mapping.TechnicalChannel))
            .GroupBy(mapping => mapping.TechnicalChannel.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.Select(mapping => mapping.InPort).Distinct().ToArray(),
                StringComparer.OrdinalIgnoreCase);
    }

    public string SourceInstanceId { get; }

    public FeedbackSourceType SourceType { get; }

    public FeedbackSourceCapabilities Capabilities { get; }

    public FeedbackSourceHealth CurrentHealth
    {
        get
        {
            lock (_sync)
            {
                return _currentHealth;
            }
        }
    }

    public event Action<FeedbackRawObservation>? ObservationProduced;

    public event Action<FeedbackOccupancyChanged>? OccupancyChanged;

    public event Action<FeedbackSourceHealth>? HealthChanged;

    internal long CurrentBindingRevision
    {
        get
        {
            lock (_sync)
            {
                return _vehicleBindingRevision;
            }
        }
    }

    public void UpdateVehicleBindings(IReadOnlyList<FeedbackVehicleBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            if (!BindingsEqual(_vehicleBindings, bindings))
            {
                _vehicleBindingRevision++;
                _vehicleBindings = CloneBindings(bindings);
            }
        }
    }

    public void SetHealth(FeedbackSourceConnectionState state, string? errorCode = null, string? errorMessage = null)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            var candidate = new FeedbackSourceHealth(_currentHealth.DisplayName, state, errorCode, errorMessage);
            if (_currentHealth == candidate)
            {
                return;
            }

            _currentHealth = candidate;
            _connectionEpoch++;

            // Discard queued observations/clear edges from the previous connection state so a
            // buffered frame can never re-establish occupancy after a fault or disconnect.
            if (state != FeedbackSourceConnectionState.Connected && _pendingNotifications.Count > 0)
            {
                var retainedHealth = _pendingNotifications.Where(item => item.Health is not null).ToArray();
                _pendingNotifications.Clear();
                foreach (var item in retainedHealth)
                {
                    _pendingNotifications.Enqueue(item);
                }
            }

            _pendingNotifications.Enqueue((null, null, candidate, _connectionEpoch));
        }

        DrainNotifications();
    }

    /// <summary>
    /// Marks a channel as cleared after a vehicle departs so a subsequent pass of the same tag counts fresh.
    /// </summary>
    public void ReportDeparture(string technicalChannel, Guid? correlationId = null)
    {
        if (string.IsNullOrWhiteSpace(technicalChannel))
        {
            return;
        }

        var channelKey = technicalChannel.Trim();
        var shouldDrain = false;
        lock (_sync)
        {
            if (_disposed
                || _currentHealth.State != FeedbackSourceConnectionState.Connected
                || !_channelToInPorts.TryGetValue(channelKey, out var mappedPorts))
            {
                return;
            }

            if (_channelStates.TryGetValue(channelKey, out var state))
            {
                state.StationarySignature = null;
                state.IsExplicitPassActive = false;
                state.LastAcceptedBySignature.Clear();
                state.ActiveSignatures.Clear();
                state.ActiveExplicitPassSignatures.Clear();
            }

            if (Capabilities.SupportsOccupancyState)
            {
                if (state is null)
                {
                    state = new ChannelDeduplicationState();
                    _channelStates[channelKey] = state;
                }

                state.ConfirmedOccupancyEpoch = _connectionEpoch;
                state.ConfirmedOccupiedState = false;
                var correlation = NormalizeCorrelation(correlationId);
                foreach (var inPort in mappedPorts)
                {
                    _pendingNotifications.Enqueue((
                        Observation: null,
                        Occupancy: new FeedbackOccupancyChanged(
                            SourceInstanceId,
                            inPort,
                            IsOccupied: false,
                            correlation,
                            channelKey),
                        Health: null,
                        ConnectionEpoch: _connectionEpoch));
                    shouldDrain = true;
                }
            }
        }

        if (shouldDrain)
        {
            DrainNotifications();
        }
    }

    internal void SeedCurrentOccupancy(IReadOnlySet<uint> onlyInPorts)
    {
        if (!Capabilities.SupportsOccupancyState || onlyInPorts.Count == 0)
        {
            return;
        }

        var shouldDrain = false;
        lock (_sync)
        {
            if (_disposed || _currentHealth.State != FeedbackSourceConnectionState.Connected)
            {
                return;
            }

            foreach (var (channelKey, mappedPorts) in _channelToInPorts)
            {
                if (!_channelStates.TryGetValue(channelKey, out var state)
                    || state.ConfirmedOccupancyEpoch != _connectionEpoch)
                {
                    continue;
                }

                foreach (var inPort in mappedPorts)
                {
                    if (!onlyInPorts.Contains(inPort))
                    {
                        continue;
                    }

                    _pendingNotifications.Enqueue((
                        Observation: null,
                        Occupancy: new FeedbackOccupancyChanged(
                            SourceInstanceId,
                            inPort,
                            IsOccupied: state.ConfirmedOccupiedState,
                            Guid.NewGuid(),
                            channelKey),
                        Health: null,
                        ConnectionEpoch: _connectionEpoch));
                    shouldDrain = true;
                }
            }
        }

        if (shouldDrain)
        {
            DrainNotifications();
        }
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing)
        {
            return;
        }

        lock (_sync)
        {
            _disposed = true;
            _pendingNotifications.Clear();
        }
    }

    protected void SubmitFrame(
        string technicalChannel,
        long sequence,
        string signature,
        Func<IReadOnlyList<FeedbackVehicleBinding>, FeedbackVehicleIdentity> resolveIdentity,
        bool isPresent = true,
        bool isReconnectSnapshot = false,
        Guid? correlationId = null,
        bool persistPassUntilDeparture = false)
    {
        ArgumentNullException.ThrowIfNull(resolveIdentity);

        if (string.IsNullOrWhiteSpace(technicalChannel))
        {
            return;
        }

        var channelKey = technicalChannel.Trim();
        uint[] mappedPorts;
        FeedbackVehicleIdentity identity;
        var emitObservation = false;
        bool emitOccupancy;
        bool occupancyValue;

        lock (_sync)
        {
            if (_disposed ||
                _currentHealth.State != FeedbackSourceConnectionState.Connected ||
                !_channelToInPorts.TryGetValue(channelKey, out var ports))
            {
                return;
            }

            if (!_channelStates.TryGetValue(channelKey, out var state))
            {
                state = new ChannelDeduplicationState();
                _channelStates[channelKey] = state;
            }

            if (sequence <= state.LastAcceptedSequence)
            {
                return;
            }

            if (!isPresent)
            {
                state.LastAcceptedSequence = sequence;
                state.StationarySignature = null;
                state.IsExplicitPassActive = false;
                state.LastAcceptedBySignature.Clear();
                state.ActiveSignatures.Clear();
                state.ActiveExplicitPassSignatures.Clear();
                if (!Capabilities.SupportsOccupancyState)
                {
                    state.ConfirmedOccupancyEpoch = null;
                    return;
                }

                state.ConfirmedOccupancyEpoch = _connectionEpoch;
                state.ConfirmedOccupiedState = false;
                mappedPorts = ports;
                identity = FeedbackVehicleIdentity.None;
                emitOccupancy = true;
                occupancyValue = false;
            }
            else if (isReconnectSnapshot && state.ActiveSignatures.Contains(signature))
            {
                state.LastAcceptedSequence = sequence;
                if (_coalescingWindow > TimeSpan.Zero)
                {
                    var nowUtc = _timeProvider.GetUtcNow();
                    PruneExpiredSignatures(state.LastAcceptedBySignature, nowUtc, _coalescingWindow);
                    state.LastAcceptedBySignature[signature] = nowUtc;
                }

                if (!Capabilities.SupportsOccupancyState)
                {
                    return;
                }

                state.ConfirmedOccupancyEpoch = _connectionEpoch;
                state.ConfirmedOccupiedState = true;
                mappedPorts = ports;
                identity = FeedbackVehicleIdentity.None;
                emitObservation = false;
                emitOccupancy = true;
                occupancyValue = true;
            }
            else
            {
                var nowUtc = _timeProvider.GetUtcNow();
                var withinCoalescingWindow = !isReconnectSnapshot
                    && _coalescingWindow > TimeSpan.Zero
                    && state.LastAcceptedBySignature.TryGetValue(signature, out var lastAccepted)
                    && (nowUtc - lastAccepted) < _coalescingWindow;
                var suppressExplicitPass = !isReconnectSnapshot
                    && persistPassUntilDeparture
                    && state.ActiveExplicitPassSignatures.Contains(signature);
                if (suppressExplicitPass || withinCoalescingWindow)
                {
                    state.LastAcceptedSequence = sequence;
                    if (!Capabilities.SupportsOccupancyState || state.ConfirmedOccupancyEpoch == _connectionEpoch)
                    {
                        return;
                    }

                    // A fresh post-reconnect frame (even with an already-active explicit pass or
                    // within the coalescing window) still proves the vehicle is occupying the
                    // channel on the new connection epoch without recounting.
                    state.ConfirmedOccupancyEpoch = _connectionEpoch;
                    state.ConfirmedOccupiedState = true;
                    mappedPorts = ports;
                    identity = FeedbackVehicleIdentity.None;
                    emitObservation = false;
                    emitOccupancy = true;
                    occupancyValue = true;
                }
                else
                {
                    state.LastAcceptedSequence = sequence;
                    state.StationarySignature = signature;
                    state.IsExplicitPassActive = persistPassUntilDeparture;
                    state.ActiveSignatures.Add(signature);
                    if (persistPassUntilDeparture)
                    {
                        state.ActiveExplicitPassSignatures.Add(signature);
                    }
                    if (_coalescingWindow > TimeSpan.Zero)
                    {
                        PruneExpiredSignatures(state.LastAcceptedBySignature, nowUtc, _coalescingWindow);
                        state.LastAcceptedBySignature[signature] = nowUtc;
                    }

                    mappedPorts = ports;
                    identity = resolveIdentity(_vehicleBindings);
                    emitObservation = true;
                    emitOccupancy = Capabilities.SupportsOccupancyState;
                    occupancyValue = true;
                    if (emitOccupancy)
                    {
                        state.ConfirmedOccupancyEpoch = _connectionEpoch;
                        state.ConfirmedOccupiedState = true;
                    }
                }
            }

            var resolvedCorrelation = NormalizeCorrelation(correlationId);
            var bindingRevision = _vehicleBindingRevision;
            foreach (var inPort in mappedPorts)
            {
                var observation = emitObservation
                    ? new FeedbackRawObservation(
                        SourceInstanceId,
                        SourceType,
                        inPort,
                        identity,
                        resolvedCorrelation,
                        bindingRevision)
                    : null;
                var occupancy = emitOccupancy
                    ? new FeedbackOccupancyChanged(
                        SourceInstanceId,
                        inPort,
                        occupancyValue,
                        resolvedCorrelation,
                        channelKey)
                    : null;
                if (observation is not null || occupancy is not null)
                {
                    _pendingNotifications.Enqueue((observation, occupancy, null, _connectionEpoch));
                }
            }
        }

        DrainNotifications();
    }

    private void DrainNotifications()
    {
        lock (_sync)
        {
            if (_drainingNotifications || _pendingNotifications.Count == 0)
            {
                return;
            }

            _drainingNotifications = true;
        }

        var releasedOwnership = false;
        try
        {
            while (true)
            {
                FeedbackRawObservation? observation;
                FeedbackOccupancyChanged? occupancy;
                FeedbackSourceHealth? health;
                long epoch;
                lock (_sync)
                {
                    if (_disposed || !_pendingNotifications.TryDequeue(out var next))
                    {
                        _drainingNotifications = false;
                        releasedOwnership = true;
                        return;
                    }

                    observation = next.Observation;
                    occupancy = next.Occupancy;
                    health = next.Health;
                    epoch = next.ConnectionEpoch;
                }

                if (health is not null)
                {
                    HealthChanged?.Invoke(health);
                    continue;
                }

                if (observation is not null && IsFrameEpochCurrent(epoch, observation.BindingRevision))
                {
                    ObservationProduced?.Invoke(observation);
                }

                if (occupancy is not null && IsFrameEpochCurrent(epoch, expectedBindingRevision: -1))
                {
                    OccupancyChanged?.Invoke(occupancy);
                }
            }
        }
        finally
        {
            if (!releasedOwnership)
            {
                lock (_sync)
                {
                    _drainingNotifications = false;
                }
            }
        }
    }

    private bool IsFrameEpochCurrent(long epoch, long expectedBindingRevision)
    {
        lock (_sync)
        {
            return !_disposed
                && _currentHealth.State == FeedbackSourceConnectionState.Connected
                && epoch == _connectionEpoch
                && (expectedBindingRevision < 0 || expectedBindingRevision == _vehicleBindingRevision);
        }
    }

    private static bool BindingsEqual(FeedbackVehicleBinding[] current, IReadOnlyList<FeedbackVehicleBinding> candidate)
    {
        if (current.Length != candidate.Count)
        {
            return false;
        }

        for (var i = 0; i < current.Length; i++)
        {
            var left = current[i];
            var right = candidate[i];
            if (left.LocomotiveId != right.LocomotiveId
                || left.SourceType != right.SourceType
                || !string.Equals(left.RawIdentifier, right.RawIdentifier, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static FeedbackVehicleBinding[] CloneBindings(IReadOnlyList<FeedbackVehicleBinding> bindings) =>
        bindings
            .Where(b => b is not null)
            .Select(b => new FeedbackVehicleBinding
            {
                Id = b.Id,
                SourceType = b.SourceType,
                RawIdentifier = b.RawIdentifier,
                LocomotiveId = b.LocomotiveId
            })
            .ToArray();

    private static Guid NormalizeCorrelation(Guid? correlationId) =>
        correlationId is { } value && value != Guid.Empty ? value : Guid.NewGuid();

    private static void PruneExpiredSignatures(
        Dictionary<string, DateTimeOffset> acceptedBySignature,
        DateTimeOffset nowUtc,
        TimeSpan coalescingWindow)
    {
        if (acceptedBySignature.Count == 0)
        {
            return;
        }

        List<string>? expired = null;
        foreach (var (sig, acceptedAt) in acceptedBySignature)
        {
            if ((nowUtc - acceptedAt) >= coalescingWindow)
            {
                expired ??= [];
                expired.Add(sig);
            }
        }

        if (expired is not null)
        {
            foreach (var sig in expired)
            {
                acceptedBySignature.Remove(sig);
            }
        }
    }

    private sealed class ChannelDeduplicationState
    {
        public long LastAcceptedSequence { get; set; } = long.MinValue;

        public Dictionary<string, DateTimeOffset> LastAcceptedBySignature { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> ActiveSignatures { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> ActiveExplicitPassSignatures { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string? StationarySignature { get; set; }

        public bool IsExplicitPassActive { get; set; }

        public long? ConfirmedOccupancyEpoch { get; set; }

        public bool ConfirmedOccupiedState { get; set; }
    }
}
