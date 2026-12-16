// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Feedback.Base;

using Domain;

/// <summary>
/// Normalized runtime configuration passed to <see cref="IFeedbackSourceProvider.Create"/>.
/// </summary>
public sealed record FeedbackSourceConfig(
    string SourceInstanceId,
    string DisplayName,
    FeedbackSourceType SourceType,
    string ProviderKey,
    IReadOnlyList<FeedbackPortMapping> PortMappings,
    IReadOnlyList<FeedbackVehicleBinding> VehicleBindings,
    TimeSpan CoalescingWindow,
    string ConfigFingerprint);
