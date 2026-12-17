// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Protocol;

/// <summary>
/// Reads and builds Z21 LAN_RMBUS_DATACHANGED feedback packets (Z21 LAN protocol specification 1.13, section 7.1).
/// <code>
/// Byte 0-1:  DataLen (0x0F 0x00 = 15 bytes)
/// Byte 2-3:  Header (0x80 0x00)
/// Byte 4:    Group index (0 = feedback modules 1-10, 1 = feedback modules 11-20)
/// Byte 5-14: Feedback status, 1 byte per module, 1 bit per input (bit 0 = input 1)
/// </code>
/// InPort = (group * 80) + (byte * 8) + bit + 1, so module 1 input 1 is InPort 1, module 11 input 1 is InPort 81 and
/// module 20 input 8 is InPort 160. The packet has no XOR byte.
/// </summary>
public static class Z21FeedbackParser
{
    private const int PacketLength = 15;
    private const int GroupOffset = 4;
    private const int StatusOffset = 5;
    private const int ModulesPerGroup = 10;
    private const int InputsPerModule = 8;
    internal const int InputsPerGroup = ModulesPerGroup * InputsPerModule;
    private const int LastGroup = 1;
    internal const int MaxInPort = (LastGroup + 1) * InputsPerGroup;

    /// <summary>
    /// Determines whether a packet starts with a complete LAN_RMBUS_DATACHANGED of an existing group. Any other packet must
    /// not change feedback states: missing status bytes would read as free inputs. The Z21 may combine several datasets in
    /// one UDP packet (section 1.3), so bytes after this dataset are allowed.
    /// </summary>
    /// <param name="data">Raw Z21 packet bytes.</param>
    public static bool IsValidDataChanged(byte[] data) =>
        data is [PacketLength, 0x00, Z21Protocol.Header.LAN_RMBUS_DATACHANGED, 0x00, <= LastGroup, ..] && data.Length >= PacketLength;

    /// <summary>
    /// Builds a packet in which exactly one input is active. The R-Bus ends at InPort 160; higher InPorts give a group
    /// index no Z21 sends and serve the direct simulation only, which accepts every InPort a project can use.
    /// </summary>
    /// <param name="inPort">The 1-based InPort number.</param>
    public static byte[] BuildDataChanged(int inPort)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(inPort, 1);
        var index = inPort - 1;
        var packet = new byte[PacketLength];
        packet[0] = PacketLength;
        packet[2] = Z21Protocol.Header.LAN_RMBUS_DATACHANGED;
        packet[GroupOffset] = checked((byte)(index / InputsPerGroup));
        packet[StatusOffset + (index % InputsPerGroup / InputsPerModule)] = (byte)(1 << (index % InputsPerModule));
        return packet;
    }

    /// <summary>Returns the lowest active InPort number (1-based), or 0 if no input is active.</summary>
    /// <param name="data">Raw Z21 packet bytes.</param>
    public static int ExtractFirstInPort(byte[] data) => ExtractAllInPorts(data).FirstOrDefault();

    /// <summary>Returns all active InPort numbers (1-based) in ascending order, or an empty list if none is active.</summary>
    /// <param name="data">Raw Z21 packet bytes.</param>
    public static List<int> ExtractAllInPorts(byte[] data)
    {
        var inPorts = new List<int>();
        for (var module = 0; module < ModulesPerGroup && StatusOffset + module < data.Length; module++)
        {
            for (var input = 0; input < InputsPerModule; input++)
            {
                if ((data[StatusOffset + module] & (1 << input)) != 0)
                {
                    inPorts.Add((data[GroupOffset] * InputsPerGroup) + (module * InputsPerModule) + input + 1);
                }
            }
        }

        return inPorts;
    }

    /// <summary>Returns the zero-based group index, or -1 for a packet that is too short.</summary>
    /// <param name="data">Raw Z21 packet bytes.</param>
    public static int GetGroupNumber(byte[] data) => data.Length > GroupOffset ? data[GroupOffset] : -1;

    /// <summary>Returns the 10 status bytes, or an empty array for a packet that is too short.</summary>
    /// <param name="data">Raw Z21 packet bytes.</param>
    public static byte[] GetFeedbackState(byte[] data) =>
        data.Length < PacketLength ? [] : data[StatusOffset..PacketLength];
}
