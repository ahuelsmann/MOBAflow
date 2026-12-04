// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Speech.Base;

/// <summary>Categories of user-visible speech output diagnostics.</summary>
public enum SpeechDiagnosticKind
{
    /// <summary>A configured provider ID is missing or unregistered, so the default local provider was selected.</summary>
    UnknownProvider,
    /// <summary>The selected provider was unavailable, so a local fallback provider spoke the announcement.</summary>
    FallbackUsed,
    /// <summary>No speech provider could speak the announcement, so it was skipped.</summary>
    AnnouncementSkipped,
    /// <summary>The audio cache could not be read or written, so speech continued without cache persistence.</summary>
    CacheUnavailable
}

/// <summary>Display-safe diagnostic entry produced by <see cref="SpeechOutput"/>.</summary>
public sealed record SpeechDiagnostic(
    SpeechDiagnosticKind Kind,
    DateTimeOffset Timestamp,
    string ProviderId,
    string? FallbackProviderId,
    string Message);

/// <summary>Event payload carrying a <see cref="SpeechDiagnostic"/> entry.</summary>
public sealed class SpeechDiagnosticEventArgs(SpeechDiagnostic diagnostic) : EventArgs
{
    /// <summary>Recorded diagnostic entry.</summary>
    public SpeechDiagnostic Diagnostic { get; } = diagnostic ?? throw new ArgumentNullException(nameof(diagnostic));
}
