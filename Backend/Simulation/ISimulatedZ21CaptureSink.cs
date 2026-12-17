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
