// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Contracts.Runtime;

using Domain;

/// <summary>
/// Immutable status projection for one active feedback source module in the runtime snapshot.
/// </summary>
public sealed record FeedbackSourceStatusSnapshot(
    string SourceInstanceId,
    string DisplayName,
    FeedbackSourceType SourceType,
    FeedbackSourceConnectionState State,
    string? ErrorCode = null,
    string? ErrorMessage = null);
