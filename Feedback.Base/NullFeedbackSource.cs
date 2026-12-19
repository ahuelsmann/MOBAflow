// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Feedback.Base;

using Domain;

/// <summary>
/// Deterministic no-op <see cref="IFeedbackSource"/> used for unconfigured, disabled, or suppressed faulted sources.
/// </summary>
public sealed class NullFeedbackSource : IFeedbackSource
{
    public NullFeedbackSource(
        string sourceInstanceId,
        string displayName,
        FeedbackSourceType sourceType,
        FeedbackSourceHealth? health = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceInstanceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);

        SourceInstanceId = sourceInstanceId;
        SourceType = sourceType;
        Capabilities = new FeedbackSourceCapabilities(sourceType, false, false, true);
        CurrentHealth = health ?? new FeedbackSourceHealth(displayName, FeedbackSourceConnectionState.Disconnected);
    }

    public string SourceInstanceId { get; }

    public FeedbackSourceType SourceType { get; }

    public FeedbackSourceCapabilities Capabilities { get; }

    public FeedbackSourceHealth CurrentHealth { get; }

    public event Action<FeedbackRawObservation>? ObservationProduced
    {
        add { }
        remove { }
    }

    public event Action<FeedbackOccupancyChanged>? OccupancyChanged
    {
        add { }
        remove { }
    }

    public event Action<FeedbackSourceHealth>? HealthChanged
    {
        add { }
        remove { }
    }

    public void UpdateVehicleBindings(IReadOnlyList<FeedbackVehicleBinding> bindings)
    {
    }

    public void Dispose()
    {
    }
}
