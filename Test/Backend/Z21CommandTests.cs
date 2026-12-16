// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Backend;

using Moba.Backend.Protocol;

/// <summary>
/// Tests for <see cref="Z21Command"/> byte-level packet builders.
/// These verify the protocol-critical encoding: packet length prefixes, X-BUS headers,
/// DCC long/short address encoding and the XOR checksum over the X-BUS payload.
/// A regression here would silently send malformed packets to the Z21 central station.
/// </summary>
[TestFixture]
internal sealed class Z21CommandTests
{
    /// <summary>
    /// Computes the XOR checksum the same way the Z21 expects it: XOR over all
    /// X-BUS bytes (everything after the 4-byte LAN header up to, but excluding, the checksum).
    /// </summary>
    private static byte XorOverXBus(byte[] packet)
    {
        byte xor = 0;
        for (var i = 4; i < packet.Length - 1; i++)
            xor ^= packet[i];
        return xor;
    }

    private static void AssertLengthPrefixMatchesPacket(byte[] packet)
    {
        var declaredLength = packet[0] | (packet[1] << 8);
        Assert.That(declaredLength, Is.EqualTo(packet.Length),
            "DataLen prefix must equal the actual packet length.");
    }

    [Test]
    public void BuildGetSerialNumber_ReturnsFourByteRequest()
    {
        var packet = Z21Command.BuildGetSerialNumber();

        Assert.That(packet, Is.EqualTo(new byte[]
        {
            0x04, 0x00, Z21Protocol.Header.LAN_GET_SERIAL_NUMBER, 0x00
        }));
        AssertLengthPrefixMatchesPacket(packet);
    }

    [Test]
    public void BuildGetHwInfo_ReturnsFourByteRequest()
    {
        var packet = Z21Command.BuildGetHwInfo();

        Assert.That(packet[2], Is.EqualTo(Z21Protocol.Header.LAN_GET_HWINFO));
        AssertLengthPrefixMatchesPacket(packet);
    }

    [Test]
    public void BuildBroadcastFlagsBasic_EncodesFlagsLittleEndian()
    {
        var packet = Z21Command.BuildBroadcastFlagsBasic();
        var flags = Z21Protocol.BroadcastFlags.Basic;

        Assert.Multiple(() =>
        {
            AssertLengthPrefixMatchesPacket(packet);
            Assert.That(packet[2], Is.EqualTo(Z21Protocol.Header.LAN_SET_BROADCASTFLAGS));
            Assert.That(packet[4], Is.EqualTo((byte)(flags & 0xFF)));
            Assert.That(packet[5], Is.EqualTo((byte)((flags >> 8) & 0xFF)));
            Assert.That(packet[6], Is.EqualTo((byte)((flags >> 16) & 0xFF)));
            Assert.That(packet[7], Is.EqualTo((byte)((flags >> 24) & 0xFF)));
        });
    }

    [Test]
    public void BuildBroadcastFlagsAll_SetsEveryFlagByte()
    {
        var packet = Z21Command.BuildBroadcastFlagsAll();

        Assert.That(packet[4..8], Is.EqualTo(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }));
    }

    [Test]
    public void BuildTrackPowerOn_And_Off_DifferOnlyInPayloadAndChecksum()
    {
        var on = Z21Command.BuildTrackPowerOn();
        var off = Z21Command.BuildTrackPowerOff();

        Assert.Multiple(() =>
        {
            Assert.That(on[5], Is.EqualTo(Z21Protocol.TrackPowerDb0.ON));
            Assert.That(off[5], Is.EqualTo(Z21Protocol.TrackPowerDb0.OFF));
            Assert.That(on[4], Is.EqualTo(Z21Protocol.XHeader.X_TRACK_POWER));
            Assert.That(off[4], Is.EqualTo(Z21Protocol.XHeader.X_TRACK_POWER));
        });
    }

    [Test]
    public void BuildSetLocoDrive_ShortAddress_EncodesAddressWithoutLongFlag()
    {
        var packet = Z21Command.BuildSetLocoDrive(address: 3, speed: 50, forward: true);

        Assert.Multiple(() =>
        {
            AssertLengthPrefixMatchesPacket(packet);
            Assert.That(packet[4], Is.EqualTo(Z21Protocol.XHeader.X_SET_LOCO_DRIVE));
            Assert.That(packet[5], Is.EqualTo(0x13), "DB0 must select 128 speed steps.");
            Assert.That(packet[6], Is.EqualTo(0x00), "Short address MSB stays 0.");
            Assert.That(packet[7], Is.EqualTo(0x03));
            Assert.That(packet[^1], Is.EqualTo(XorOverXBus(packet)));
        });
    }

    [Test]
    public void BuildSetLocoDrive_LongAddress_SetsHighAddressBits()
    {
        var packet = Z21Command.BuildSetLocoDrive(address: 1000, speed: 0, forward: true);

        Assert.Multiple(() =>
        {
            Assert.That(packet[6] & 0xC0, Is.EqualTo(0xC0), "Long addresses must OR 0xC0 into the MSB.");
            Assert.That(packet[6], Is.EqualTo((byte)(0xC0 | ((1000 >> 8) & 0x3F))));
            Assert.That(packet[7], Is.EqualTo((byte)(1000 & 0xFF)));
            Assert.That(packet[^1], Is.EqualTo(XorOverXBus(packet)));
        });
    }

    [Test]
    public void BuildSetLocoDrive_ForwardFlag_SetsHighBitOfSpeedByte()
    {
        var forward = Z21Command.BuildSetLocoDrive(address: 3, speed: 10, forward: true);
        var backward = Z21Command.BuildSetLocoDrive(address: 3, speed: 10, forward: false);

        Assert.Multiple(() =>
        {
            Assert.That(forward[8] & 0x80, Is.EqualTo(0x80), "Forward sets bit 7.");
            Assert.That(backward[8] & 0x80, Is.EqualTo(0x00), "Reverse clears bit 7.");
            Assert.That(forward[8] & 0x7F, Is.EqualTo(11), "Lower 7 bits carry step + 1 (V=0 stop, V=1 emergency stop).");
        });
    }

    // Z21 LAN protocol 4.3.2 (128 steps): V = 0 stop, V = 1 emergency stop, V = step + 1 for step 1..126.
    private static readonly object[][] SpecDriveVectors =
    [
        [3, 0, true, "0A 00 40 00 E4 13 00 03 80 74"],
        [3, 0, false, "0A 00 40 00 E4 13 00 03 00 F4"],
        [3, 1, true, "0A 00 40 00 E4 13 00 03 82 76"],
        [3, 126, true, "0A 00 40 00 E4 13 00 03 FF 0B"],
        [3, 50, true, "0A 00 40 00 E4 13 00 03 B3 47"],
        [3, 50, false, "0A 00 40 00 E4 13 00 03 33 C7"],
        [127, 0, true, "0A 00 40 00 E4 13 00 7F 80 08"],
        [128, 0, true, "0A 00 40 00 E4 13 C0 80 80 37"],
        [1000, 0, true, "0A 00 40 00 E4 13 C3 E8 80 5C"],
        [9999, 0, true, "0A 00 40 00 E4 13 E7 0F 80 9F"],
    ];

    private static byte[] Hex(string text) =>
        text.Split(' ').Select(part => Convert.ToByte(part, 16)).ToArray();

    [TestCaseSource(nameof(SpecDriveVectors))]
    public void BuildSetLocoDrive_MatchesSpecVector(int address, int step, bool forward, string expectedHex)
    {
        Assert.That(Z21Command.BuildSetLocoDrive(address, step, forward), Is.EqualTo(Hex(expectedHex)));
    }

    [TestCaseSource(nameof(SpecDriveVectors))]
    public void TryParseSetLocoDrive_DecodesSpecVector(int address, int step, bool forward, string expectedHex)
    {
        var ok = Z21Command.TryParseSetLocoDrive(Hex(expectedHex), out var parsedAddress, out var parsedStep, out var parsedForward, out var emergency);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ok, Is.True);
            Assert.That(parsedAddress, Is.EqualTo(address));
            Assert.That(parsedStep, Is.EqualTo(step));
            Assert.That(parsedForward, Is.EqualTo(forward));
            Assert.That(emergency, Is.False);
        }
    }

    [TestCase(0, 0)]
    [TestCase(10000, 0)]
    [TestCase(-1, 0)]
    [TestCase(3, -1)]
    [TestCase(3, 127)]
    public void BuildSetLocoDrive_OutOfRange_Throws(int address, int step)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Z21Command.BuildSetLocoDrive(address, step, true));
    }

    [Test]
    public void TryParseSetLocoDrive_RoundTripsGrid()
    {
        foreach (var address in new[] { 1, 3, 127, 128, 255, 256, 1000, 9999 })
            foreach (var step in new[] { 0, 1, 2, 50, 125, 126 })
                foreach (var forward in new[] { true, false })
                {
                    var frame = Z21Command.BuildSetLocoDrive(address, step, forward);
                    var ok = Z21Command.TryParseSetLocoDrive(frame, out var a, out var s, out var f, out var e);
                    Assert.That((ok, a, s, f, e), Is.EqualTo((true, address, step, forward, false)), $"{address}/{step}/{forward}");
                }
    }

    [Test]
    public void TryParseSetLocoDrive_EmergencyStopValue_ReportsFlagWithStepZero()
    {
        var frame = Hex("0A 00 40 00 E4 13 00 03 81 75");

        var ok = Z21Command.TryParseSetLocoDrive(frame, out var address, out var step, out var forward, out var emergency);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ok, Is.True);
            Assert.That((address, step, forward, emergency), Is.EqualTo((3, 0, true, true)));
        }
    }

    [TestCase("0A 00 40 00 E4 13 00 03 B3 46", TestName = "{m}(TryParseSetLocoDrive_BadChecksum)")]
    [TestCase("0B 00 40 00 E4 13 00 03 B3 47", TestName = "{m}(TryParseSetLocoDrive_BadDeclaredLength)")]
    [TestCase("0A 00 40 01 E4 13 00 03 B3 47", TestName = "{m}(TryParseSetLocoDrive_BadHeaderHighByte)")]
    [TestCase("0A 00 41 00 E4 13 00 03 B3 47", TestName = "{m}(TryParseSetLocoDrive_BadHeaderLowByte)")]
    [TestCase("0A 00 40 00 E3 13 00 03 B3 47", TestName = "{m}(TryParseSetLocoDrive_WrongXHeader)")]
    [TestCase("0A 00 40 00 E4 14 00 03 B3 40", TestName = "{m}(TryParseSetLocoDrive_UnknownDb0)")]
    [TestCase("0A 00 40 00 E4 13 00 00 80 77", TestName = "{m}(TryParseSetLocoDrive_AddressZero)")]
    [TestCase("09 00 40 00 E4 13 00 03 B3", TestName = "{m}(TryParseSetLocoDrive_TooShort)")]
    [TestCase("0B 00 40 00 E4 13 00 03 B3 47 00", TestName = "{m}(TryParseSetLocoDrive_TooLong)")]
    public void TryParseSetLocoDrive_RejectsMalformedFrames(string hex)
    {
        Assert.That(Z21Command.TryParseSetLocoDrive(Hex(hex), out _, out _, out _, out _), Is.False);
    }

    [Test]
    public void TryParseSetLocoDrive_EmptyInput_ReturnsFalse()
    {
        Assert.That(Z21Command.TryParseSetLocoDrive(ReadOnlySpan<byte>.Empty, out _, out _, out _, out _), Is.False);
    }

    [TestCase("0A 00 40 00 E4 10 00 03 B3 44")]
    [TestCase("0A 00 40 00 E4 12 00 03 B3 46")]
    public void TryParseSetLocoDrive_RejectsNon128StepModes_BecauseTheSpeedRuleDiffers(string hex)
    {
        var frame = Hex(hex);

        Assert.That(Z21Command.TryParseSetLocoDrive(frame, out _, out _, out _, out _), Is.False);
    }

    [TestCase("0A 00 40 00 E4 10 00 03 B3 44", true)]
    [TestCase("0A 00 40 00 E4 12 00 03 B3 46", true)]
    [TestCase("0A 00 40 00 E4 13 00 03 B3 47", true)]
    [TestCase("0A 00 40 00 E4 13 00 00 80 77", true)]
    [TestCase("0A 00 40 00 E4 13 27 10 80 C4", true)]
    [TestCase("0A 00 40 00 E4 13 00 03 B3 00", true)]
    [TestCase("0A 00 40 00 E4 11 00 03 B3 45", false)]
    [TestCase("0A 00 40 00 E4 F8 00 03 41 B2", false)]
    [TestCase("0A 00 40 00 E3 13 00 03 B3 47", false)]
    [TestCase("0A 00 41 00 E4 13 00 03 B3 47", false)]
    [TestCase("0B 00 40 00 E4 13 00 03 B3 47 00", false)]
    [TestCase("03 00 01", false)]
    public void HasSetLocoDriveFrameShape_RecognisesDriveFramesByHeaderAlone(string hex, bool expected)
    {
        Assert.That(Z21Command.HasSetLocoDriveFrameShape(Hex(hex)), Is.EqualTo(expected));
    }

    [Test]
    public void BuildSetLocoFunction_On_SetsFunctionTypeBitsAndIndex()
    {
        var packet = Z21Command.BuildSetLocoFunction(address: 3, functionIndex: 5, on: true);

        Assert.Multiple(() =>
        {
            Assert.That(packet[5], Is.EqualTo(0xF8), "DB0 selects the function command.");
            Assert.That(packet[8] & 0x40, Is.EqualTo(0x40), "On state sets the TT=01 bits.");
            Assert.That(packet[8] & 0x3F, Is.EqualTo(5), "Lower 6 bits carry the function index.");
            Assert.That(packet[^1], Is.EqualTo(XorOverXBus(packet)));
        });
    }

    [Test]
    public void BuildSetLocoFunction_Off_ClearsFunctionTypeBits()
    {
        var packet = Z21Command.BuildSetLocoFunction(address: 3, functionIndex: 1, on: false);

        Assert.That(packet[8] & 0x40, Is.EqualTo(0x00));
    }

    [Test]
    public void BuildGetLocoInfo_HasValidChecksum()
    {
        var packet = Z21Command.BuildGetLocoInfo(address: 42);

        Assert.Multiple(() =>
        {
            AssertLengthPrefixMatchesPacket(packet);
            Assert.That(packet[4], Is.EqualTo(Z21Protocol.XHeader.X_GET_LOCO_INFO));
            Assert.That(packet[^1], Is.EqualTo(XorOverXBus(packet)));
        });
    }

    [Test]
    public void BuildSetTurnout_EncodesFAdrAsDccAddressMinusOne()
    {
        var packet = Z21Command.BuildSetTurnout(decoderAddress: 201, output: 0, activate: true);
        const int expectedFAdr = 201 - 1;

        Assert.Multiple(() =>
        {
            Assert.That(packet[5], Is.EqualTo((byte)((expectedFAdr >> 8) & 0xFF)));
            Assert.That(packet[6], Is.EqualTo((byte)(expectedFAdr & 0xFF)));
            Assert.That(packet[^1], Is.EqualTo(XorOverXBus(packet)));
        });
    }

    [Test]
    public void BuildSetTurnout_CommandByte_ReflectsQueueActivateAndOutputFlags()
    {
        var queuedActivateOutput2 = Z21Command.BuildSetTurnout(10, output: 1, activate: true, queue: true);
        var immediateDeactivateOutput1 = Z21Command.BuildSetTurnout(10, output: 0, activate: false, queue: false);

        Assert.Multiple(() =>
        {
            Assert.That(queuedActivateOutput2[7] & 0x80, Is.EqualTo(0x80), "Bits 7-6 are always 10.");
            Assert.That(queuedActivateOutput2[7] & 0x20, Is.EqualTo(0x20), "Queue flag set.");
            Assert.That(queuedActivateOutput2[7] & 0x08, Is.EqualTo(0x08), "Activate flag set.");
            Assert.That(queuedActivateOutput2[7] & 0x01, Is.EqualTo(0x01), "Output 2 selected.");

            Assert.That(immediateDeactivateOutput1[7] & 0x20, Is.EqualTo(0x00), "Queue flag clear.");
            Assert.That(immediateDeactivateOutput1[7] & 0x08, Is.EqualTo(0x00), "Activate flag clear.");
            Assert.That(immediateDeactivateOutput1[7] & 0x01, Is.EqualTo(0x00), "Output 1 selected.");
        });
    }

    [Test]
    public void BuildSetExtAccessory_EncodesAddressValueAndChecksum()
    {
        var packet = Z21Command.BuildSetExtAccessory(extAccessoryAddress: 5, commandValue: 200);

        Assert.Multiple(() =>
        {
            AssertLengthPrefixMatchesPacket(packet);
            Assert.That(packet[4], Is.EqualTo(Z21Protocol.XHeader.X_SET_EXT_ACCESSORY));
            Assert.That(packet[6], Is.EqualTo(5));
            Assert.That(packet[7], Is.EqualTo(200));
            Assert.That(packet[8], Is.EqualTo(0x00), "Reserved byte stays zero.");
            Assert.That(packet[^1], Is.EqualTo(XorOverXBus(packet)));
        });
    }

    [Test]
    public void BuildGetTurnoutInfo_EncodesFAdrAndChecksum()
    {
        var packet = Z21Command.BuildGetTurnoutInfo(decoderAddress: 50);

        Assert.Multiple(() =>
        {
            Assert.That(packet[4], Is.EqualTo(Z21Protocol.XHeader.X_GET_TURNOUT_INFO));
            Assert.That((packet[5] << 8) | packet[6], Is.EqualTo(50 - 1));
            Assert.That(packet[^1], Is.EqualTo(XorOverXBus(packet)));
        });
    }

    // LAN_X_GET_TURNOUT_INFO is 8 bytes (#585): 08 00 40 00 43 FAdr_MSB FAdr_LSB XOR with FAdr = address - 1.
    [TestCase(1, "08 00 40 00 43 00 00 43", TestName = "{m}(address 1)")]
    [TestCase(201, "08 00 40 00 43 00 C8 8B", TestName = "{m}(address 201)")]
    [TestCase(256, "08 00 40 00 43 00 FF BC", TestName = "{m}(address 256, last with MSB 0)")]
    [TestCase(257, "08 00 40 00 43 01 00 42", TestName = "{m}(address 257, first with MSB 1)")]
    [TestCase(1024, "08 00 40 00 43 03 FF BF", TestName = "{m}(address 1024)")]
    [TestCase(2044, "08 00 40 00 43 07 FB BF", TestName = "{m}(address 2044, upper bound)")]
    public void BuildGetTurnoutInfo_ProducesTheLiteralSpecFrame(int decoderAddress, string expectedHex)
    {
        Assert.That(Z21Command.BuildGetTurnoutInfo(decoderAddress), Is.EqualTo(Hex(expectedHex)));
    }

    [Test]
    public void BuildGetTurnoutInfo_EveryAddress_DeclaresItsLengthAndCarriesAnIndependentChecksum()
    {
        var failures = new List<string>();
        for (var address = 1; address <= 2044; address++)
        {
            var packet = Z21Command.BuildGetTurnoutInfo(address);
            var fAdr = address - 1;
            var expectedXor = (byte)(0x43 ^ (fAdr >> 8) ^ (fAdr & 0xFF));
            if (packet.Length != 8 || packet[0] != 0x08 || packet[1] != 0x00 || packet[^1] != expectedXor)
                failures.Add($"{address}: {Convert.ToHexString(packet)}");
        }

        Assert.That(failures, Is.Empty);
    }

    // Out-of-range addresses are not validated (unchanged by #585); the current bytes are pinned so a later change is deliberate.
    [TestCase(0, "08 00 40 00 43 FF FF 43", TestName = "{m}(address 0)")]
    [TestCase(-1, "08 00 40 00 43 FF FE 42", TestName = "{m}(address -1)")]
    [TestCase(2045, "08 00 40 00 43 07 FC B8", TestName = "{m}(address 2045)")]
    public void BuildGetTurnoutInfo_OutOfRangeAddress_KeepsItsCurrentBytes(int decoderAddress, string expectedHex)
    {
        Assert.That(Z21Command.BuildGetTurnoutInfo(decoderAddress), Is.EqualTo(Hex(expectedHex)));
    }

    [Test]
    public void EveryPublicBuilder_ReturnsACompleteSingleFrame()
    {
        var builders = typeof(Z21Command).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(method => method.Name.StartsWith("Build", StringComparison.Ordinal) && method.ReturnType == typeof(byte[]))
            .ToList();
        var failures = new List<string>();

        foreach (var builder in builders)
        {
            var arguments = builder.GetParameters()
                .Select(parameter => parameter.ParameterType == typeof(bool) ? (object)true : parameter.HasDefaultValue ? parameter.DefaultValue! : 1)
                .ToArray();
            var packet = (byte[])builder.Invoke(null, arguments)!;
            if (!Z21Command.IsCompleteFrameSequence(packet) || (packet[0] | (packet[1] << 8)) != packet.Length)
                failures.Add($"{builder.Name}: {Convert.ToHexString(packet)}");
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(builders, Has.Count.GreaterThanOrEqualTo(14), "Every Build... method is walked.");
            Assert.That(failures, Is.Empty);
        }
    }

    [Test]
    public void BuildGetTurnoutInfo_IsAnsweredByTheSimulatedZ21_WithTheTurnoutInfoOfTheRequestedAddress()
    {
        var device = new Moba.Backend.Simulation.SimulatedZ21Device();

        var result = device.Apply(Z21Command.BuildGetTurnoutInfo(201));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Outcome, Is.EqualTo(Moba.Backend.Simulation.SimulatedZ21FrameOutcome.Accepted), result.Description);
            Assert.That(result.Replies, Has.Count.EqualTo(1));
            Assert.That(Z21MessageParser.TryParseTurnoutInfo(result.Replies[0].ToArray(), out var info), Is.True);
            Assert.That(info!.FunctionAddress, Is.EqualTo(200), "The reply carries the zero-based FAdr of decoder address 201.");
            Assert.That(info.IsSwitched, Is.False);
        }
    }

    [TestCase(1)]
    [TestCase(127)]
    [TestCase(128)]
    [TestCase(9999)]
    public void BuildSetLocoDrive_AnyAddress_ProducesSelfConsistentChecksum(int address)
    {
        var packet = Z21Command.BuildSetLocoDrive(address, speed: 60, forward: true);

        Assert.That(packet[^1], Is.EqualTo(XorOverXBus(packet)));
    }
}
