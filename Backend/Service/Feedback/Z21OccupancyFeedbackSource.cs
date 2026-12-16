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
    private readonly (int RawInPort, string Channel, uint LogicalInPort)[] _sharedExplicitMappings;
    private readonly Dictionary<int, long> _liveSequenceByGroup = [];
    private FeedbackSourceHealth _currentHealth;
    private bool _disposed;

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
        _sharedExplicitMappings = isDefaultOneToOne
            ? []
            : config.PortMappings
                .Where(mapping =>
                    mapping.AllowSharedInPort
                    && mapping.InPort > 0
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
        _z21.OnConnectionLost += OnZ21ConnectionLost;
        if (_z21 is Z21 concreteZ21)
        {
            concreteZ21.RBusStationaryOccupied += OnZ21StationaryOccupied;
            concreteZ21.RBusGroupSnapshotReceived += OnZ21GroupSnapshotReceived;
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

    internal void SeedInitialOccupancy()
    {
        if (IsDisposed() || _z21 is not Z21 concreteZ21)
        {
            return;
        }

        Dictionary<int, long> baselineSequences;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            baselineSequences = new Dictionary<int, long>(_liveSequenceByGroup);
        }

        foreach (var (groupNumber, activePorts) in concreteZ21.GetReportedRBusGroups())
        {
            if (IsDisposed() || !IsSeedGroupCurrent(groupNumber, baselineSequences))
            {
                continue;
            }

            foreach (var rawInPort in activePorts)
            {
                if (!IsSeedGroupCurrent(groupNumber, baselineSequences))
                {
                    break;
                }

                EmitOccupiedSnapshotOnly(rawInPort, Guid.NewGuid());
            }

            if (IsSeedGroupCurrent(groupNumber, baselineSequences))
            {
                EmitSharedClearSnapshotsForGroup(groupNumber, activePorts.ToHashSet());
            }
        }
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
        }

        _z21.Received -= OnZ21Received;
        _z21.FeedbackReleased -= OnZ21FeedbackReleased;
        _z21.OnConnectedChanged -= OnZ21ConnectedChanged;
        _z21.OnConnectionLost -= OnZ21ConnectionLost;
        if (_z21 is Z21 concreteZ21)
        {
            concreteZ21.RBusStationaryOccupied -= OnZ21StationaryOccupied;
            concreteZ21.RBusGroupSnapshotReceived -= OnZ21GroupSnapshotReceived;
        }
    }

    private void OnZ21StationaryOccupied(int rawInPort, Guid correlationId)
    {
        if (rawInPort <= 0 || IsDisposed())
        {
            return;
        }

        RecordLiveGroupActivity((rawInPort - 1) / Protocol.Z21FeedbackParser.InputsPerGroup);
        EmitOccupiedSnapshotOnly(rawInPort, correlationId == Guid.Empty ? Guid.NewGuid() : correlationId);
    }

    private void OnZ21GroupSnapshotReceived(int groupNumber, IReadOnlySet<int> activeRawPorts)
    {
        if (IsDisposed())
        {
            return;
        }

        RecordLiveGroupActivity(groupNumber);
        EmitSharedClearSnapshotsForGroup(groupNumber, activeRawPorts);
    }

    private void EmitOccupiedSnapshotOnly(int rawInPort, Guid correlationId)
    {
        var channel = rawInPort.ToString(CultureInfo.InvariantCulture);
        foreach (var mappedInPort in ResolveMappedPorts(rawInPort))
        {
            OccupancyChanged?.Invoke(new FeedbackOccupancyChanged(
                SourceInstanceId,
                mappedInPort,
                IsOccupied: true,
                correlationId,
                channel));
        }
    }

    private void EmitSharedClearSnapshotsForGroup(int groupNumber, IReadOnlySet<int> activeRawPorts)
    {
        if (_isDefaultOneToOne || _sharedExplicitMappings.Length == 0)
        {
            return;
        }

        foreach (var (rawInPort, channel, mappedInPort) in _sharedExplicitMappings)
        {
            var rawGroup = (rawInPort - 1) / Protocol.Z21FeedbackParser.InputsPerGroup;
            if (rawGroup != groupNumber || activeRawPorts.Contains(rawInPort))
            {
                continue;
            }

            OccupancyChanged?.Invoke(new FeedbackOccupancyChanged(
                SourceInstanceId,
                mappedInPort,
                IsOccupied: false,
                Guid.NewGuid(),
                channel));
        }
    }

    private void OnZ21Received(FeedbackResult feedback)
    {
        if (feedback.InPort <= 0 || IsDisposed())
        {
            return;
        }

        RecordLiveGroupActivity((feedback.InPort - 1) / Protocol.Z21FeedbackParser.InputsPerGroup);
        var channel = feedback.InPort.ToString(CultureInfo.InvariantCulture);
        foreach (var mappedInPort in ResolveMappedPorts(feedback.InPort))
        {
            ObservationProduced?.Invoke(new FeedbackRawObservation(
                SourceInstanceId,
                FeedbackSourceType.Occupancy,
                mappedInPort,
                FeedbackVehicleIdentity.None,
                feedback.CorrelationId));

            OccupancyChanged?.Invoke(new FeedbackOccupancyChanged(
                SourceInstanceId,
                mappedInPort,
                IsOccupied: true,
                feedback.CorrelationId,
                channel));
        }
    }

    private void OnZ21FeedbackReleased(int rawInPort, Guid correlationId)
    {
        if (rawInPort <= 0 || IsDisposed())
        {
            return;
        }

        RecordLiveGroupActivity((rawInPort - 1) / Protocol.Z21FeedbackParser.InputsPerGroup);
        var channel = rawInPort.ToString(CultureInfo.InvariantCulture);
        var resolvedCorrelation = correlationId == Guid.Empty ? Guid.NewGuid() : correlationId;
        foreach (var mappedInPort in ResolveMappedPorts(rawInPort))
        {
            OccupancyChanged?.Invoke(new FeedbackOccupancyChanged(
                SourceInstanceId,
                mappedInPort,
                IsOccupied: false,
                resolvedCorrelation,
                channel));
        }
    }

    private void RecordLiveGroupActivity(int groupNumber)
    {
        lock (_sync)
        {
            _liveSequenceByGroup[groupNumber] = _liveSequenceByGroup.GetValueOrDefault(groupNumber) + 1;
        }
    }

    private bool IsSeedGroupCurrent(int groupNumber, IReadOnlyDictionary<int, long> baselineSequences)
    {
        lock (_sync)
        {
            return !_disposed
                && _liveSequenceByGroup.GetValueOrDefault(groupNumber) == baselineSequences.GetValueOrDefault(groupNumber);
        }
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
        UpdateHealth(isConnected);
    }

    private void OnZ21ConnectionLost()
    {
        UpdateHealth(isConnected: false);
    }

    private void UpdateHealth(bool isConnected)
    {
        FeedbackSourceHealth updated;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            var nextState = isConnected
                ? FeedbackSourceConnectionState.Connected
                : FeedbackSourceConnectionState.Disconnected;
            if (_currentHealth.State == nextState)
            {
                return;
            }

            _currentHealth = CreateHealth(_currentHealth.DisplayName, isConnected);
            updated = _currentHealth;
        }

        HealthChanged?.Invoke(updated);
    }

    private bool IsDisposed()
    {
        lock (_sync)
        {
            return _disposed;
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
