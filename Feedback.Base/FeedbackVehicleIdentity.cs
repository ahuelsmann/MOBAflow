// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Feedback.Base;

/// <summary>
/// Outcome of resolving a technical tag or vision identifier against project vehicle bindings.
/// </summary>
public enum FeedbackVehicleIdentityKind
{
    None,
    Known,
    Unknown,
    Ambiguous
}

/// <summary>
/// Discriminated vehicle identity carried on normalized feedback observations.
/// </summary>
public sealed record FeedbackVehicleIdentity(
    FeedbackVehicleIdentityKind Kind,
    Guid? LocomotiveId = null,
    string? RawIdentifier = null)
{
    public static FeedbackVehicleIdentity None { get; } = new(FeedbackVehicleIdentityKind.None);

    public static FeedbackVehicleIdentity Known(Guid locomotiveId, string? rawIdentifier = null)
    {
        if (locomotiveId == Guid.Empty)
        {
            throw new ArgumentException("LocomotiveId must not be empty.", nameof(locomotiveId));
        }

        return new FeedbackVehicleIdentity(FeedbackVehicleIdentityKind.Known, locomotiveId, rawIdentifier);
    }

    public static FeedbackVehicleIdentity Unknown(string rawIdentifier)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rawIdentifier);
        return new FeedbackVehicleIdentity(FeedbackVehicleIdentityKind.Unknown, null, rawIdentifier);
    }

    public static FeedbackVehicleIdentity Ambiguous(string? rawIdentifier = null) =>
        new(FeedbackVehicleIdentityKind.Ambiguous, null, rawIdentifier);
}
