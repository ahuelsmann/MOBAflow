// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Domain;

/// <summary>
/// Maps a source-local technical channel (R-BUS input, reader channel, camera zone)
/// to a 1-based logical project InPort.
/// </summary>
public sealed class FeedbackPortMapping
{
    public string TechnicalChannel { get; set; } = string.Empty;

    public uint InPort { get; set; }

    /// <summary>
    /// Opt-in flag allowing multiple source mappings to target the same logical InPort.
    /// Sharing an InPort requires every mapping on that InPort to set true.
    /// </summary>
    public bool AllowSharedInPort { get; set; }
}
