// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Simulation;

using Protocol;

using System.Buffers.Binary;
using System.Globalization;

/// <summary>
/// The state machine of the simulated Z21 (Z21 LAN protocol). It answers the queries the app sends on connect,
/// switches track power and the emergency stop, and stores the client's broadcast flags. Solicited replies are
/// always sent; broadcasts only for the flags the client set. Malformed frames are rejected without a reply.
/// Locomotive and accessory commands are not modelled yet. Not thread-safe: the transport serializes calls.
/// </summary>
public sealed class SimulatedZ21Device
{
    /// <summary>The serial number the simulated Z21 reports.</summary>
    public const uint SerialNumber = 0x0047_6021;

    /// <summary>The firmware version the simulated Z21 reports (BCD, V1.43).</summary>
    public const uint FirmwareVersion = 0x0000_0143;

    private const byte XBusVersion = 0x30;
    private const byte CommandStationId = 0x12;
    private const byte GetStatusDb0 = 0x24;
    private const byte GetVersionDb0 = 0x21;
    private const short TemperatureCelsius = 30;
    private const ushort SupplyMillivolts = 18_000;
    private const ushort VccMillivolts = 17_500;
    private const byte CapabilityFlags = Z21Protocol.Capabilities.Dcc | Z21Protocol.Capabilities.RailCom
        | Z21Protocol.Capabilities.LocoCmds | Z21Protocol.Capabilities.AccessoryCmds | Z21Protocol.Capabilities.DetectorCmds;

    private bool _trackPowerOn = true;
    private bool _emergencyStop;
    private uint _broadcastFlags;

    /// <summary>Gets the current device state.</summary>
    public SimulatedZ21State State => new(_trackPowerOn, _emergencyStop, _broadcastFlags);

    /// <summary>Starts a new client session: the previous client's broadcast subscription ends.</summary>
    public void StartSession() => _broadcastFlags = 0;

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
            Z21Protocol.Header.LAN_SYSTEMSTATE_GETDATA => Query(frame, "LAN_SYSTEMSTATE_GETDATA", BuildSystemState()),
            Z21Protocol.Header.LAN_GET_SERIAL_NUMBER => Query(frame, "LAN_GET_SERIAL_NUMBER", BuildSerialNumber()),
            Z21Protocol.Header.LAN_GET_HWINFO => Query(frame, "LAN_GET_HWINFO", BuildHardwareInfo()),
            Z21Protocol.Header.LAN_GET_BROADCASTFLAGS => Query(frame, "LAN_GET_BROADCASTFLAGS", BuildBroadcastFlags()),
            Z21Protocol.Header.LAN_SET_BROADCASTFLAGS => SetBroadcastFlags(frame),
            Z21Protocol.Header.LAN_LOGOFF => Logoff(frame),
            Z21Protocol.Header.LAN_X_HEADER => ApplyLanX(frame),
            _ => Result(SimulatedZ21FrameOutcome.Unhandled, $"Unknown LAN header 0x{frame[2]:X2}")
        };
    }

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
        if (xHeader == Z21Protocol.XHeader.X_TRACK_POWER && frame.Length == 7)
        {
            return frame[5] switch
            {
                GetStatusDb0 => Result(SimulatedZ21FrameOutcome.Accepted, "LAN_X_GET_STATUS", BuildStatusChanged()),
                GetVersionDb0 => Result(SimulatedZ21FrameOutcome.Accepted, "LAN_X_GET_VERSION", BuildXBusVersion()),
                Z21Protocol.TrackPowerDb0.ON => ChangePower(on: true),
                Z21Protocol.TrackPowerDb0.OFF => ChangePower(on: false),
                _ => Result(SimulatedZ21FrameOutcome.Unhandled, $"Unknown LAN_X 0x21 command 0x{frame[5]:X2}")
            };
        }

        if (xHeader == Z21Protocol.XHeader.X_SET_STOP && frame.Length == 6)
        {
            _emergencyStop = true;
            return Result(SimulatedZ21FrameOutcome.Accepted, "LAN_X_SET_STOP", Broadcasts(BuildBcStopped()));
        }

        return xHeader switch
        {
            Z21Protocol.XHeader.X_SET_LOCO_DRIVE or Z21Protocol.XHeader.X_GET_LOCO_INFO
                or Z21Protocol.XHeader.X_SET_TURNOUT or Z21Protocol.XHeader.X_GET_TURNOUT_INFO
                or Z21Protocol.XHeader.X_SET_EXT_ACCESSORY =>
                Result(SimulatedZ21FrameOutcome.NotModelled, $"LAN_X command 0x{xHeader:X2} is not modelled yet"),
            _ => Result(SimulatedZ21FrameOutcome.Unhandled, $"Unknown LAN_X header 0x{xHeader:X2}")
        };
    }

    private SimulatedZ21FrameResult ChangePower(bool on)
    {
        _trackPowerOn = on;
        _emergencyStop = false;
        var broadcast = on ? BuildBcTrackPower(0x01) : BuildBcTrackPower(0x00);
        return Result(SimulatedZ21FrameOutcome.Accepted, on ? "LAN_X_SET_TRACK_POWER_ON" : "LAN_X_SET_TRACK_POWER_OFF",
            Broadcasts(broadcast));
    }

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

        _broadcastFlags = 0;
        return Result(SimulatedZ21FrameOutcome.Accepted, "LAN_LOGOFF: subscription ended");
    }

    private static SimulatedZ21FrameResult Query(ReadOnlySpan<byte> frame, string name, byte[] reply) =>
        frame.Length == 4
            ? Result(SimulatedZ21FrameOutcome.Accepted, name, reply)
            : Rejected($"{name} needs 4 bytes, got {frame.Length}");

    /// <summary>State-change broadcasts in protocol order: X-Bus status first, then the system state.</summary>
    private byte[][] Broadcasts(byte[] xBusBroadcast)
    {
        var replies = new List<byte[]>(2);
        if ((_broadcastFlags & Z21Protocol.BroadcastFlags.Driving) != 0)
        {
            replies.Add(xBusBroadcast);
        }

        if ((_broadcastFlags & Z21Protocol.BroadcastFlags.SystemState) != 0)
        {
            replies.Add(BuildSystemState());
        }

        return [.. replies];
    }

    private byte CentralState =>
        (byte)((_emergencyStop ? Z21Protocol.CentralState.EmergencyStop : 0)
            | (_trackPowerOn ? 0 : Z21Protocol.CentralState.TrackVoltageOff));

    private byte[] BuildSystemState()
    {
        var reply = new byte[20];
        BinaryPrimitives.WriteUInt16LittleEndian(reply, 20);
        reply[2] = Z21Protocol.Header.LAN_SYSTEMSTATE;
        // Main, programming and filtered main current stay 0 mA: no locomotive draws current.
        BinaryPrimitives.WriteInt16LittleEndian(reply.AsSpan(10), TemperatureCelsius);
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(12), SupplyMillivolts);
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(14), VccMillivolts);
        reply[16] = CentralState;
        reply[19] = CapabilityFlags;
        return reply;
    }

    private static byte[] BuildSerialNumber()
    {
        var reply = new byte[] { 0x08, 0x00, Z21Protocol.Header.LAN_GET_SERIAL_NUMBER, 0x00, 0, 0, 0, 0 };
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(4), SerialNumber);
        return reply;
    }

    private static byte[] BuildHardwareInfo()
    {
        var reply = new byte[] { 0x0C, 0x00, Z21Protocol.Header.LAN_GET_HWINFO, 0x00, 0, 0, 0, 0, 0, 0, 0, 0 };
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(4), Z21Protocol.HardwareType.Z21New);
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(8), FirmwareVersion);
        return reply;
    }

    private byte[] BuildBroadcastFlags()
    {
        var reply = new byte[] { 0x08, 0x00, Z21Protocol.Header.LAN_GET_BROADCASTFLAGS, 0x00, 0, 0, 0, 0 };
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(4), _broadcastFlags);
        return reply;
    }

    private byte[] BuildStatusChanged() => LanX(Z21Protocol.XHeader.X_STATUS_CHANGED, 0x22, CentralState);

    private static byte[] BuildXBusVersion() => LanX(0x63, GetVersionDb0, XBusVersion, CommandStationId);

    private static byte[] BuildBcTrackPower(byte db0) => LanX(Z21Protocol.XHeader.X_BC_STATUS, db0);

    private static byte[] BuildBcStopped() => LanX(Z21Protocol.XHeader.X_BC_STOPPED, 0x00);

    /// <summary>Builds a LAN_X frame: length, header 0x40, X-header, data bytes and the XOR over X-header and data.</summary>
    private static byte[] LanX(byte xHeader, params byte[] data)
    {
        var reply = new byte[4 + 1 + data.Length + 1];
        BinaryPrimitives.WriteUInt16LittleEndian(reply, (ushort)reply.Length);
        reply[2] = Z21Protocol.Header.LAN_X_HEADER;
        reply[4] = xHeader;
        data.CopyTo(reply, 5);
        var xor = xHeader;
        foreach (var value in data)
        {
            xor ^= value;
        }

        reply[^1] = xor;
        return reply;
    }

    private static SimulatedZ21FrameResult Rejected(string reason) => Result(SimulatedZ21FrameOutcome.Rejected, reason);

    private static SimulatedZ21FrameResult Result(SimulatedZ21FrameOutcome outcome, string description, params byte[][] replies) =>
        new(outcome, description, [.. replies.Select(reply => new ReadOnlyMemory<byte>(reply))]);
}
