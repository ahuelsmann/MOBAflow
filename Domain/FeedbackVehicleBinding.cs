// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Domain;

/// <summary>
/// Maps a technical RFID tag or camera recognition label to a stable project locomotive.
/// </summary>
public sealed class FeedbackVehicleBinding
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string RawIdentifier { get; set; } = string.Empty;

    public Guid LocomotiveId { get; set; }

    public FeedbackSourceType? SourceType { get; set; }
}
