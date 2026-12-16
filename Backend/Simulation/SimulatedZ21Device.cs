// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Simulation;

using Protocol;

using System.Buffers.Binary;
using System.Globalization;

/// <summary>
/// The state machine of the simulated Z21 (Z21 LAN protocol). It answers the queries the app sends on connect,
/// switches track power and the emergency stop, drives locomotives (128 speed steps) and stores the client's broadcast
/// flags and loco subscriptions. Malformed frames are rejected without a reply.
/// <para>
/// Reply rules: a command's own notification (for example <c>LAN_X_BC_STOPPED</c>) always goes to the requester, the
/// only client of the simulator; <c>LAN_SYSTEMSTATE_DATACHANGED</c> is broadcast under flag <c>0x100</c> only when the
/// central state changed; <c>LAN_X_LOCO_INFO</c> after a drive goes out only when the loco changed and the client has
/// flag <c>0x01</c> plus a subscription for it, or flag <c>0x00010000</c>.
/// </para>
/// <para>
/// Simulator policies where the spec is silent: drives during the emergency stop or with track power off are stored as
/// sent; a never-driven loco reports forward, V = 0, 128 steps; <c>C0 03</c> is the same loco as <c>00 03</c>.
/// </para>
/// Functions and accessories are not modelled yet. Not thread-safe: the transport serializes calls.
/// </summary>
public sealed class SimulatedZ21Device
{
    /// <summary>The serial number the simulated Z21 reports.</summary>
    public const uint SerialNumber = 0x0047_6021;

    /// <summary>The firmware version the simulated Z21 reports (BCD, V1.43).</summary>
    public const uint FirmwareVersion = 0x0000_0143;

    private const byte GetStatusDb0 = 0x24;
    private const byte GetVersionDb0 = 0x21;
    private const byte SpeedMode14 = 0x10;
    private const byte SpeedMode28 = 0x12;
    private const byte SpeedMode128 = 0x13;
    private const byte LocoFunctionDb0 = 0xF8;
    private const byte GetLocoInfoDb0 = 0xF0;

    private readonly SimulatedZ21LocoStore _locos = new();
    private byte _centralState;
    private uint _broadcastFlags;

    /// <summary>Gets the current device state.</summary>
    public SimulatedZ21State State => new(
        (_centralState & Z21Protocol.CentralState.TrackVoltageOff) == 0,
        (_centralState & Z21Protocol.CentralState.EmergencyStop) != 0,
        _broadcastFlags);

    /// <summary>Gets the stored state of every known locomotive, ordered by address.</summary>
    public IReadOnlyList<SimulatedZ21LocoState> Locos => _locos.Locos;

    /// <summary>Gets the locomotives the client subscribed to, oldest subscription first.</summary>
    public IReadOnlyList<int> SubscribedLocos => _locos.Subscriptions;

    /// <summary>Gets the stored position of every switched accessory address, ordered by address.</summary>
    public IReadOnlyList<SimulatedZ21TurnoutState> Turnouts => [];

    /// <summary>Starts a new client session: the previous client's flags and loco subscriptions end.</summary>
    public void StartSession() => EndSession();

    /// <summary>Ends the client session: its flags and loco subscriptions end; the loco state stays.</summary>
    public void EndSession()
    {
        _broadcastFlags = 0;
        _locos.ClearSubscriptions();
    }

    /// <summary>Applies one datagram and returns the outcome plus the replies, in order.</summary>
    /// <param name="frame">The complete datagram, including the LAN header.</param>
    public SimulatedZ21FrameResult Apply(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 4)
        {
            return Rejected($"Frame of {frame.Length} bytes is shorter than the 4-byte LAN header");
        }

        var declaredLength = BinaryPrimitives.ReadUInt16LittleEndian(frame);
        if (declaredLength != frame.Length)
        {
            return Rejected($"Declared length {declaredLength} does not match the {frame.Length} received bytes");
        }

        if (frame[3] != 0x00)
        {
            return Rejected($"Header MSB 0x{frame[3]:X2} is not 0x00");
        }

        return frame[2] switch
        {
            Z21Protocol.Header.LAN_SYSTEMSTATE_GETDATA => Query(frame, "LAN_SYSTEMSTATE_GETDATA", SimulatedZ21Replies.SystemState(_centralState)),
            Z21Protocol.Header.LAN_GET_SERIAL_NUMBER => Query(frame, "LAN_GET_SERIAL_NUMBER", SimulatedZ21Replies.SerialNumber(SerialNumber)),
            Z21Protocol.Header.LAN_GET_HWINFO => Query(frame, "LAN_GET_HWINFO", SimulatedZ21Replies.HardwareInfo(FirmwareVersion)),
            Z21Protocol.Header.LAN_GET_BROADCASTFLAGS => Query(frame, "LAN_GET_BROADCASTFLAGS", SimulatedZ21Replies.BroadcastFlags(_broadcastFlags)),
            Z21Protocol.Header.LAN_SET_BROADCASTFLAGS => SetBroadcastFlags(frame),
            Z21Protocol.Header.LAN_LOGOFF => Logoff(frame),
            Z21Protocol.Header.LAN_X_HEADER => ApplyLanX(frame),
            _ => Result(SimulatedZ21FrameOutcome.Unhandled, $"Unknown LAN header 0x{frame[2]:X2}")
        };
    }

    /// <summary>
    /// The command-specific length of a known X-header, checked after the checksum and before any data byte;
    /// null for X-headers the simulator does not know.
    /// </summary>
    private static (string Name, int Length)? KnownXCommand(byte xHeader) => xHeader switch
    {
        Z21Protocol.XHeader.X_TRACK_POWER => ("LAN_X 0x21 command", 7),
        Z21Protocol.XHeader.X_SET_STOP => ("LAN_X_SET_STOP", 6),
        Z21Protocol.XHeader.X_GET_LOCO_INFO => ("LAN_X_GET_LOCO_INFO", 9),
        Z21Protocol.XHeader.X_SET_LOCO_DRIVE => ("LAN_X_SET_LOCO_DRIVE", 10),
        Z21Protocol.XHeader.X_SET_TURNOUT => ("LAN_X_SET_TURNOUT", 9),
        Z21Protocol.XHeader.X_GET_TURNOUT_INFO => ("LAN_X_GET_TURNOUT_INFO", 8),
        Z21Protocol.XHeader.X_SET_EXT_ACCESSORY => ("LAN_X_SET_EXT_ACCESSORY", 10),
        _ => null
    };

    private SimulatedZ21FrameResult ApplyLanX(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 6)
        {
            return Rejected("LAN_X frame has no X-header and checksum");
        }

        byte xor = 0;
        foreach (var value in frame[4..^1])
        {
            xor ^= value;
        }

        if (xor != frame[^1])
        {
            return Rejected($"LAN_X checksum 0x{frame[^1]:X2} does not match 0x{xor:X2}");
        }

        var xHeader = frame[4];
        if (KnownXCommand(xHeader) is { } known && frame.Length != known.Length)
        {
            return Rejected(string.Create(CultureInfo.InvariantCulture,
                $"{known.Name} needs {known.Length} bytes, got {frame.Length}"));
        }

        return xHeader switch
        {
            Z21Protocol.XHeader.X_TRACK_POWER => frame[5] switch
            {
                GetStatusDb0 => Result(SimulatedZ21FrameOutcome.Accepted, "LAN_X_GET_STATUS",
                    SimulatedZ21Replies.StatusChanged(_centralState)),
                GetVersionDb0 => Result(SimulatedZ21FrameOutcome.Accepted, "LAN_X_GET_VERSION", SimulatedZ21Replies.XBusVersionReply()),
                Z21Protocol.TrackPowerDb0.ON => ChangeCentralState("LAN_X_SET_TRACK_POWER_ON", SimulatedZ21Replies.BcTrackPower(on: true),
                    set: 0, clear: Z21Protocol.CentralState.EmergencyStop | Z21Protocol.CentralState.TrackVoltageOff),
                Z21Protocol.TrackPowerDb0.OFF => ChangeCentralState("LAN_X_SET_TRACK_POWER_OFF", SimulatedZ21Replies.BcTrackPower(on: false),
                    set: Z21Protocol.CentralState.TrackVoltageOff, clear: 0),
                _ => Result(SimulatedZ21FrameOutcome.Unhandled, $"Unknown LAN_X 0x21 command 0x{frame[5]:X2}")
            },
            Z21Protocol.XHeader.X_SET_STOP => SetStop(),
            Z21Protocol.XHeader.X_SET_LOCO_DRIVE => ApplyLocoCommand(frame),
            Z21Protocol.XHeader.X_GET_LOCO_INFO => GetLocoInfo(frame),
            Z21Protocol.XHeader.X_SET_TURNOUT or Z21Protocol.XHeader.X_GET_TURNOUT_INFO or Z21Protocol.XHeader.X_SET_EXT_ACCESSORY =>
                Result(SimulatedZ21FrameOutcome.NotModelled, $"LAN_X command 0x{xHeader:X2} is not modelled yet"),
            _ => Result(SimulatedZ21FrameOutcome.Unhandled, $"Unknown LAN_X header 0x{xHeader:X2}")
        };
    }

    /// <summary>
    /// Sets and clears central-state bits and answers the requester. The system state is broadcast under flag
    /// <c>0x100</c> only when the value changed, so a repeated command gets its reply but no second broadcast.
    /// </summary>
    private SimulatedZ21FrameResult ChangeCentralState(string name, byte[] requesterReply, byte set, byte clear, string note = "")
    {
        var before = _centralState;
        _centralState = (byte)((_centralState & ~clear) | set);
        var replies = new List<byte[]>(2) { requesterReply };
        if (_centralState != before && (_broadcastFlags & Z21Protocol.BroadcastFlags.SystemState) != 0)
        {
            replies.Add(SimulatedZ21Replies.SystemState(_centralState));
        }

        var description = string.Create(CultureInfo.InvariantCulture,
            $"{name}: central state 0x{_centralState:X2}{(_centralState == before ? " (unchanged)" : "")}{note}");
        return Result(SimulatedZ21FrameOutcome.Accepted, description, [.. replies]);
    }

    /// <summary>
    /// The global emergency stop: every known loco gets V = 1 (direction kept), without a LOCO_INFO burst. The rewrite
    /// runs on every stop, also a repeated one, so a loco driven during the stop is stopped again.
    /// </summary>
    private SimulatedZ21FrameResult SetStop()
    {
        var stopped = _locos.StopAll();
        var note = string.Create(CultureInfo.InvariantCulture, $", {stopped} {(stopped == 1 ? "loco" : "locos")} set to emergency stop");
        return ChangeCentralState("LAN_X_SET_STOP", SimulatedZ21Replies.BcStopped(),
            set: Z21Protocol.CentralState.EmergencyStop, clear: 0, note);
    }

    private SimulatedZ21FrameResult ApplyLocoCommand(ReadOnlySpan<byte> frame)
    {
        var db0 = frame[5];
        if (db0 is not (LocoFunctionDb0 or SpeedMode14 or SpeedMode28 or SpeedMode128))
        {
            return Rejected($"LAN_X_SET_LOCO_DRIVE DB0 0x{db0:X2} is not a speed mode");
        }

        // An invalid address is malformed whatever the command, so it is rejected before the mode is judged.
        var name = db0 == LocoFunctionDb0 ? "LAN_X_SET_LOCO_FUNCTION" : "LAN_X_SET_LOCO_DRIVE";
        if (!TryDecodeLocoAddress(frame[6], frame[7], out var address, out var longForm, out var reason))
        {
            return Rejected($"{name}: {reason}");
        }

        switch (db0)
        {
            case LocoFunctionDb0:
                return Result(SimulatedZ21FrameOutcome.NotModelled, "LAN_X_SET_LOCO_FUNCTION is not modelled yet");
            case SpeedMode14 or SpeedMode28:
                return Result(SimulatedZ21FrameOutcome.Unsupported, string.Create(CultureInfo.InvariantCulture,
                    $"LAN_X_SET_LOCO_DRIVE with {(db0 == SpeedMode14 ? 14 : 28)} speed steps (DB0 0x{db0:X2}) is not supported; state unchanged"));
        }

        // Length, header, DB0, checksum and address were checked above; the speed byte decodes through #578's parser.
        if (!Z21Command.TryParseSetLocoDrive(frame, out _, out var step, out var forward, out var emergencyStop))
        {
            return Rejected("LAN_X_SET_LOCO_DRIVE does not parse as a 128-step drive");
        }

        var rawSpeed = (byte)(emergencyStop ? 1 : step == 0 ? 0 : step + 1);
        var drive = new SimulatedZ21DecodedDrive(address, longForm, forward, rawSpeed, step, emergencyStop);
        var changed = _locos.Set(address, forward, rawSpeed);
        var broadcast = changed && ReceivesLocoInfo(address);
        var speed = emergencyStop
            ? " (emergency stop)"
            : string.Create(CultureInfo.InvariantCulture, $", step {step}");
        var description = string.Create(CultureInfo.InvariantCulture,
            $"LAN_X_SET_LOCO_DRIVE loco {address}{FormNote(address, longForm)}, {(forward ? "forward" : "reverse")}, V={rawSpeed}{speed}{(changed ? "" : ", unchanged")}{PolicyNote()}");
        var result = broadcast
            ? Result(SimulatedZ21FrameOutcome.Accepted, description, SimulatedZ21Replies.LocoInfo(_locos.Get(address)))
            : Result(SimulatedZ21FrameOutcome.Accepted, description);
        return result with { Drive = drive };
    }

    private SimulatedZ21FrameResult GetLocoInfo(ReadOnlySpan<byte> frame)
    {
        if (frame[5] != GetLocoInfoDb0)
        {
            return Rejected($"LAN_X_GET_LOCO_INFO DB0 0x{frame[5]:X2} is not 0xF0");
        }

        if (!TryDecodeLocoAddress(frame[6], frame[7], out var address, out var longForm, out var reason))
        {
            return Rejected($"LAN_X_GET_LOCO_INFO: {reason}");
        }

        var subscribed = _locos.Subscribe(address);
        var description = string.Create(CultureInfo.InvariantCulture,
            $"LAN_X_GET_LOCO_INFO loco {address}{FormNote(address, longForm)}, {(subscribed ? "subscribed" : "already subscribed")} ({_locos.Subscriptions.Count}/{SimulatedZ21LocoStore.MaxSubscriptions})");
        return Result(SimulatedZ21FrameOutcome.Accepted, description, SimulatedZ21Replies.LocoInfo(_locos.Get(address)));
    }

    /// <summary>
    /// Decodes Adr_MSB/Adr_LSB with the Z21 rules: address 1-9999, 128 and above need both <c>0xC0</c> bits, a single
    /// marker bit is malformed, and a short address with the marker is the same loco (simulator policy).
    /// </summary>
    private static bool TryDecodeLocoAddress(byte msb, byte lsb, out int address, out bool longForm, out string reason)
    {
        var marker = msb & 0xC0;
        address = ((msb & 0x3F) << 8) | lsb;
        longForm = marker == 0xC0;
        reason = marker is 0x40 or 0x80
            ? $"partial 0xC0 marker in Adr_MSB 0x{msb:X2}"
            : address == 0
                ? "address 0"
                : address > 9999
                    ? string.Create(CultureInfo.InvariantCulture, $"address {address} above 9999")
                    : !longForm && address >= 128
                        ? string.Create(CultureInfo.InvariantCulture, $"long address {address} without 0xC0 marker")
                        : string.Empty;
        return reason.Length == 0;
    }

    private static string FormNote(int address, bool longForm) =>
        longForm && address < 128 ? " (long-form short address)" : string.Empty;

    private bool ReceivesLocoInfo(int address) =>
        (_broadcastFlags & Z21Protocol.BroadcastFlags.AllLocoInfo) != 0
        || ((_broadcastFlags & Z21Protocol.BroadcastFlags.Driving) != 0 && _locos.IsSubscribed(address));

    private string PolicyNote() =>
        (_centralState & Z21Protocol.CentralState.EmergencyStop) != 0
            ? " (policy: stored during emergency stop)"
            : (_centralState & Z21Protocol.CentralState.TrackVoltageOff) != 0
                ? " (policy: stored while track power is off)"
                : string.Empty;

    private SimulatedZ21FrameResult SetBroadcastFlags(ReadOnlySpan<byte> frame)
    {
        if (frame.Length != 8)
        {
            return Rejected($"LAN_SET_BROADCASTFLAGS needs 8 bytes, got {frame.Length}");
        }

        _broadcastFlags = BinaryPrimitives.ReadUInt32LittleEndian(frame[4..]);
        return Result(SimulatedZ21FrameOutcome.Accepted,
            string.Create(CultureInfo.InvariantCulture, $"LAN_SET_BROADCASTFLAGS 0x{_broadcastFlags:X8}"));
    }

    private SimulatedZ21FrameResult Logoff(ReadOnlySpan<byte> frame)
    {
        if (frame.Length != 4)
        {
            return Rejected($"LAN_LOGOFF needs 4 bytes, got {frame.Length}");
        }

        EndSession();
        return Result(SimulatedZ21FrameOutcome.Accepted, "LAN_LOGOFF: subscription ended") with { EndsSubscription = true };
    }

    private static SimulatedZ21FrameResult Query(ReadOnlySpan<byte> frame, string name, byte[] reply) =>
        frame.Length == 4
            ? Result(SimulatedZ21FrameOutcome.Accepted, name, reply)
            : Rejected($"{name} needs 4 bytes, got {frame.Length}");

    private static SimulatedZ21FrameResult Rejected(string reason) => Result(SimulatedZ21FrameOutcome.Rejected, reason);

    private static SimulatedZ21FrameResult Result(SimulatedZ21FrameOutcome outcome, string description, params byte[][] replies) =>
        new(outcome, description, [.. replies.Select(reply => new ReadOnlyMemory<byte>(reply))]);
}
