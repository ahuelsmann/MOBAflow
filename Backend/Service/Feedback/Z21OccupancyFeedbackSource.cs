// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Service.Feedback;

using Domain;
using Interface;
using Moba.Feedback.Base;
using System.Globalization;

/// <summary>
/// Adapts a runtime's <see cref="IZ21"/> R-BUS feedback and connection lifecycle to <see cref="IFeedbackSource"/>.
/// </summary>
public sealed class Z21OccupancyFeedbackSource : IFeedbackSource
{
    public const string DefaultSourceInstanceId = "__default-z21-rbus__";
    public const string DefaultDisplayName = "Z21 R-BUS";
    public const string ProviderKeyName = "z21-rbus";

    private readonly IZ21 _z21;
    private readonly Lock _sync = new();
    private readonly bool _isDefaultOneToOne;
    private readonly Dictionary<string, uint[]> _channelToInPorts;
    private readonly (int RawInPort, string Channel, uint LogicalInPort)[] _explicitNumericMappings;
    private readonly Dictionary<int, long> _liveSequenceByGroup = [];
    private readonly HashSet<(int RawInPort, uint LogicalInPort)> _observedOccupiedMappings = [];
    private readonly Queue<(FeedbackRawObservation? Observation, FeedbackOccupancyChanged? Occupancy, FeedbackSourceHealth? Health, long SourceEpoch, long Z21Epoch, int RawInPort)> _pendingNotifications = new();
    private FeedbackSourceHealth _currentHealth;
    private long _connectionEpoch;
    private bool _disposed;
    private bool _drainingNotifications;

    public Z21OccupancyFeedbackSource(IZ21 z21, FeedbackSourceConfig config, bool isDefaultOneToOne = false)
    {
        ArgumentNullException.ThrowIfNull(z21);
        ArgumentNullException.ThrowIfNull(config);

        _z21 = z21;
        SourceInstanceId = config.SourceInstanceId;
        _isDefaultOneToOne = isDefaultOneToOne;
        _channelToInPorts = config.PortMappings
            .Where(mapping => mapping.InPort > 0 && !string.IsNullOrWhiteSpace(mapping.TechnicalChannel))
            .GroupBy(mapping => NormalizeChannelKey(mapping.TechnicalChannel), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.Select(mapping => mapping.InPort).Distinct().ToArray(),
                StringComparer.OrdinalIgnoreCase);
        _explicitNumericMappings = isDefaultOneToOne
            ? []
            : config.PortMappings
                .Where(mapping =>
                    mapping.InPort > 0
                    && !string.IsNullOrWhiteSpace(mapping.TechnicalChannel)
                    && int.TryParse(mapping.TechnicalChannel.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                    && parsed > 0)
                .Select(mapping =>
                {
                    var channel = NormalizeChannelKey(mapping.TechnicalChannel);
                    var rawPort = int.Parse(channel, CultureInfo.InvariantCulture);
                    return (rawPort, channel, mapping.InPort);
                })
                .ToArray();

        Capabilities = new FeedbackSourceCapabilities(
            FeedbackSourceType.Occupancy,
            SupportsVehicleIdentity: false,
            SupportsOccupancyState: true,
            SupportsMultipleInstances: true);

        _currentHealth = CreateHealth(config.DisplayName, z21.IsConnected);

        _z21.Received += OnZ21Received;
        _z21.FeedbackReleased += OnZ21FeedbackReleased;
        _z21.OnConnectedChanged += OnZ21ConnectedChanged;
        if (_z21 is Z21 concreteZ21)
        {
            // Seed already-known active hardware inputs so replacing a runtime adapter while Z21 is
            // disconnected treats stationary trains as already observed rather than recounting them.
            foreach (var knownRawPort in concreteZ21.GetKnownOccupiedRawPorts())
            {
                foreach (var mappedInPort in ResolveMappedPorts(knownRawPort))
                {
                    _observedOccupiedMappings.Add((knownRawPort, mappedInPort));
                }
            }

            // Concrete Z21 delivers disconnect/loss notifications under _connectionLock via
            // OnConnectedChanged(false) and RBusConnectionEnded; skipping OnConnectionLost prevents
            // stale keepalive continuations after _connectionLock release from tearing down a newer session.
            concreteZ21.RBusStationaryOccupied += OnZ21StationaryOccupied;
            concreteZ21.RBusGroupSnapshotReceived += OnZ21GroupSnapshotReceived;
            concreteZ21.RBusConnectionEnded += OnZ21RBusConnectionEnded;
        }
        else
        {
            _z21.OnConnectionLost += OnZ21ConnectionLost;
        }
    }

    public string SourceInstanceId { get; }

    public FeedbackSourceType SourceType => FeedbackSourceType.Occupancy;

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

    public void UpdateVehicleBindings(IReadOnlyList<FeedbackVehicleBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
    }

    internal void SeedInitialOccupancy(IReadOnlySet<uint>? onlyInPorts = null)
    {
        if (_z21 is not Z21 concreteZ21)
        {
            return;
        }

        Dictionary<int, long> baselineSequences;
        long baselineSourceEpoch;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            baselineSequences = new Dictionary<int, long>(_liveSequenceByGroup);
            baselineSourceEpoch = _connectionEpoch;
        }

        var (z21Epoch, reportedGroups) = concreteZ21.GetReportedRBusSnapshot();
        if (reportedGroups.Length == 0)
        {
            return;
        }

        lock (_sync)
        {
            if (_disposed
                || _connectionEpoch != baselineSourceEpoch
                || concreteZ21.FeedbackConnectionEpoch != z21Epoch)
            {
                return;
            }

            foreach (var (groupNumber, activePorts) in reportedGroups)
            {
                if (_liveSequenceByGroup.GetValueOrDefault(groupNumber) != baselineSequences.GetValueOrDefault(groupNumber))
                {
                    continue;
                }

                foreach (var rawInPort in activePorts)
                {
                    EnqueueOccupiedSnapshotLocked(rawInPort, Guid.NewGuid(), onlyInPorts, z21Epoch, markObserved: true);
                }

                EnqueueExplicitClearSnapshotsForGroupLocked(groupNumber, activePorts.ToHashSet(), onlyInPorts, z21Epoch);
            }
        }

        DrainNotifications();
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _pendingNotifications.Clear();
            _observedOccupiedMappings.Clear();
        }

        _z21.Received -= OnZ21Received;
        _z21.FeedbackReleased -= OnZ21FeedbackReleased;
        _z21.OnConnectedChanged -= OnZ21ConnectedChanged;
        if (_z21 is Z21 concreteZ21)
        {
            concreteZ21.RBusStationaryOccupied -= OnZ21StationaryOccupied;
            concreteZ21.RBusGroupSnapshotReceived -= OnZ21GroupSnapshotReceived;
            concreteZ21.RBusConnectionEnded -= OnZ21RBusConnectionEnded;
        }
        else
        {
            _z21.OnConnectionLost -= OnZ21ConnectionLost;
        }
    }

    private void OnZ21StationaryOccupied(int rawInPort, Guid correlationId, long reportEpoch)
    {
        if (rawInPort <= 0 || !IsReportEpochCurrent(reportEpoch))
        {
            return;
        }

        var resolvedCorrelation = correlationId == Guid.Empty ? Guid.NewGuid() : correlationId;
        var groupNumber = (rawInPort - 1) / Protocol.Z21FeedbackParser.InputsPerGroup;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            RecordLiveGroupActivityLocked(groupNumber);
            EnqueueStationaryReconnectLocked(rawInPort, resolvedCorrelation, reportEpoch);
        }

        DrainNotifications();
    }

    private void OnZ21GroupSnapshotReceived(int groupNumber, IReadOnlySet<int> activeRawPorts, long reportEpoch)
    {
        if (!IsReportEpochCurrent(reportEpoch))
        {
            return;
        }

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            RecordLiveGroupActivityLocked(groupNumber);
            _observedOccupiedMappings.RemoveWhere(entry =>
                (entry.RawInPort - 1) / Protocol.Z21FeedbackParser.InputsPerGroup == groupNumber
                && !activeRawPorts.Contains(entry.RawInPort));
            EnqueueExplicitClearSnapshotsForGroupLocked(groupNumber, activeRawPorts, z21Epoch: reportEpoch);
        }

        DrainNotifications();
    }

    private void EnqueueStationaryReconnectLocked(int rawInPort, Guid correlationId, long z21Epoch)
    {
        var channel = rawInPort.ToString(CultureInfo.InvariantCulture);
        foreach (var mappedInPort in ResolveMappedPorts(rawInPort))
        {
            // If disconnect split delivery before this mapping observed the rising edge,
            // emit a fresh observation on reconnect rather than suppressing its count.
            var observation = _observedOccupiedMappings.Contains((rawInPort, mappedInPort))
                ? null
                : new FeedbackRawObservation(
                    SourceInstanceId,
                    FeedbackSourceType.Occupancy,
                    mappedInPort,
                    FeedbackVehicleIdentity.None,
                    correlationId);

            // Reuse the original physical edge correlation on FeedbackRawObservation for counter
            // deduplication, while emitting a fresh occupancy correlation so interlocking restores state.
            _pendingNotifications.Enqueue((
                observation,
                new FeedbackOccupancyChanged(
                    SourceInstanceId,
                    mappedInPort,
                    IsOccupied: true,
                    Guid.NewGuid(),
                    channel),
                null,
                _connectionEpoch,
                z21Epoch,
                rawInPort));
        }
    }

    private void EnqueueOccupiedSnapshotLocked(
        int rawInPort,
        Guid correlationId,
        IReadOnlySet<uint>? onlyInPorts = null,
        long z21Epoch = -1,
        bool markObserved = false)
    {
        var channel = rawInPort.ToString(CultureInfo.InvariantCulture);
        foreach (var mappedInPort in ResolveMappedPorts(rawInPort))
        {
            if (onlyInPorts is not null && !onlyInPorts.Contains(mappedInPort))
            {
                continue;
            }

            if (markObserved)
            {
                _observedOccupiedMappings.Add((rawInPort, mappedInPort));
            }

            _pendingNotifications.Enqueue((
                null,
                new FeedbackOccupancyChanged(
                    SourceInstanceId,
                    mappedInPort,
                    IsOccupied: true,
                    correlationId,
                    channel),
                null,
                _connectionEpoch,
                z21Epoch,
                rawInPort));
        }
    }

    private void EnqueueExplicitClearSnapshotsForGroupLocked(
        int groupNumber,
        IReadOnlySet<int> activeRawPorts,
        IReadOnlySet<uint>? onlyInPorts = null,
        long z21Epoch = -1)
    {
        if (_isDefaultOneToOne)
        {
            if (onlyInPorts is null)
            {
                return;
            }

            foreach (var mappedInPort in onlyInPorts.Order())
            {
                if (mappedInPort == 0 || mappedInPort > int.MaxValue)
                {
                    continue;
                }

                var rawInPort = checked((int)mappedInPort);
                EnqueueClearSnapshotIfMatchesGroupLocked(
                    groupNumber,
                    activeRawPorts,
                    rawInPort,
                    rawInPort.ToString(CultureInfo.InvariantCulture),
                    mappedInPort,
                    z21Epoch);
            }

            return;
        }

        if (_explicitNumericMappings.Length == 0)
        {
            return;
        }

        foreach (var (rawInPort, channel, mappedInPort) in _explicitNumericMappings)
        {
            if (onlyInPorts is not null && !onlyInPorts.Contains(mappedInPort))
            {
                continue;
            }

            EnqueueClearSnapshotIfMatchesGroupLocked(
                groupNumber,
                activeRawPorts,
                rawInPort,
                channel,
                mappedInPort,
                z21Epoch);
        }
    }

    private void EnqueueClearSnapshotIfMatchesGroupLocked(
        int groupNumber,
        IReadOnlySet<int> activeRawPorts,
        int rawInPort,
        string channel,
        uint mappedInPort,
        long z21Epoch)
    {
        var rawGroup = (rawInPort - 1) / Protocol.Z21FeedbackParser.InputsPerGroup;
        if (rawGroup != groupNumber || activeRawPorts.Contains(rawInPort))
        {
            return;
        }

        _pendingNotifications.Enqueue((
            null,
            new FeedbackOccupancyChanged(
                SourceInstanceId,
                mappedInPort,
                IsOccupied: false,
                Guid.NewGuid(),
                channel),
            null,
            _connectionEpoch,
            z21Epoch,
            rawInPort));
    }

    private void OnZ21Received(FeedbackResult feedback)
    {
        if (feedback.InPort <= 0)
        {
            return;
        }

        var reportEpoch = _z21 is Z21 ? Z21.ActiveRBusReportEpoch ?? -1 : -1;
        if (!IsReportEpochCurrent(reportEpoch))
        {
            return;
        }

        var channel = feedback.InPort.ToString(CultureInfo.InvariantCulture);
        var mappedPorts = ResolveMappedPorts(feedback.InPort);
        var groupNumber = (feedback.InPort - 1) / Protocol.Z21FeedbackParser.InputsPerGroup;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            RecordLiveGroupActivityLocked(groupNumber);
            foreach (var mappedInPort in mappedPorts)
            {
                _pendingNotifications.Enqueue((
                    new FeedbackRawObservation(
                        SourceInstanceId,
                        FeedbackSourceType.Occupancy,
                        mappedInPort,
                        FeedbackVehicleIdentity.None,
                        feedback.CorrelationId),
                    new FeedbackOccupancyChanged(
                        SourceInstanceId,
                        mappedInPort,
                        IsOccupied: true,
                        feedback.CorrelationId,
                        channel),
                    null,
                    _connectionEpoch,
                    reportEpoch,
                    feedback.InPort));
            }
        }

        DrainNotifications();
    }

    private void OnZ21FeedbackReleased(int rawInPort, Guid correlationId)
    {
        if (rawInPort <= 0)
        {
            return;
        }

        var reportEpoch = _z21 is Z21 ? Z21.ActiveRBusReportEpoch ?? -1 : -1;
        if (!IsReportEpochCurrent(reportEpoch))
        {
            return;
        }

        var channel = rawInPort.ToString(CultureInfo.InvariantCulture);
        var resolvedCorrelation = correlationId == Guid.Empty ? Guid.NewGuid() : correlationId;
        var mappedPorts = ResolveMappedPorts(rawInPort);
        var groupNumber = (rawInPort - 1) / Protocol.Z21FeedbackParser.InputsPerGroup;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            RecordLiveGroupActivityLocked(groupNumber);
            _observedOccupiedMappings.RemoveWhere(entry => entry.RawInPort == rawInPort);
            foreach (var mappedInPort in mappedPorts)
            {
                _pendingNotifications.Enqueue((
                    null,
                    new FeedbackOccupancyChanged(
                        SourceInstanceId,
                        mappedInPort,
                        IsOccupied: false,
                        resolvedCorrelation,
                        channel),
                    null,
                    _connectionEpoch,
                    reportEpoch,
                    rawInPort));
            }
        }

        DrainNotifications();
    }

    private void RecordLiveGroupActivityLocked(int groupNumber)
    {
        _liveSequenceByGroup[groupNumber] = _liveSequenceByGroup.GetValueOrDefault(groupNumber) + 1;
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
                long sourceEpoch;
                long z21Epoch;
                int rawInPort;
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
                    sourceEpoch = next.SourceEpoch;
                    z21Epoch = next.Z21Epoch;
                    rawInPort = next.RawInPort;
                }

                if (health is not null)
                {
                    HealthChanged?.Invoke(health);
                    continue;
                }

                if (observation is not null && IsEpochCurrent(sourceEpoch, z21Epoch))
                {
                    lock (_sync)
                    {
                        _observedOccupiedMappings.Add((rawInPort, observation.InPort));
                    }

                    ObservationProduced?.Invoke(observation);
                }

                if (occupancy is not null && IsEpochCurrent(sourceEpoch, z21Epoch))
                {
                    var stampedOccupancy = z21Epoch >= 0
                        ? occupancy with { SourceConnectionEpoch = z21Epoch }
                        : occupancy;
                    OccupancyChanged?.Invoke(stampedOccupancy);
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

    private bool IsReportEpochCurrent(long z21Epoch) =>
        z21Epoch < 0 || _z21 is not Z21 concreteZ21 || concreteZ21.IsFeedbackReportEpochCurrent(z21Epoch);

    private bool IsEpochCurrent(long sourceEpoch, long z21Epoch)
    {
        lock (_sync)
        {
            if (_disposed || sourceEpoch != _connectionEpoch)
            {
                return false;
            }
        }

        return IsReportEpochCurrent(z21Epoch);
    }

    internal static string NormalizeChannelKey(string? technicalChannel)
    {
        var trimmed = technicalChannel?.Trim() ?? string.Empty;
        return int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed.ToString(CultureInfo.InvariantCulture)
            : trimmed;
    }

    private uint[] ResolveMappedPorts(int rawInPort)
    {
        var channel = rawInPort.ToString(CultureInfo.InvariantCulture);
        if (_channelToInPorts.TryGetValue(channel, out var mapped))
        {
            return mapped;
        }

        return _isDefaultOneToOne ? [checked((uint)rawInPort)] : [];
    }

    private void OnZ21ConnectedChanged(bool isConnected)
    {
        UpdateHealth(isConnected, forceEpochBumpOnDisconnect: false);
    }

    private void OnZ21ConnectionLost()
    {
        UpdateHealth(isConnected: false, forceEpochBumpOnDisconnect: true);
    }

    private void OnZ21RBusConnectionEnded()
    {
        UpdateHealth(isConnected: false, forceEpochBumpOnDisconnect: true);
    }

    private void UpdateHealth(bool isConnected, bool forceEpochBumpOnDisconnect)
    {
        var shouldDrain = false;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            var nextState = isConnected
                ? FeedbackSourceConnectionState.Connected
                : FeedbackSourceConnectionState.Disconnected;
            var stateChanged = _currentHealth.State != nextState;
            var forceDisconnectNotice = forceEpochBumpOnDisconnect && !isConnected;
            if (!stateChanged && !forceDisconnectNotice)
            {
                return;
            }

            _connectionEpoch++;
            if (!isConnected && _pendingNotifications.Count > 0)
            {
                var retainedHealth = _pendingNotifications.Where(item => item.Health is not null).ToArray();
                _pendingNotifications.Clear();
                foreach (var item in retainedHealth)
                {
                    _pendingNotifications.Enqueue(item);
                }
            }

            if (stateChanged || forceDisconnectNotice)
            {
                _currentHealth = CreateHealth(_currentHealth.DisplayName, isConnected);
                _pendingNotifications.Enqueue((null, null, _currentHealth, _connectionEpoch, -1, 0));
                shouldDrain = true;
            }
        }

        if (shouldDrain)
        {
            DrainNotifications();
        }
    }

    private static FeedbackSourceHealth CreateHealth(string displayName, bool isConnected) =>
        new(
            displayName,
            isConnected ? FeedbackSourceConnectionState.Connected : FeedbackSourceConnectionState.Disconnected);
}

/// <summary>
/// Built-in provider factory for <see cref="Z21OccupancyFeedbackSource"/>.
/// </summary>
public sealed class Z21OccupancyFeedbackSourceProvider(IZ21 z21) : IFeedbackSourceProvider
{
    private readonly IZ21 _z21 = z21 ?? throw new ArgumentNullException(nameof(z21));

    public string ProviderKey => Z21OccupancyFeedbackSource.ProviderKeyName;

    public FeedbackSourceType SourceType => FeedbackSourceType.Occupancy;

    public IFeedbackSource Create(FeedbackSourceConfig config) => new Z21OccupancyFeedbackSource(_z21, config);
}
