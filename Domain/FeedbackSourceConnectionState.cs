// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Domain;

/// <summary>
/// Live connection and health state of a configured feedback source instance.
/// </summary>
public enum FeedbackSourceConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Faulted
}
