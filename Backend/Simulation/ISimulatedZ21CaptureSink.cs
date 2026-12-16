// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Simulation;

/// <summary>Receives every datagram one simulated Z21 captured, in capture order.</summary>
public interface ISimulatedZ21CaptureSink
{
    /// <summary>
    /// Takes over one captured datagram. The simulated Z21 calls this inside its serialized section, so an
    /// implementation must only queue the entry: it must not wait, do I/O or call back.
    /// </summary>
    /// <param name="frame">The datagram exactly as the app sent it.</param>
    /// <param name="entry">What the simulated Z21 understood or why it refused the datagram.</param>
    void Capture(SimulatedZ21WireFrame frame, SimulatedZ21LogEntry entry);
}

/// <summary>What the log file of the simulated Z21 is doing, for the UI.</summary>
public interface ISimulatedZ21LogFileStatus
{
    /// <summary>Gets a value indicating whether this run writes a log file.</summary>
    bool IsEnabled { get; }

    /// <summary>Gets the path of the file, or null before the first command.</summary>
    string? FilePath { get; }

    /// <summary>Gets why the log ended early, or null while it works.</summary>
    string? EndReason { get; }
}
