// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Simulation;

using Protocol;

using System.Buffers.Binary;

/// <summary>Builds the datagrams the simulated Z21 sends, byte for byte as in the Z21 LAN protocol.</summary>
internal static class SimulatedZ21Replies
{
    private const byte XBusVersion = 0x30;
    private const byte CommandStationId = 0x12;
    private const byte GetVersionDb0 = 0x21;
    private const short TemperatureCelsius = 30;
    private const ushort SupplyMillivolts = 18_000;
    private const ushort VccMillivolts = 17_500;
    private const byte CapabilityFlags = Z21Protocol.Capabilities.Dcc | Z21Protocol.Capabilities.RailCom
        | Z21Protocol.Capabilities.LocoCmds | Z21Protocol.Capabilities.AccessoryCmds | Z21Protocol.Capabilities.DetectorCmds;

    /// <summary>DB2 of LAN_X_LOCO_INFO: not busy (B = 0), 128 speed steps (KKK = 4).</summary>
    private const byte LocoInfo128Steps = 0x04;

    public static byte[] SystemState(byte centralState)
    {
        var reply = new byte[20];
        BinaryPrimitives.WriteUInt16LittleEndian(reply, 20);
        reply[2] = Z21Protocol.Header.LAN_SYSTEMSTATE;
        // Main, programming and filtered main current stay 0 mA: no locomotive draws current.
        BinaryPrimitives.WriteInt16LittleEndian(reply.AsSpan(10), TemperatureCelsius);
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(12), SupplyMillivolts);
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(14), VccMillivolts);
        reply[16] = centralState;
        reply[19] = CapabilityFlags;
        return reply;
    }

    public static byte[] SerialNumber(uint serialNumber)
    {
        var reply = new byte[] { 0x08, 0x00, Z21Protocol.Header.LAN_GET_SERIAL_NUMBER, 0x00, 0, 0, 0, 0 };
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(4), serialNumber);
        return reply;
    }

    public static byte[] HardwareInfo(uint firmwareVersion)
    {
        var reply = new byte[] { 0x0C, 0x00, Z21Protocol.Header.LAN_GET_HWINFO, 0x00, 0, 0, 0, 0, 0, 0, 0, 0 };
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(4), Z21Protocol.HardwareType.Z21New);
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(8), firmwareVersion);
        return reply;
    }

    public static byte[] BroadcastFlags(uint flags)
    {
        var reply = new byte[] { 0x08, 0x00, Z21Protocol.Header.LAN_GET_BROADCASTFLAGS, 0x00, 0, 0, 0, 0 };
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(4), flags);
        return reply;
    }

    public static byte[] StatusChanged(byte centralState) => LanX(Z21Protocol.XHeader.X_STATUS_CHANGED, 0x22, centralState);

    public static byte[] XBusVersionReply() => LanX(0x63, GetVersionDb0, XBusVersion, CommandStationId);

    public static byte[] BcTrackPower(bool on) => LanX(Z21Protocol.XHeader.X_BC_STATUS, on ? (byte)0x01 : (byte)0x00);

    public static byte[] BcStopped() => LanX(Z21Protocol.XHeader.X_BC_STOPPED, 0x00);

    /// <summary>
    /// LAN_X_LOCO_INFO with DB0-DB8 (15 bytes, as firmware 1.42 and later send it). Addresses below 128 use the short
    /// form <c>00 nn</c>; 128 and above carry the <c>0xC0</c> marker. DB4 holds F0 (bit 4) and F1-F4 (bits 0-3), DB5
    /// F5-F12, DB6 F13-F20, DB7 F21-F28 and DB8 F29-F31 (bits 0-2).
    /// </summary>
    public static byte[] LocoInfo(SimulatedZ21LocoState loco)
    {
        var (msb, lsb) = loco.Address < 128
            ? ((byte)0x00, (byte)loco.Address)
            : ((byte)(0xC0 | (loco.Address >> 8)), (byte)(loco.Address & 0xFF));
        var speed = (byte)((loco.Forward ? 0x80 : 0x00) | loco.RawSpeed);
        var functions = loco.Functions;
        var db4 = (byte)(((functions & 1) << 4) | ((functions >> 1) & 0x0F));
        return LanX(Z21Protocol.XHeader.X_LOCO_INFO, msb, lsb, LocoInfo128Steps, speed,
            db4, (byte)(functions >> 5), (byte)(functions >> 13), (byte)(functions >> 21), (byte)((functions >> 29) & 0x07));
    }

    /// <summary>LAN_X_TURNOUT_INFO: the zero-based FAdr and ZZ (00 never switched, 01 for P = 0, 02 for P = 1).</summary>
    public static byte[] TurnoutInfo(int functionAddress, byte position) =>
        LanX(Z21Protocol.XHeader.X_TURNOUT_INFO, (byte)(functionAddress >> 8), (byte)functionAddress, position);

    /// <summary>LAN_RMBUS_DATACHANGED: the group index and the 10 status bytes of its modules; it has no XOR byte.</summary>
    public static byte[] FeedbackChanged(byte group, byte[] status) =>
        [0x0F, 0x00, Z21Protocol.Header.LAN_RMBUS_DATACHANGED, 0x00, group, .. status];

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
}
