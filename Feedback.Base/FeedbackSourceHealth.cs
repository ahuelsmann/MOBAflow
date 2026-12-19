// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Feedback.Base;

using Domain;

/// <summary>
/// Live connection and diagnostic state reported by an <see cref="IFeedbackSource"/>.
/// </summary>
public sealed record FeedbackSourceHealth(
    string DisplayName,
    FeedbackSourceConnectionState State,
    string? ErrorCode = null,
    string? ErrorMessage = null);
