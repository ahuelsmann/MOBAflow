// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Feedback.Base;

/// <summary>
/// Occupancy state transition emitted by an active occupancy-capable <see cref="IFeedbackSource"/>.
/// </summary>
public sealed record FeedbackOccupancyChanged(
    string SourceInstanceId,
    uint InPort,
    bool IsOccupied,
    Guid CorrelationId,
    string? TechnicalChannel = null,
    long? SourceConnectionEpoch = null);
