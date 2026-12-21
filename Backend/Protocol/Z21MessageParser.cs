// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Protocol;

using System.Buffers.Binary;

using Model;

/// <summary>
/// Represents the decoded X‑Bus status flags reported by the Z21.
/// </summary>
public sealed record XBusStatus
{
    /// <summary>
    /// Gets a value indicating whether an emergency stop is active.
    /// </summary>
    public bool EmergencyStop { get; init; }

    /// <summary>
    /// Gets a value indicating whether track power is switched off.
    /// </summary>
    public bool TrackOff { get; init; }

    /// <summary>
    /// Gets a value indicating whether a short circuit has been detected.
    /// </summary>
    public bool ShortCircuit { get; init; }

    /// <summary>
    /// Gets a value indicating whether the system is in programming mode.
    /// </summary>
    public bool Programming { get; init; }

    /// <summary>
    /// Gets a value indicating whether the received frame itself states the track power. Emergency stop and
    /// programming mode broadcasts do not; their <see cref="TrackOff"/> is only carried over or assumed.
    /// </summary>
    public bool ReportsTrackPower { get; init; } = true;

    /// <summary>
    /// Initializes a new instance of the <see cref="XBusStatus"/> record.
    /// </summary>
    /// <param name="emergencyStop">True if emergency stop is active.</param>
    /// <param name="trackOff">True if track power is off.</param>
    /// <param name="shortCircuit">True if a short circuit is detected.</param>
    /// <param name="programming">True if the system is in programming mode.</param>
    public XBusStatus(bool emergencyStop, bool trackOff, bool shortCircuit, bool programming)
    {
        EmergencyStop = emergencyStop;
        TrackOff = trackOff;
        ShortCircuit = shortCircuit;
        Programming = programming;
    }
}

/// <summary>
/// Parser utilities for decoding Z21 LAN protocol messages.
/// Provides helpers to detect packet types and extract structured information
/// such as serial number, hardware info, system state, X‑Bus status and loco info.
/// </summary>
public static class Z21MessageParser
{
    /// <summary>
    /// Determines whether the given packet uses the LAN_X_HEADER (X‑Bus tunneling).
    /// </summary>
    /// <param name="data">Raw Z21 packet bytes.</param>
    /// <returns><c>true</c> if the header is LAN_X_HEADER, otherwise <c>false</c>.</returns>
    public static bool IsLanXHeader(byte[] data)
        => data is { Length: >= 4 } && data[2] == Z21Protocol.Header.LAN_X_HEADER && data[3] == 0x00;

    /// <summary>
    /// Determines whether the given packet is an R‑Bus feedback packet (LAN_RMBUS_DATACHANGED).
    /// </summary>
    /// <param name="data">Raw Z21 packet bytes.</param>
    /// <returns><c>true</c> if the packet is R‑Bus feedback, otherwise <c>false</c>.</returns>
    public static bool IsRBusFeedback(byte[] data)
        => data is { Length: >= 4 } && data[2] == Z21Protocol.Header.LAN_RMBUS_DATACHANGED && data[3] == 0x00;

    /// <summary>
    /// Determines whether the given packet is a system state update (LAN_SYSTEMSTATE_DATACHANGED).
    /// </summary>
    /// <param name="data">Raw Z21 packet bytes.</param>
    /// <returns><c>true</c> if the packet is a system state packet, otherwise <c>false</c>.</returns>
    public static bool IsSystemState(byte[] data)
        => data is { Length: >= 4 } && data[2] == Z21Protocol.Header.LAN_SYSTEMSTATE && data[3] == 0x00;

    /// <summary>
    /// Determines whether the given packet is a serial number response (LAN_GET_SERIAL_NUMBER).
    /// </summary>
    /// <param name="data">Raw Z21 packet bytes.</param>
    /// <returns><c>true</c> if the packet contains serial number data, otherwise <c>false</c>.</returns>
    public static bool IsSerialNumber(byte[] data)
        => data.Length >= 8 && data[2] == Z21Protocol.Header.LAN_GET_SERIAL_NUMBER && data[3] == 0x00;

    /// <summary>
    /// Determines whether the given packet is a hardware info response (LAN_GET_HWINFO).
    /// </summary>
    /// <param name="data">Raw Z21 packet bytes.</param>
    /// <returns><c>true</c> if the packet contains hardware info, otherwise <c>false</c>.</returns>
    public static bool IsHwInfo(byte[] data)
        => data.Length >= 12 && data[2] == Z21Protocol.Header.LAN_GET_HWINFO && data[3] == 0x00;

    /// <summary>
    /// Parses the LAN_GET_SERIAL_NUMBER response.
    /// Format: 08-00-10-00 XX-XX-XX-XX (4 bytes serial number, little-endian)
    /// </summary>
    public static bool TryParseSerialNumber(byte[] data, out uint serialNumber)
    {
        serialNumber = 0;
        if (data.Length < 8) return false;
        serialNumber = BitConverter.ToUInt32(data, 4);
        return true;
    }

    /// <summary>
    /// Parses the LAN_GET_HWINFO response.
    /// Format: 0C-00-1A-00 TT-TT-TT-TT VV-VV-VV-VV (4 bytes HW type + 4 bytes FW version)
    /// </summary>
    public static bool TryParseHwInfo(byte[] data, out uint hardwareType, out uint firmwareVersion)
    {
        hardwareType = 0;
        firmwareVersion = 0;
        if (data.Length < 12) return false;
        hardwareType = BitConverter.ToUInt32(data, 4);
        firmwareVersion = BitConverter.ToUInt32(data, 8);
        return true;
    }

    /// <summary>
    /// Determines whether the given packet is a LAN_X_GET_VERSION response (X-Header 0x63).
    /// Response format: 09-00-40-00 63-21 XBUS_VER CMDST_ID_MSB CMDST_ID_LSB
    /// </summary>
    public static bool IsLanXGetVersionResponse(byte[] data)
        => data.Length >= 9 && IsLanXHeader(data) && data[4] == 0x63;

    /// <summary>
    /// Parses the LAN_X_GET_VERSION response (0x63).
    /// Format: 09-00-40-00 63-21 XBUS_VER CMDST_ID_MSB CMDST_ID_LSB
    /// XBUS_VER is the X-Bus protocol version; CMDST_ID identifies the command station (e.g. 0x12 = Z21 family).
    /// Does not contain serial number or full hardware type; use as fallback when LAN_GET_SERIAL_NUMBER / LAN_GET_HWINFO are not sent by the device.
    /// </summary>
    public static bool TryParseLanXGetVersionResponse(byte[] data, out byte xbusVer, out ushort cmdstId)
    {
        xbusVer = 0;
        cmdstId = 0;
        if (data.Length < 9 || !IsLanXGetVersionResponse(data)) return false;
        xbusVer = data[6];
        cmdstId = (ushort)((data[7] << 8) | data[8]);
        return true;
    }

    /// <summary>
    /// Tries to parse an X‑Bus status broadcast packet.
    /// Supports <c>LAN_X_BC_*</c> (<c>0x61</c>), <c>LAN_X_STATUS_CHANGED</c> (<c>0x62 0x22</c>),
    /// and <c>LAN_X_BC_STOPPED</c> (<c>0x81 0x00</c>) per Z21 LAN Protocol specification.
    /// </summary>
    /// <param name="data">Raw Z21 packet bytes.</param>
    /// <returns>
    /// An <see cref="XBusStatus"/> instance when the packet contains valid status information;
    /// otherwise <c>null</c>.
    /// </returns>
    public static XBusStatus? TryParseXBusStatus(byte[] data)
    {
        if (!IsLanXHeader(data) || data.Length < 7)
        {
            return null;
        }

        var declaredLength = BinaryPrimitives.ReadUInt16LittleEndian(data);
        if (declaredLength != data.Length)
        {
            return null;
        }

        var xHeader = data[4];
        var expectedLength = xHeader switch
        {
            Z21Protocol.XHeader.X_BC_STATUS => 7,
            Z21Protocol.XHeader.X_BC_STOPPED => 7,
            Z21Protocol.XHeader.X_STATUS_CHANGED => 8,
            _ => 0
        };

        if (expectedLength == 0 || data.Length != expectedLength || !HasValidXBusXor(data))
        {
            return null;
        }

        return xHeader switch
        {
            // LAN_X_BC_* (0x61): discrete broadcast event codes in DB0 (not a bitmask).
            Z21Protocol.XHeader.X_BC_STATUS => data[5] switch
            {
                Z21Protocol.BroadcastStatusDb0.TrackPowerOff => new XBusStatus(
                    emergencyStop: false, trackOff: true, shortCircuit: false, programming: false),
                Z21Protocol.BroadcastStatusDb0.TrackPowerOn => new XBusStatus(
                    emergencyStop: false, trackOff: false, shortCircuit: false, programming: false),
                Z21Protocol.BroadcastStatusDb0.ProgrammingMode => new XBusStatus(
                    emergencyStop: false, trackOff: false, shortCircuit: false, programming: true)
                {
                    ReportsTrackPower = false
                },
                Z21Protocol.BroadcastStatusDb0.TrackShortCircuit => new XBusStatus(
                    emergencyStop: false, trackOff: true, shortCircuit: true, programming: false),
                _ => null
            },
            // LAN_X_BC_STOPPED (0x81 0x00 0x81): emergency stop broadcast (track power remains on).
            Z21Protocol.XHeader.X_BC_STOPPED => data[5] == 0x00
                ? new XBusStatus(emergencyStop: true, trackOff: false, shortCircuit: false, programming: false) { ReportsTrackPower = false }
                : null,
            // LAN_X_STATUS_CHANGED (0x62 0x22 status XOR): central-state bitmask.
            Z21Protocol.XHeader.X_STATUS_CHANGED => data[5] == 0x22
                ? ParseCentralStateStatus(data[6])
                : null,
            _ => null
        };
    }

    private static bool HasValidXBusXor(ReadOnlySpan<byte> frame)
    {
        byte xor = 0;
        for (var i = 4; i < frame.Length - 1; i++)
        {
            xor ^= frame[i];
        }

        return xor == frame[^1];
    }

    private static XBusStatus ParseCentralStateStatus(byte status)
    {
        var emergencyStop = (status & Z21Protocol.CentralState.EmergencyStop) != 0;
        var trackOff = (status & Z21Protocol.CentralState.TrackVoltageOff) != 0;
        var shortCircuit = (status & Z21Protocol.CentralState.ShortCircuit) != 0;
        var programming = (status & Z21Protocol.CentralState.ProgrammingModeActive) != 0;
        return new XBusStatus(emergencyStop, trackOff, shortCircuit, programming);
    }

    /// <summary>
    /// Merges a parsed X‑Bus status frame with the previously known status so discrete single-event
    /// broadcasts (<c>0x61 0x02</c>, <c>0x61 0x08</c>, <c>0x81 0x00</c>) do not clobber unrelated flags.
    /// When no prior status is known yet, discrete partial broadcasts preserve <c>TrackOff = true</c>
    /// until track power on is explicitly confirmed. <see cref="XBusStatus.ReportsTrackPower"/> always
    /// describes the received frame, never the previous status.
    /// </summary>
    internal static XBusStatus MergeXBusStatus(byte[] data, XBusStatus parsed, XBusStatus? previous)
    {
        if (data.Length < 6)
        {
            return parsed;
        }

        var baseline = previous ?? new XBusStatus(emergencyStop: false, trackOff: true, shortCircuit: false, programming: false);

        return data[4] switch
        {
            Z21Protocol.XHeader.X_BC_STOPPED => baseline with { EmergencyStop = true, ReportsTrackPower = false },
            Z21Protocol.XHeader.X_BC_STATUS => data[5] switch
            {
                Z21Protocol.BroadcastStatusDb0.TrackPowerOff => baseline with { TrackOff = true, ReportsTrackPower = true },
                Z21Protocol.BroadcastStatusDb0.TrackPowerOn => parsed,
                Z21Protocol.BroadcastStatusDb0.ProgrammingMode => baseline with { Programming = true, ReportsTrackPower = false },
                Z21Protocol.BroadcastStatusDb0.TrackShortCircuit => baseline with { ShortCircuit = true, TrackOff = true, ReportsTrackPower = true },
                _ => parsed
            },
            _ => parsed
        };
    }

    /// <summary>
    /// Tries to parse a system state broadcast packet (LAN_SYSTEMSTATE_DATACHANGED).
    /// </summary>
    /// <param name="data">Raw Z21 packet bytes.</param>
    /// <param name="mainCurrent">Main track current in milliamps.</param>
    /// <param name="progCurrent">Programming track current in milliamps.</param>
    /// <param name="filteredMainCurrent">Filtered main track current in milliamps.</param>
    /// <param name="temperature">Internal temperature in degrees Celsius.</param>
    /// <param name="supplyVoltage">Supply voltage in millivolts.</param>
    /// <param name="vccVoltage">Logic supply voltage in millivolts.</param>
    /// <param name="centralState">Central state bitmask.</param>
    /// <param name="centralStateEx">Extended central state bitmask.</param>
    /// <returns><c>true</c> if parsing succeeded; otherwise <c>false</c>.</returns>
    public static bool TryParseSystemState(byte[] data, out int mainCurrent, out int progCurrent, out int filteredMainCurrent, out int temperature, out int supplyVoltage, out int vccVoltage, out byte centralState, out byte centralStateEx)
    {
        mainCurrent = progCurrent = filteredMainCurrent = temperature = supplyVoltage = vccVoltage = 0;
        centralState = centralStateEx = 0;
        // Z21 LAN Protocol §2.18: LAN_SYSTEMSTATE_DATACHANGED is always 20 bytes (0x14 0x00 0x84 0x00 + 16 payload bytes).
        if (!IsSystemState(data) || data.Length != 20 || BinaryPrimitives.ReadUInt16LittleEndian(data) != 20)
        {
            return false;
        }
        mainCurrent = BitConverter.ToInt16(data, 4);
        progCurrent = BitConverter.ToInt16(data, 6);
        filteredMainCurrent = BitConverter.ToInt16(data, 8);
        temperature = BitConverter.ToInt16(data, 10);
        supplyVoltage = BitConverter.ToUInt16(data, 12);
        vccVoltage = BitConverter.ToUInt16(data, 14);
        centralState = data[16];
        centralStateEx = data[17];
        return true;
    }

    /// <summary>
    /// Determines whether the given packet is a turnout info response (LAN_X_TURNOUT_INFO).
    /// </summary>
    public static bool IsTurnoutInfo(byte[] data)
        => data.Length >= 9 && IsLanXHeader(data) && data[4] == Z21Protocol.XHeader.X_TURNOUT_INFO;

    /// <summary>
    /// Determines whether the given packet is a loco info response (LAN_X_LOCO_INFO).
    /// </summary>
    /// <param name="data">Raw Z21 packet bytes.</param>
    /// <returns><c>true</c> if the packet contains loco info, otherwise <c>false</c>.</returns>
    public static bool IsLocoInfo(byte[] data)
        => data.Length >= 7 && IsLanXHeader(data) && data[4] == Z21Protocol.XHeader.X_LOCO_INFO;

    /// <summary>
    /// Parses LAN_X_TURNOUT_INFO (0x43). ZZ=00 not switched, 01=P=0, 10=P=1, 11=invalid per Z21 spec section 5.3.
    /// </summary>
    public static bool TryParseTurnoutInfo(byte[] data, out TurnoutInfo? turnoutInfo)
    {
        turnoutInfo = null;
        if (!IsTurnoutInfo(data)
            || data.Length != 9
            || BinaryPrimitives.ReadUInt16LittleEndian(data) != 9
            || !HasValidXBusXor(data))
        {
            return false;
        }

        var functionAddress = (data[5] << 8) | data[6];
        var state = data[7] & 0x03;
        if (state == 3)
        {
            return false;
        }

        turnoutInfo = new TurnoutInfo
        {
            FunctionAddress = functionAddress,
            IsSwitched = state != 0,
            OutputPosition = state == 2
        };
        return true;
    }

    /// <summary>
    /// Parses the LAN_X_LOCO_INFO response (X-Bus Loco Information).
    /// Format: 40-00-EF + Adr_MSB Adr_LSB + DB2 + DB3 + DB4..DB8 (F0-F31) + XOR
    /// Speed encoding: V=0 stop, V=1 emergency stop (reported as step 0 with <see cref="LocoInfo.IsEmergencyStop"/>),
    /// V&gt;=2 is step V-1 (for 128 speed steps)
    /// </summary>
    public static bool TryParseLocoInfo(byte[] data, out LocoInfo? locoInfo)
    {
        locoInfo = null;
        if (data.Length < 11 || !IsLocoInfo(data))
            return false;

        try
        {
            // Parse address (little-endian, but Z21 uses big-endian for addresses)
            ushort address = (ushort)((data[5] << 8) | data[6]);

            // Mask out the C0 bit for 14-bit addresses
            address = (ushort)(address & 0x3FFF);

            // Parse speed steps and current speed
            byte speedSteps = (byte)(data[7] & 0x07); // Lower 3 bits (KKK): 0=14, 2=28, 4=128 (bit 3 is B=busy)
            byte speedByte = data[8];

            // Speed: bit 7 = direction, bits 0-6 = speed value
            bool forward = (speedByte & 0x80) != 0;
            int speed = speedByte & 0x7F;

            // Decode speed: V=0 stop, V=1 emergency stop (step 0 + flag), V>=2 is step V-1
            var emergencyStop = speed == 1;
            speed = speed <= 1 ? 0 : speed - 1;

            // Parse function status per Z21 LAN spec v1.13 section 4.4 (DB4-DB8).
            // DB4: 0DSLFGHJ (L=F0, J=F1, H=F2, G=F3, F=F4)
            // DB5: F5-F12, DB6: F13-F20, DB7: F21-F28, DB8: F29-F31
            uint functions = 0;

            if (data.Length >= 10)
            {
                byte db4 = data[9];
                if ((db4 & 0x10) != 0) functions |= 1u << 0; // F0 (L)
                if ((db4 & 0x01) != 0) functions |= 1u << 1; // F1 (J)
                if ((db4 & 0x02) != 0) functions |= 1u << 2; // F2 (H)
                if ((db4 & 0x04) != 0) functions |= 1u << 3; // F3 (G)
                if ((db4 & 0x08) != 0) functions |= 1u << 4; // F4 (F)
            }

            if (data.Length >= 11)
            {
                byte db5 = data[10];
                for (int bit = 0; bit < 8; bit++)
                {
                    if ((db5 & (1 << bit)) != 0)
                    {
                        functions |= 1u << (5 + bit);
                    }
                }
            }

            if (data.Length >= 12)
            {
                byte db6 = data[11];
                for (int bit = 0; bit < 8; bit++)
                {
                    if ((db6 & (1 << bit)) != 0)
                    {
                        functions |= 1u << (13 + bit);
                    }
                }
            }

            if (data.Length >= 13)
            {
                byte db7 = data[12];
                for (int bit = 0; bit < 8; bit++)
                {
                    if ((db7 & (1 << bit)) != 0)
                    {
                        functions |= 1u << (21 + bit);
                    }
                }
            }

            if (data.Length >= 14)
            {
                byte db8 = data[13];
                for (int bit = 0; bit < 3; bit++)
                {
                    if ((db8 & (1 << bit)) != 0)
                    {
                        functions |= 1u << (29 + bit);
                    }
                }
            }

            locoInfo = new LocoInfo
            {
                Address = address,
                Speed = speed,
                IsForward = forward,
                IsEmergencyStop = emergencyStop,
                SpeedSteps = speedSteps switch
                {
                    0 => 14,
                    2 => 28,
                    _ => 128  // Default to 128 for unknown values
                },
                Functions = functions
            };

            return true;
        }
        catch
        {
            return false;
        }
    }
}
