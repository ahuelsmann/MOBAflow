// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Service.Feedback;

using Domain;
using Moba.Feedback.Base;

/// <summary>
/// Deterministic simulated RFID reader adapter supporting sequence filtering, coalescing windows, and vehicle binding resolution.
/// </summary>
public sealed class SimulatedRfidFeedbackSource(FeedbackSourceConfig config, TimeProvider timeProvider)
    : SimulatedFeedbackSourceBase(
        config,
        timeProvider,
        new FeedbackSourceCapabilities(
            FeedbackSourceType.Rfid,
            SupportsVehicleIdentity: true,
            SupportsOccupancyState: false,
            SupportsMultipleInstances: true))
{
    public const string ProviderKeyName = "simulated-rfid";

    public void SubmitTagRead(
        string technicalChannel,
        string? tagId,
        long sequence,
        bool isReconnectSnapshot = false,
        Guid? correlationId = null)
    {
        if (string.IsNullOrWhiteSpace(tagId))
        {
            return;
        }

        var normalizedTag = tagId.Trim();
        SubmitFrame(
            technicalChannel,
            sequence,
            normalizedTag,
            bindings => FeedbackVehicleResolver.Resolve(normalizedTag, FeedbackSourceType.Rfid, bindings),
            isPresent: true,
            isReconnectSnapshot: isReconnectSnapshot,
            correlationId: correlationId);
    }
}

/// <summary>
/// Built-in provider factory for <see cref="SimulatedRfidFeedbackSource"/>.
/// </summary>
public sealed class SimulatedRfidFeedbackSourceProvider(TimeProvider timeProvider) : IFeedbackSourceProvider
{
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

    public string ProviderKey => SimulatedRfidFeedbackSource.ProviderKeyName;

    public FeedbackSourceType SourceType => FeedbackSourceType.Rfid;

    public IFeedbackSource Create(FeedbackSourceConfig config) => new SimulatedRfidFeedbackSource(config, _timeProvider);
}
