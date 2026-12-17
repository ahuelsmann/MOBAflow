// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Service;

using Contracts.Runtime;
using Domain;

/// <summary>
/// Formats modular feedback source health summaries using operator-readable display names without exposing internal instance IDs.
/// </summary>
internal static class FeedbackSourceStatusFormatter
{
    public static string FormatSummary(IReadOnlyList<FeedbackSourceStatusSnapshot> sources)
    {
        if (sources is null || sources.Count == 0)
        {
            return "No feedback modules active";
        }

        return string.Join("; ", sources.Select(FormatSingle));
    }

    public static string FormatSingle(FeedbackSourceStatusSnapshot source)
    {
        var name = string.IsNullOrWhiteSpace(source.DisplayName) ? source.SourceType.ToString() : source.DisplayName.Trim();
        if (source.State is FeedbackSourceConnectionState.Faulted or FeedbackSourceConnectionState.Disconnected)
        {
            var reason = string.IsNullOrWhiteSpace(source.ErrorMessage) ? source.ErrorCode : source.ErrorMessage;
            return string.IsNullOrWhiteSpace(reason)
                ? $"{name} ({source.State})"
                : $"{name} ({source.State}: {reason})";
        }

        return $"{name} ({source.State})";
    }
}
