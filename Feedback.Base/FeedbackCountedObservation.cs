// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Feedback.Base;

using Domain;

/// <summary>
/// Immutable post-acceptance observation emitted by the central counter owner.
/// Carries the shared normalized core (InPort, Count, ObservedAtUtc) plus source and vehicle metadata.
/// </summary>
public sealed record FeedbackCountedObservation(
    uint InPort,
    ulong Count,
    DateTimeOffset ObservedAtUtc,
    TimeSpan? LastLapTime,
    FeedbackSourceType SourceType,
    string SourceInstanceId,
    Guid CorrelationId,
    FeedbackVehicleIdentity VehicleIdentity,
    long Generation = 0,
    long InputRevision = 0,
    long MappingRevision = 0,
    long VehicleBindingRevision = 0,
    bool RequiresVehicleBindingMatch = false);
