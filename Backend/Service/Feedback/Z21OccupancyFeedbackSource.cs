// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Service.Feedback;

using Domain;
using Interface;
using Moba.Feedback.Base;

/// <summary>
/// Adapts the R-BUS occupancy feedback of one <see cref="IZ21"/> into the modular feedback contract.
/// Each <c>IZ21.Received</c> notification with a positive <see cref="FeedbackResult.InPort"/> becomes
/// exactly one synchronous <see cref="FeedbackRawObservation"/> with the packet's correlation id; filtering,
/// timestamps and counting stay with the consumer.
/// </summary>
public sealed class Z21OccupancyFeedbackSource : IFeedbackSource
{
    /// <summary>Source id of the implicit Z21 R-BUS occupancy source of a project runtime.</summary>
    public const string DefaultSourceInstanceId = "__default-z21-rbus__";

    private const string DisplayName = "Z21 R-BUS";

    private readonly IZ21 _z21;
    private volatile bool _disposed;

    /// <summary>Subscribes to <paramref name="z21"/> until <see cref="Dispose"/>; the Z21 itself is not owned.</summary>
    public Z21OccupancyFeedbackSource(IZ21 z21)
    {
        ArgumentNullException.ThrowIfNull(z21);
        _z21 = z21;
        _z21.Received += OnReceived;
        _z21.OnConnectedChanged += OnConnectedChanged;
    }

    /// <inheritdoc />
    public string SourceInstanceId => DefaultSourceInstanceId;

    /// <inheritdoc />
    public FeedbackSourceType SourceType => FeedbackSourceType.Occupancy;

    /// <inheritdoc />
    public FeedbackSourceCapabilities Capabilities { get; } =
        new(FeedbackSourceType.Occupancy, SupportsVehicleIdentity: false, SupportsOccupancyState: false,
            SupportsMultipleInstances: false);

    /// <inheritdoc />
    public FeedbackSourceHealth CurrentHealth => HealthFor(_z21.IsConnected);

    /// <inheritdoc />
    public event Action<FeedbackRawObservation>? ObservationProduced;

    /// <inheritdoc />
    /// <remarks>The Z21 adapter reports activations only; it never raises occupancy state changes.</remarks>
    public event Action<FeedbackOccupancyChanged>? OccupancyChanged
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public event Action<FeedbackSourceHealth>? HealthChanged;

    /// <inheritdoc />
    /// <remarks>R-BUS occupancy carries no vehicle identity, so bindings do not apply.</remarks>
    public void UpdateVehicleBindings(IReadOnlyList<FeedbackVehicleBinding> bindings) =>
        ArgumentNullException.ThrowIfNull(bindings);

    /// <summary>Unsubscribes from the Z21; a notification already in flight produces no observation.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _z21.Received -= OnReceived;
        _z21.OnConnectedChanged -= OnConnectedChanged;
    }

    private void OnReceived(FeedbackResult feedback)
    {
        if (_disposed || feedback.InPort <= 0) return;
        ObservationProduced?.Invoke(new FeedbackRawObservation(
            DefaultSourceInstanceId,
            FeedbackSourceType.Occupancy,
            (uint)feedback.InPort,
            FeedbackVehicleIdentity.None,
            feedback.CorrelationId));
    }

    private void OnConnectedChanged(bool connected)
    {
        if (_disposed) return;
        HealthChanged?.Invoke(HealthFor(connected));
    }

    private static FeedbackSourceHealth HealthFor(bool connected) =>
        new(DisplayName, connected ? FeedbackSourceConnectionState.Connected : FeedbackSourceConnectionState.Disconnected);
}
