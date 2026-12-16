// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Simulation;

/// <summary>How the simulated Z21 handled a received frame.</summary>
public enum SimulatedZ21FrameOutcome
{
    /// <summary>The frame was understood and applied.</summary>
    Accepted,

    /// <summary>The frame is malformed (length, header, checksum, address or marker) and got no reply.</summary>
    Rejected,

    /// <summary>The frame is a known command the simulator does not model yet; it got no reply.</summary>
    NotModelled,

    /// <summary>The frame is unknown; like a real Z21 the simulator ignores it.</summary>
    Unhandled,

    /// <summary>
    /// The frame is well-formed but uses a mode the simulator does not support, for example a 14- or 28-step drive;
    /// it got no reply and changed no state.
    /// </summary>
    Unsupported
}

/// <summary>The observable state of the simulated Z21.</summary>
/// <param name="TrackPowerOn">Whether track power is on.</param>
/// <param name="EmergencyStop">Whether the emergency stop is active.</param>
/// <param name="BroadcastFlags">The broadcast flags of the connected client.</param>
public sealed record SimulatedZ21State(bool TrackPowerOn, bool EmergencyStop, uint BroadcastFlags);

/// <summary>The stored drive state of one locomotive in the simulated Z21 (128 speed steps).</summary>
/// <param name="Address">The DCC address, 1-9999.</param>
/// <param name="Forward">The direction bit R.</param>
/// <param name="RawSpeed">The raw speed value V: 0 stop, 1 emergency stop, 2-127 step V - 1.</param>
/// <param name="Functions">The function bits: bit n is function Fn (F0-F31).</param>
public sealed record SimulatedZ21LocoState(int Address, bool Forward, byte RawSpeed, uint Functions = 0);

/// <summary>The stored position of one accessory decoder address in the simulated Z21; never-switched addresses are not listed.</summary>
/// <param name="DecoderAddress">The one-based accessory decoder address (FAdr + 1).</param>
/// <param name="Position">The reported position ZZ: 1 for output P = 0, 2 for output P = 1.</param>
public sealed record SimulatedZ21TurnoutState(int DecoderAddress, int Position);

/// <summary>How the simulated Z21 understood an accepted drive frame; a diagnosis aid, not an oracle.</summary>
/// <param name="Address">The DCC address, 1-9999.</param>
/// <param name="LongForm">Whether Adr_MSB carried the <c>0xC0</c> long-address marker.</param>
/// <param name="Forward">The direction bit R.</param>
/// <param name="RawSpeed">The raw speed value V.</param>
/// <param name="SpeedStep">The speed step: 0 for V = 0 and V = 1, otherwise V - 1.</param>
/// <param name="EmergencyStop">Whether V = 1, the emergency stop of this locomotive.</param>
public sealed record SimulatedZ21DecodedDrive(
    int Address, bool LongForm, bool Forward, byte RawSpeed, int SpeedStep, bool EmergencyStop);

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
public sealed record SimulatedZ21LogEntry(long Sequence, SimulatedZ21FrameOutcome Outcome, string Description)
{
    /// <summary>Gets when the simulator received the datagram.</summary>
    public DateTimeOffset ReceivedAt { get; init; }

    /// <summary>Gets the decoded view of an accepted drive frame; null for every other frame.</summary>
    public SimulatedZ21DecodedDrive? Drive { get; init; }
}

/// <summary>The result of applying one frame to the simulated Z21.</summary>
/// <param name="Outcome">How the frame was handled.</param>
/// <param name="Description">What the simulator understood or why it refused the frame.</param>
/// <param name="Replies">The datagrams the simulated Z21 sends back, in order.</param>
public sealed record SimulatedZ21FrameResult(
    SimulatedZ21FrameOutcome Outcome, string Description, IReadOnlyList<ReadOnlyMemory<byte>> Replies)
{
    /// <summary>Gets the decoded view of an accepted drive frame; null for every other frame.</summary>
    public SimulatedZ21DecodedDrive? Drive { get; init; }

    /// <summary>
    /// Gets a value indicating whether the frame ended the client's subscription (<c>LAN_LOGOFF</c>): replies that
    /// are still queued for the client are discarded.
    /// </summary>
    public bool EndsSubscription { get; init; }
}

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

    /// <summary>Returns the stored state of every locomotive the simulator knows, ordered by address.</summary>
    IReadOnlyList<SimulatedZ21LocoState> GetLocos();

    /// <summary>Returns the locomotives the client subscribed to, oldest subscription first.</summary>
    IReadOnlyList<int> GetSubscribedLocos();

    /// <summary>Returns the stored position of every accessory address that was switched, ordered by address.</summary>
    IReadOnlyList<SimulatedZ21TurnoutState> GetTurnouts();
}
