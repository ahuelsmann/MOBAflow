// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.TestData;

internal static class Z21Packets
{
    public static readonly byte[] RBusFeedbackInPort5 =
    [
        0x0F, 0x00, 0x80, 0x00, // Length + Header (LAN_RMBUS_DATACHANGED, 15 bytes)
        0x00,                   // Group number (module 0)
        0x10,                   // Data byte 0: bit4 set => InPort 5 (1-based)
        0x00, 0x00, 0x00, 0x00, // Modules 1..4
        0x00, 0x00, 0x00, 0x00, // Modules 5..8
        0x00                    // Module 9
    ];
    public static readonly byte[] XBusStatusChangedAllFlags = [0x08, 0x00, 0x40, 0x00, 0x62, 0x22, 0x07, 0x47];
    public static readonly byte[] SystemStateMinPayload = [0x14, 0x00, 0x84, 0x00, 0x10, 0x00, 0x20, 0x00, 0x30, 0x00, 0x40, 0x00, 0x50, 0x00, 0xAA, 0xBB];
}
