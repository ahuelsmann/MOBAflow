// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using Moba.Backend.Protocol;

/// <summary>
/// Framing rule for raw Command bytes (#582): one or more Z21 datasets, each with a little-endian length of at least 4
/// that does not run past the end, and lengths that add up to exactly the byte count.
/// </summary>
[TestFixture]
internal static class Z21CommandFrameTests
{
    [TestCase("04 00 10 00", TestName = "{m}(IsCompleteFrameSequence_SingleFrame_IsComplete)")]
    [TestCase("04 00 10 00 04 00 1A 00", TestName = "{m}(IsCompleteFrameSequence_TwoConcatenatedFrames_IsComplete)")]
    [TestCase("05 00 10 00 01", TestName = "{m}(IsCompleteFrameSequence_FiveByteFrame_IsComplete)")]
    [TestCase("0A 00 40 00 E4 13 00 03 B3 47", TestName = "{m}(IsCompleteFrameSequence_DriveFrame_IsComplete)")]
    public static void IsCompleteFrameSequence_WellFormedPackets_ReturnsTrue(string hex) =>
        Assert.That(Z21Command.IsCompleteFrameSequence(FrameTestData.Hex(hex)), Is.True);

    [TestCase("", TestName = "{m}(IsCompleteFrameSequence_Empty_IsNotComplete)")]
    [TestCase("00", TestName = "{m}(IsCompleteFrameSequence_SingleZeroByte_IsNotComplete)")]
    [TestCase("04", TestName = "{m}(IsCompleteFrameSequence_OnlyLengthLowByte_IsNotComplete)")]
    [TestCase("03 00 10", TestName = "{m}(IsCompleteFrameSequence_LengthThree_IsNotComplete)")]
    [TestCase("02 00 10 00", TestName = "{m}(IsCompleteFrameSequence_LengthTwo_IsNotComplete)")]
    [TestCase("00 00 10 00", TestName = "{m}(IsCompleteFrameSequence_LengthZero_IsNotComplete)")]
    [TestCase("08 00 10 00", TestName = "{m}(IsCompleteFrameSequence_LengthPastTheEnd_IsNotComplete)")]
    [TestCase("FF FF 10 00", TestName = "{m}(IsCompleteFrameSequence_LengthFFFF_IsNotCompleteAndDoesNotOverflow)")]
    [TestCase("04 00 10 00 FF", TestName = "{m}(IsCompleteFrameSequence_TrailingJunkByte_IsNotComplete)")]
    [TestCase("04 00 10 00 04 00", TestName = "{m}(IsCompleteFrameSequence_TrailingHalfHeader_IsNotComplete)")]
    [TestCase("04 00 10 00 04 00 10 00 04 00", TestName = "{m}(IsCompleteFrameSequence_ValidFramesThenTruncatedHeader_IsNotComplete)")]
    [TestCase("0A 00 10 00 00", TestName = "{m}(IsCompleteFrameSequence_SumDoesNotMatch_IsNotComplete)")]
    [TestCase("01 02 03", TestName = "{m}(IsCompleteFrameSequence_OldPlaceholder_IsNotComplete)")]
    [TestCase("04 05 06", TestName = "{m}(IsCompleteFrameSequence_OldSecondPlaceholder_IsNotComplete)")]
    public static void IsCompleteFrameSequence_MalformedPackets_ReturnsFalse(string hex) =>
        Assert.That(Z21Command.IsCompleteFrameSequence(FrameTestData.Hex(hex)), Is.False);

    [Test]
    public static void IsCompleteFrameSequence_EmptySpan_ReturnsFalse() =>
        Assert.That(Z21Command.IsCompleteFrameSequence([]), Is.False);

    [Test]
    public static void IsCompleteFrameSequence_FourByteFrameFollowedBy260ByteFrame_IsComplete()
    {
        var packet = FrameTestData.LongSequence();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(packet, Has.Length.EqualTo(264));
            Assert.That(Z21Command.IsCompleteFrameSequence(packet), Is.True);
        }
    }

    [Test]
    public static void IsCompleteFrameSequence_LongSequenceMissingItsLastByte_IsNotComplete()
    {
        var packet = FrameTestData.LongSequence();

        Assert.That(Z21Command.IsCompleteFrameSequence(packet.AsSpan(0, packet.Length - 1)), Is.False);
    }
}

/// <summary>Byte-vector helpers shared by the frame tests (not a fixture).</summary>
internal static class FrameTestData
{
    internal static byte[] Hex(string hex) =>
        hex.Length == 0 ? [] : [.. hex.Split(' ').Select(part => Convert.ToByte(part, 16))];

    /// <summary>A 4-byte dataset followed by a 260-byte dataset whose little-endian length prefix is <c>04 01</c>.</summary>
    internal static byte[] LongSequence()
    {
        var packet = new byte[4 + 260];
        packet[0] = 0x04;
        packet[2] = 0x10;
        packet[4] = 0x04;
        packet[5] = 0x01;
        for (var index = 6; index < packet.Length; index++)
            packet[index] = (byte)index;
        return packet;
    }
}
