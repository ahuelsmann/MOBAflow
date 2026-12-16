// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Service.Feedback;

using Domain;
using Moba.Feedback.Base;

/// <summary>
/// Resolves technical RFID tag IDs or camera labels against project <see cref="FeedbackVehicleBinding"/> entries.
/// </summary>
public static class FeedbackVehicleResolver
{
    public static FeedbackVehicleIdentity Resolve(
        string? rawIdentifier,
        FeedbackSourceType sourceType,
        IReadOnlyList<FeedbackVehicleBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);

        if (string.IsNullOrWhiteSpace(rawIdentifier))
        {
            return FeedbackVehicleIdentity.None;
        }

        var normalized = rawIdentifier.Trim();
        var matchedLocomotives = bindings
            .Where(binding =>
                binding is not null &&
                binding.LocomotiveId != Guid.Empty &&
                (binding.SourceType is null || binding.SourceType == sourceType) &&
                string.Equals(binding.RawIdentifier?.Trim(), normalized, StringComparison.OrdinalIgnoreCase))
            .Select(binding => binding.LocomotiveId)
            .Distinct()
            .Take(2)
            .ToArray();

        return matchedLocomotives.Length switch
        {
            0 => FeedbackVehicleIdentity.Unknown(normalized),
            1 => FeedbackVehicleIdentity.Known(matchedLocomotives[0], normalized),
            _ => FeedbackVehicleIdentity.Ambiguous(normalized)
        };
    }
}
