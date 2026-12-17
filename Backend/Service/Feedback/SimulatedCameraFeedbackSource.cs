// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Service.Feedback;

using Domain;
using Moba.Feedback.Base;

/// <summary>
/// Deterministic simulated track camera adapter supporting multi-frame pass coalescing,
/// multi-label ambiguity detection, occupancy transitions, and vehicle binding resolution.
/// </summary>
public sealed class SimulatedCameraFeedbackSource(FeedbackSourceConfig config, TimeProvider timeProvider)
    : SimulatedFeedbackSourceBase(
        config,
        timeProvider,
        new FeedbackSourceCapabilities(
            FeedbackSourceType.Camera,
            SupportsVehicleIdentity: true,
            SupportsOccupancyState: true,
            SupportsMultipleInstances: true))
{
    public const string ProviderKeyName = "simulated-camera";

    public void SubmitDetection(
        string technicalChannel,
        IReadOnlyList<string> labels,
        long sequence,
        bool isPresent = true,
        bool isReconnectSnapshot = false,
        Guid? correlationId = null,
        string? passId = null)
    {
        ArgumentNullException.ThrowIfNull(labels);

        var distinctLabels = labels
            .Where(label => !string.IsNullOrWhiteSpace(label))
            .Select(label => label.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(label => label, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        // Coalesce consecutive frames of the same continuous camera pass regardless of whether
        // recognition labels refine mid-pass; callers can supply passId to distinguish back-to-back tracks.
        var hasExplicitPassId = !string.IsNullOrWhiteSpace(passId);
        var signature = !isPresent
            ? string.Empty
            : hasExplicitPassId
                ? $"pass:{passId!.Trim()}"
                : "present";

        SubmitFrame(
            technicalChannel,
            sequence,
            signature,
            bindings => ResolveLabels(distinctLabels, bindings),
            isPresent: isPresent,
            isReconnectSnapshot: isReconnectSnapshot,
            correlationId: correlationId,
            persistPassUntilDeparture: isPresent && hasExplicitPassId);
    }

    private static FeedbackVehicleIdentity ResolveLabels(
        string[] distinctLabels,
        IReadOnlyList<FeedbackVehicleBinding> bindings) =>
        distinctLabels.Length switch
        {
            0 => FeedbackVehicleIdentity.None,
            1 => FeedbackVehicleResolver.Resolve(distinctLabels[0], FeedbackSourceType.Camera, bindings),
            _ => FeedbackVehicleIdentity.Ambiguous(string.Join(", ", distinctLabels))
        };
}

/// <summary>
/// Built-in provider factory for <see cref="SimulatedCameraFeedbackSource"/>.
/// </summary>
public sealed class SimulatedCameraFeedbackSourceProvider(TimeProvider timeProvider) : IFeedbackSourceProvider
{
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

    public string ProviderKey => SimulatedCameraFeedbackSource.ProviderKeyName;

    public FeedbackSourceType SourceType => FeedbackSourceType.Camera;

    public IFeedbackSource Create(FeedbackSourceConfig config) => new SimulatedCameraFeedbackSource(config, _timeProvider);
}
