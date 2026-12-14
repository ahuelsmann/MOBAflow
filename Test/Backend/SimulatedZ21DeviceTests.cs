// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Backend;

using Moba.Backend.Simulation;

/// <summary>
/// The simulated Z21 answers with literal Z21 LAN protocol bytes. Solicited replies ignore the broadcast flags;
/// broadcasts are sent only for the flags the client set (#476).
/// </summary>
[TestFixture]
internal static class SimulatedZ21DeviceTests
{
    private static readonly byte[] Handshake = [0x04, 0x00, 0x85, 0x00];
    private static readonly byte[] GetSerialNumber = [0x04, 0x00, 0x10, 0x00];
    private static readonly byte[] GetHwInfo = [0x04, 0x00, 0x1A, 0x00];
    private static readonly byte[] GetStatus = [0x07, 0x00, 0x40, 0x00, 0x21, 0x24, 0x05];
    private static readonly byte[] GetVersion = [0x07, 0x00, 0x40, 0x00, 0x21, 0x21, 0x00];
    private static readonly byte[] GetBroadcastFlags = [0x04, 0x00, 0x51, 0x00];
    private static readonly byte[] TrackPowerOn = [0x07, 0x00, 0x40, 0x00, 0x21, 0x81, 0xA0];
    private static readonly byte[] TrackPowerOff = [0x07, 0x00, 0x40, 0x00, 0x21, 0x80, 0xA1];
    private static readonly byte[] Stop = [0x06, 0x00, 0x40, 0x00, 0x80, 0x80];
    private static readonly byte[] Logoff = [0x04, 0x00, 0x30, 0x00];

    private static readonly byte[] SystemStatePowerOn =
        [0x14, 0x00, 0x84, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x1E, 0x00, 0x50, 0x46, 0x5C, 0x44, 0x00, 0x00, 0x00, 0x79];

    private static readonly byte[] SystemStateTrackOff =
        [0x14, 0x00, 0x84, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x1E, 0x00, 0x50, 0x46, 0x5C, 0x44, 0x02, 0x00, 0x00, 0x79];

    private static readonly byte[] BcTrackPowerOff = [0x07, 0x00, 0x40, 0x00, 0x61, 0x00, 0x61];
    private static readonly byte[] BcTrackPowerOn = [0x07, 0x00, 0x40, 0x00, 0x61, 0x01, 0x60];
    private static readonly byte[] BcStopped = [0x07, 0x00, 0x40, 0x00, 0x81, 0x00, 0x81];

    [Test]
    public static void Handshake_AnswersWithTheSystemState()
    {
        AssertReplies(new SimulatedZ21Device().Apply(Handshake), SystemStatePowerOn);
    }

    [Test]
    public static void VersionQueries_AnswerWithSerialNumberHardwareAndXBusVersion()
    {
        var device = new SimulatedZ21Device();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(SimulatedZ21Device.SerialNumber, Is.EqualTo(0x0047_6021u));
            AssertReplies(device.Apply(GetSerialNumber), [0x08, 0x00, 0x10, 0x00, 0x21, 0x60, 0x47, 0x00]);
            AssertReplies(device.Apply(GetHwInfo), [0x0C, 0x00, 0x1A, 0x00, 0x01, 0x02, 0x00, 0x00, 0x43, 0x01, 0x00, 0x00]);
            AssertReplies(device.Apply(GetVersion), [0x09, 0x00, 0x40, 0x00, 0x63, 0x21, 0x30, 0x12, 0x60]);
        }
    }

    [Test]
    public static void GetStatus_IsSolicited_AndAnsweredWithoutAnyBroadcastFlag()
    {
        var device = new SimulatedZ21Device();

        var initial = device.Apply(GetStatus);
        device.Apply(TrackPowerOff);
        var trackOff = device.Apply(GetStatus);

        using (Assert.EnterMultipleScope())
        {
            AssertReplies(initial, [0x08, 0x00, 0x40, 0x00, 0x62, 0x22, 0x00, 0x40]);
            AssertReplies(trackOff, [0x08, 0x00, 0x40, 0x00, 0x62, 0x22, 0x02, 0x42]);
        }
    }

    [Test]
    public static void BroadcastFlags_AreStoredAndReportedBack()
    {
        var device = new SimulatedZ21Device();

        var set = device.Apply(SetFlags(0x0000_0103));
        var get = device.Apply(GetBroadcastFlags);

        using (Assert.EnterMultipleScope())
        {
            AssertReplies(set);
            AssertReplies(get, [0x08, 0x00, 0x51, 0x00, 0x03, 0x01, 0x00, 0x00]);
            Assert.That(device.State.BroadcastFlags, Is.EqualTo(0x0000_0103u));
        }
    }

    [TestCase(0x0000_0000u)]
    [TestCase(0x0000_0002u)]
    public static void TrackPowerOff_WithoutTheMatchingFlags_BroadcastsNothing(uint flags)
    {
        var device = new SimulatedZ21Device();
        device.Apply(SetFlags(flags));

        var result = device.Apply(TrackPowerOff);

        using (Assert.EnterMultipleScope())
        {
            AssertReplies(result);
            Assert.That(result.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Accepted));
            Assert.That(device.State.TrackPowerOn, Is.False);
        }
    }

    [Test]
    public static void TrackPowerOff_WithTheDrivingFlag_BroadcastsTrackPowerOff()
    {
        var device = new SimulatedZ21Device();
        device.Apply(SetFlags(0x0000_0001));

        AssertReplies(device.Apply(TrackPowerOff), BcTrackPowerOff);
    }

    [Test]
    public static void TrackPowerOff_WithTheSystemStateFlag_BroadcastsOnlyTheSystemState()
    {
        var device = new SimulatedZ21Device();
        device.Apply(SetFlags(0x0000_0100));

        AssertReplies(device.Apply(TrackPowerOff), SystemStateTrackOff);
    }

    [Test]
    public static void TrackPowerOff_WithBothFlags_BroadcastsStatusThenSystemState()
    {
        var device = new SimulatedZ21Device();
        device.Apply(SetFlags(0x0000_0101));

        AssertReplies(device.Apply(TrackPowerOff), BcTrackPowerOff, SystemStateTrackOff);
    }

    [Test]
    public static void Stop_SetsTheEmergencyStop_AndTrackPowerOnClearsIt()
    {
        var device = new SimulatedZ21Device();
        device.Apply(SetFlags(0x0000_0001));

        var stopped = device.Apply(Stop);
        var statusWhileStopped = device.Apply(GetStatus);
        var powerOn = device.Apply(TrackPowerOn);

        using (Assert.EnterMultipleScope())
        {
            AssertReplies(stopped, BcStopped);
            AssertReplies(statusWhileStopped, [0x08, 0x00, 0x40, 0x00, 0x62, 0x22, 0x01, 0x41]);
            AssertReplies(powerOn, BcTrackPowerOn);
            Assert.That(device.State, Is.EqualTo(new SimulatedZ21State(TrackPowerOn: true, EmergencyStop: false, BroadcastFlags: 0x0000_0001)));
        }
    }

    [Test]
    public static void Logoff_EndsTheSubscription()
    {
        var device = new SimulatedZ21Device();
        device.Apply(SetFlags(0x0000_0101));

        var logoff = device.Apply(Logoff);
        var afterLogoff = device.Apply(TrackPowerOff);

        using (Assert.EnterMultipleScope())
        {
            AssertReplies(logoff);
            Assert.That(logoff.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Accepted));
            AssertReplies(afterLogoff);
            Assert.That(device.State.BroadcastFlags, Is.Zero);
        }
    }

    [TestCase(new byte[0], TestName = "Empty frame")]
    [TestCase(new byte[] { 0x04, 0x00, 0x85 }, TestName = "Truncated header")]
    [TestCase(new byte[] { 0x05, 0x00, 0x85, 0x00 }, TestName = "Declared length longer than the frame")]
    [TestCase(new byte[] { 0x04, 0x00, 0x85, 0x01 }, TestName = "Non-zero header MSB")]
    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x00, 0x21, 0x81, 0xA1 }, TestName = "LAN_X frame with a bad XOR")]
    [TestCase(new byte[] { 0x05, 0x00, 0x40, 0x00, 0x21 }, TestName = "LAN_X frame without a checksum byte")]
    [TestCase(new byte[] { 0x07, 0x00, 0x50, 0x00, 0x01, 0x00, 0x00 }, TestName = "Short broadcast flags frame")]
    public static void MalformedFrames_AreRejectedWithoutAReply(byte[] frame)
    {
        var device = new SimulatedZ21Device();

        var result = device.Apply(frame);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Rejected));
            Assert.That(result.Description, Is.Not.Empty);
            AssertReplies(result);
            Assert.That(device.State, Is.EqualTo(new SimulatedZ21State(true, false, 0)));
        }
    }

    [Test]
    public static void LocoDrive_IsNotModelledYet_AndGetsNoReply()
    {
        var result = new SimulatedZ21Device().Apply([0x0A, 0x00, 0x40, 0x00, 0xE4, 0x13, 0x00, 0x03, 0x80, 0x74]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.NotModelled));
            AssertReplies(result);
        }
    }

    [Test]
    public static void UnknownCommands_AreUnhandledAndGetNoReply()
    {
        var result = new SimulatedZ21Device().Apply([0x04, 0x00, 0x18, 0x00]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Unhandled));
            AssertReplies(result);
        }
    }

    private static byte[] SetFlags(uint flags) =>
        [0x08, 0x00, 0x50, 0x00, (byte)flags, (byte)(flags >> 8), (byte)(flags >> 16), (byte)(flags >> 24)];

    private static void AssertReplies(SimulatedZ21FrameResult result, params byte[][] expected)
    {
        Assert.That(result.Replies.Select(reply => reply.ToArray()), Is.EqualTo(expected));
    }
}
