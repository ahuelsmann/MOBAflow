// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Feedback.Base;

using Domain;

/// <summary>
/// Platform-neutral contract for modular feedback source adapters (Occupancy, RFID, Camera, and future sensors).
/// Implementations normalize sensor signals into <see cref="FeedbackRawObservation"/> records without owning counters or authoritative timestamps.
/// </summary>
public interface IFeedbackSource : IDisposable
{
    string SourceInstanceId { get; }

    FeedbackSourceType SourceType { get; }

    FeedbackSourceCapabilities Capabilities { get; }

    FeedbackSourceHealth CurrentHealth { get; }

    /// <summary>Raised when the source accepts a deduplicated observation for a mapped 1-based logical InPort.</summary>
    event Action<FeedbackRawObservation>? ObservationProduced;

    /// <summary>Raised when an occupancy-capable source observes a channel occupancy transition.</summary>
    event Action<FeedbackOccupancyChanged>? OccupancyChanged;

    /// <summary>Raised when the module's connection or fault state changes.</summary>
    event Action<FeedbackSourceHealth>? HealthChanged;

    /// <summary>Refreshes vehicle identity bindings in place without interrupting the live source connection or deduplication state.</summary>
    void UpdateVehicleBindings(IReadOnlyList<FeedbackVehicleBinding> bindings);
}
