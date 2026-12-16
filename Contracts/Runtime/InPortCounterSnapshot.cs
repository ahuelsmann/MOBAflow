// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Contracts.Runtime;

using Domain;

/// <summary>Immutable application-lifetime statistics for one feedback input.</summary>
/// <param name="InPort">One-based feedback input.</param>
/// <param name="Count">Number of accepted activations since the last explicit reset.</param>
/// <param name="LastFeedbackTime">Time of the last accepted activation.</param>
/// <param name="LastLapTime">Time between the two most recent accepted activations.</param>
/// <param name="LastSourceType">Source category of the most recent accepted activation, if any.</param>
/// <param name="LastLocomotiveId">Resolved locomotive identifier of the most recent accepted activation, if known.</param>
public sealed record InPortCounterSnapshot(
    uint InPort,
    ulong Count,
    DateTimeOffset? LastFeedbackTime,
    TimeSpan? LastLapTime,
    FeedbackSourceType? LastSourceType = null,
    Guid? LastLocomotiveId = null);
