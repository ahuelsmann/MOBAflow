// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Feedback.Base;

using Domain;

/// <summary>
/// Declares the supported capabilities of a feedback source module.
/// </summary>
public sealed record FeedbackSourceCapabilities(
    FeedbackSourceType SourceType,
    bool SupportsVehicleIdentity,
    bool SupportsOccupancyState,
    bool SupportsMultipleInstances);
