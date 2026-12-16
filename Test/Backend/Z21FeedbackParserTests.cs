// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Backend;

using Moba.Backend.Protocol;

/// <summary>
/// Unit tests for Z21FeedbackParser (LAN_RMBUS_DATACHANGED parsing).
/// </summary>
[TestFixture]
internal class Z21FeedbackParserTests
{
    private static readonly int[] SpecificationExampleInPorts = [81, 97, 99, 103, 104];
    private static readonly int[] InPort80 = [80];

    /// <summary>
    /// Builds a minimal LAN_RMBUS_DATACHANGED packet: DataLen(2) + Header(2) + Group(1) + Data(10) = 15 bytes; it has no XOR byte.
    /// </summary>
    private static byte[] MakePacket(int groupNumber, byte[] dataBytes)
    {
        var packet = new byte[15];
        packet[0] = 0x0F;
        packet[1] = 0x00;
        packet[2] = 0x80;
        packet[3] = 0x00;
        packet[4] = (byte)groupNumber;
        Array.Copy(dataBytes, 0, packet, 5, Math.Min(10, dataBytes.Length));
        return packet;
    }

    [Test]
    public void ExtractFirstInPort_ShortPacket_ReturnsZero()
    {
        var data = new byte[] { 0x0F, 0x00, 0x80, 0x00 };

        var result = Z21FeedbackParser.ExtractFirstInPort(data);

        Assert.That(result, Is.Zero);
    }

    [Test]
    public void ExtractFirstInPort_NoBitsSet_ReturnsZero()
    {
        var packet = MakePacket(0, [0, 0, 0, 0, 0, 0, 0, 0]);

        var result = Z21FeedbackParser.ExtractFirstInPort(packet);

        Assert.That(result, Is.Zero);
    }

    [Test]
    public void ExtractFirstInPort_FirstBitSet_ReturnsInPort1()
    {
        // Group 0, first byte, LSB set => InPort 1
        var packet = MakePacket(0, [0x01, 0, 0, 0, 0, 0, 0, 0]);

        var result = Z21FeedbackParser.ExtractFirstInPort(packet);

        Assert.That(result, Is.EqualTo(1));
    }

    [Test]
    public void ExtractFirstInPort_SecondBitSet_ReturnsInPort2()
    {
        var packet = MakePacket(0, [0x02, 0, 0, 0, 0, 0, 0, 0]);

        var result = Z21FeedbackParser.ExtractFirstInPort(packet);

        Assert.That(result, Is.EqualTo(2));
    }

    [Test]
    public void ExtractFirstInPort_LastBitOfFirstByte_ReturnsInPort8()
    {
        var packet = MakePacket(0, [0x80, 0, 0, 0, 0, 0, 0, 0]);

        var result = Z21FeedbackParser.ExtractFirstInPort(packet);

        Assert.That(result, Is.EqualTo(8));
    }

    // Z21 LAN protocol specification 1.13, section 7.1: 10 status bytes per group, one per module, one bit per input.
    [Test]
    public void SpecificationExample_Group1_ReportsModules11And13()
    {
        byte[] packet = [0x0F, 0x00, 0x80, 0x00, 0x01, 0x01, 0x00, 0xC5, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Z21FeedbackParser.IsValidDataChanged(packet), Is.True);
            Assert.That(Z21FeedbackParser.ExtractAllInPorts(packet), Is.EqualTo(SpecificationExampleInPorts));
            Assert.That(Z21FeedbackParser.ExtractFirstInPort(packet), Is.EqualTo(81));
        }
    }

    [TestCase(0, 0, 0x01, 1, TestName = "{m}(Module 1 input 1)")]
    [TestCase(0, 7, 0x80, 64, TestName = "{m}(Module 8 input 8)")]
    [TestCase(0, 8, 0x01, 65, TestName = "{m}(Module 9 input 1)")]
    [TestCase(0, 9, 0x80, 80, TestName = "{m}(Module 10 input 8)")]
    [TestCase(1, 0, 0x01, 81, TestName = "{m}(Module 11 input 1)")]
    [TestCase(1, 9, 0x80, 160, TestName = "{m}(Module 20 input 8)")]
    public void EveryModule_HasItsEightInPorts(int group, int byteIndex, byte state, int expectedInPort)
    {
        var status = new byte[10];
        status[byteIndex] = state;
        var packet = MakePacket(group, status);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Z21FeedbackParser.ExtractAllInPorts(packet), Is.EqualTo(new[] { expectedInPort }));
            Assert.That(Z21FeedbackParser.ExtractFirstInPort(packet), Is.EqualTo(expectedInPort));
            Assert.That(Z21FeedbackParser.BuildDataChanged(expectedInPort), Is.EqualTo(packet));
        }
    }

    [Test]
    public void AFollowingDatasetInTheSameUdpPacket_IsAllowed_AndNotReadAsFeedback()
    {
        byte[] packet = [.. Z21FeedbackParser.BuildDataChanged(80), 0x07, 0x00, 0x40, 0x00, 0x61, 0x01, 0x60];

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Z21FeedbackParser.IsValidDataChanged(packet), Is.True);
            Assert.That(Z21FeedbackParser.ExtractAllInPorts(packet), Is.EqualTo(InPort80));
            Assert.That(Z21FeedbackParser.GetFeedbackState(packet), Has.Length.EqualTo(10));
        }
    }

    [Test]
    public void BuildDataChanged_IsTheInverseOfParsing_ForEveryRBusInPort()
    {
        for (var inPort = 1; inPort <= 160; inPort++)
        {
            var packet = Z21FeedbackParser.BuildDataChanged(inPort);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(Z21FeedbackParser.IsValidDataChanged(packet), Is.True, $"InPort {inPort}");
                Assert.That(Z21FeedbackParser.ExtractAllInPorts(packet), Is.EqualTo(new[] { inPort }));
            }
        }
    }

    [TestCase("0F 00 80 00 02 01 00 00 00 00 00 00 00 00 00", TestName = "{m}(Group 2 does not exist)")]
    [TestCase("0F 00 80 00 00 01 00 00 00 00 00 00 00 00", TestName = "{m}(One byte short)")]
    [TestCase("0E 00 80 00 00 01 00 00 00 00 00 00 00 00 00", TestName = "{m}(Wrong declared length)")]
    [TestCase("0F 01 80 00 00 01 00 00 00 00 00 00 00 00 00", TestName = "{m}(Wrong declared length high byte)")]
    public void IsValidDataChanged_RejectsMalformedPackets(string hex)
    {
        Assert.That(Z21FeedbackParser.IsValidDataChanged(Convert.FromHexString(hex.Replace(" ", "", StringComparison.Ordinal))), Is.False);
    }

    [Test]
    public void ExtractAllInPorts_EmptyPacket_ReturnsEmptyList()
    {
        var data = new byte[] { 0x0F, 0x00, 0x80, 0x00 };

        var result = Z21FeedbackParser.ExtractAllInPorts(data);

        Assert.That(result, Is.Empty);
    }

    [Test]
    public void ExtractAllInPorts_TwoBitsSet_ReturnsBothInPorts()
    {
        var packet = MakePacket(0, [0x03, 0, 0, 0, 0, 0, 0, 0]); // bits 0 and 1

        var result = Z21FeedbackParser.ExtractAllInPorts(packet);

        Assert.That(result, Has.Count.EqualTo(2));
        Assert.That(result, Does.Contain(1));
        Assert.That(result, Does.Contain(2));
    }

    [Test]
    public void ExtractAllInPorts_MultipleBytes_ReturnsAllActiveInPorts()
    {
        var packet = MakePacket(0, [0x01, 0x01, 0, 0, 0, 0, 0, 0]); // InPort 1 and 9

        var result = Z21FeedbackParser.ExtractAllInPorts(packet);

        Assert.That(result, Has.Count.EqualTo(2));
        Assert.That(result, Does.Contain(1));
        Assert.That(result, Does.Contain(9));
    }

    [Test]
    public void GetGroupNumber_ValidPacket_ReturnsGroup()
    {
        var packet = MakePacket(2, [0, 0, 0, 0, 0, 0, 0, 0]);

        var result = Z21FeedbackParser.GetGroupNumber(packet);

        Assert.That(result, Is.EqualTo(2));
    }

    [Test]
    public void GetGroupNumber_ShortPacket_ReturnsMinusOne()
    {
        var data = new byte[] { 0x0F, 0x00, 0x80, 0x00 };

        var result = Z21FeedbackParser.GetGroupNumber(data);

        Assert.That(result, Is.EqualTo(-1));
    }

    [Test]
    public void GetFeedbackState_ValidPacket_Returns10Bytes()
    {
        var packet = MakePacket(0, [0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88, 0x99, 0xAA]);

        var result = Z21FeedbackParser.GetFeedbackState(packet);

        Assert.That(result, Has.Length.EqualTo(10));
        Assert.That(result[0], Is.EqualTo(0x11));
        Assert.That(result[9], Is.EqualTo(0xAA));
    }

    [Test]
    public void GetFeedbackState_ShortPacket_ReturnsEmptyArray()
    {
        var data = new byte[] { 0x0F, 0x00, 0x80, 0x00, 0x00 };

        var result = Z21FeedbackParser.GetFeedbackState(data);

        Assert.That(result, Is.Empty);
    }
}
