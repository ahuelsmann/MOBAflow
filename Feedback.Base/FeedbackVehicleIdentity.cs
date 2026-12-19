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
/// Create instances only through <see cref="None"/>, <see cref="Known"/>, <see cref="Unknown"/> and
/// <see cref="Ambiguous"/>, so that a <c>Known</c> identity always carries a locomotive ID.
/// </summary>
public sealed record FeedbackVehicleIdentity
{
    private FeedbackVehicleIdentity(FeedbackVehicleIdentityKind kind, Guid? locomotiveId, string? rawIdentifier)
    {
        Kind = kind;
        LocomotiveId = locomotiveId;
        RawIdentifier = rawIdentifier;
    }

    public static FeedbackVehicleIdentity None { get; } = new(FeedbackVehicleIdentityKind.None, null, null);

    public FeedbackVehicleIdentityKind Kind { get; }

    public Guid? LocomotiveId { get; }

    public string? RawIdentifier { get; }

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
