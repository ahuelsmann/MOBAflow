// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Speech.Base;

/// <summary>Result of a speech health check: provider availability plus a recent fallback or skipped announcement.</summary>
/// <param name="ProviderId">The provider the check ran against, or null when none is registered.</param>
/// <param name="IsAvailable">Whether the selected provider reports itself available.</param>
/// <param name="RecentIssue"><see cref="SpeechDiagnosticKind.FallbackUsed"/> or <see cref="SpeechDiagnosticKind.AnnouncementSkipped"/> when one happened recently.</param>
public sealed record SpeechHealthStatus(string? ProviderId, bool IsAvailable, SpeechDiagnosticKind? RecentIssue);

/// <summary>Checks the currently selected provider without synthesis or playback.</summary>
public sealed class SpeechHealthCheck(SpeechOutput output, TimeProvider? timeProvider = null)
{
    /// <summary>How long a fallback or skipped announcement keeps the speech health marked.</summary>
    public static readonly TimeSpan RecentIssueWindow = TimeSpan.FromMinutes(10);

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    /// <summary>Gets the provider used by the current selection.</summary>
    public string? ProviderId => output.ResolveProvider()?.Id;

    /// <summary>Checks availability through the same selection used by announcements.</summary>
    public async Task<bool> TestConnectivityAsync(CancellationToken cancellationToken = default) =>
        (await CheckAsync(cancellationToken).ConfigureAwait(false)).IsAvailable;

    /// <summary>Checks availability and reports a recent fallback or skipped announcement for the selected provider.</summary>
    public async Task<SpeechHealthStatus> CheckAsync(CancellationToken cancellationToken = default)
    {
        var provider = output.ResolveProvider();
        var isAvailable = provider is not null &&
            (await provider.GetCapabilitiesAsync(cancellationToken).ConfigureAwait(false)).IsAvailable;
        return new SpeechHealthStatus(provider?.Id, isAvailable, FindRecentIssue(provider?.Id));
    }

    private SpeechDiagnosticKind? FindRecentIssue(string? providerId)
    {
        var diagnostic = output.LastDiagnostic;
        if (diagnostic is null || _timeProvider.GetUtcNow() - diagnostic.Timestamp > RecentIssueWindow)
        {
            return null;
        }

        return diagnostic.Kind switch
        {
            SpeechDiagnosticKind.FallbackUsed when diagnostic.ProviderId == providerId => diagnostic.Kind,
            SpeechDiagnosticKind.AnnouncementSkipped => diagnostic.Kind,
            _ => null
        };
    }
}
