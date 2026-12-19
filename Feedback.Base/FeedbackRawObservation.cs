// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Feedback.Base;

using Domain;

/// <summary>
/// Immutable pre-count observation emitted by an <see cref="IFeedbackSource"/>.
/// Source modules never supply runtime counts or authoritative timestamps.
/// </summary>
public sealed record FeedbackRawObservation(
    string SourceInstanceId,
    FeedbackSourceType SourceType,
    uint InPort,
    FeedbackVehicleIdentity VehicleIdentity,
    Guid CorrelationId,
    long BindingRevision = 0);
