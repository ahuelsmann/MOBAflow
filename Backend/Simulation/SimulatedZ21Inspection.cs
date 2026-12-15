// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Simulation;

/// <summary>How the simulated Z21 handled a received frame.</summary>
public enum SimulatedZ21FrameOutcome
{
    /// <summary>The frame was understood and applied.</summary>
    Accepted,

    /// <summary>The frame is malformed (length, header or checksum) and got no reply.</summary>
    Rejected,

    /// <summary>The frame is a known command the simulator does not model yet; it got no reply.</summary>
    NotModelled,

    /// <summary>The frame is unknown; like a real Z21 the simulator ignores it.</summary>
    Unhandled
}

/// <summary>The observable state of the simulated Z21.</summary>
/// <param name="TrackPowerOn">Whether track power is on.</param>
/// <param name="EmergencyStop">Whether the emergency stop is active.</param>
/// <param name="BroadcastFlags">The broadcast flags of the connected client.</param>
public sealed record SimulatedZ21State(bool TrackPowerOn, bool EmergencyStop, uint BroadcastFlags);

/// <summary>
/// A datagram exactly as the app sent it, captured before any parsing. This, not the decoded log, is the
/// oracle for encoder acceptance tests.
/// </summary>
/// <param name="Sequence">The 1-based capture sequence number.</param>
/// <param name="ReceivedAt">When the simulator received the datagram.</param>
/// <param name="Data">A private copy of the datagram bytes.</param>
public sealed record SimulatedZ21WireFrame(long Sequence, DateTimeOffset ReceivedAt, ReadOnlyMemory<byte> Data);

/// <summary>The simulator's interpretation of a captured datagram; a diagnosis aid, not an oracle.</summary>
/// <param name="Sequence">The capture sequence number of the datagram.</param>
/// <param name="Outcome">How the datagram was handled.</param>
/// <param name="Description">What the simulator understood or why it refused the datagram.</param>
public sealed record SimulatedZ21LogEntry(long Sequence, SimulatedZ21FrameOutcome Outcome, string Description);

/// <summary>The result of applying one frame to the simulated Z21.</summary>
/// <param name="Outcome">How the frame was handled.</param>
/// <param name="Description">What the simulator understood or why it refused the frame.</param>
/// <param name="Replies">The datagrams the simulated Z21 sends back, in order.</param>
public sealed record SimulatedZ21FrameResult(
    SimulatedZ21FrameOutcome Outcome, string Description, IReadOnlyList<ReadOnlyMemory<byte>> Replies);

/// <summary>Read access to what the simulated Z21 received and how it reacted, for tests, UI and agents.</summary>
public interface ISimulatedZ21Inspector
{
    /// <summary>Gets the number of replies dropped because the reply queue was full.</summary>
    long DroppedReplyCount { get; }

    /// <summary>
    /// Gets the number of the oldest captured datagrams evicted to keep the wire capture and the decoded log bounded;
    /// the sequence numbers of the kept entries show where the gap is.
    /// </summary>
    long EvictedCaptureCount { get; }

    /// <summary>Returns a snapshot of the captured datagrams in capture order.</summary>
    IReadOnlyList<SimulatedZ21WireFrame> GetWireFrames();

    /// <summary>Returns a snapshot of the decoded log in capture order.</summary>
    IReadOnlyList<SimulatedZ21LogEntry> GetLog();

    /// <summary>Returns the current device state.</summary>
    SimulatedZ21State GetState();
}
