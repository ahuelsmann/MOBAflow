// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using Moba.Backend.Protocol;
using Moba.Backend.Simulation;

[TestFixture]
internal class Z21MessageParserTests
{
    [TestCase((byte)0x00, false, false, false, false, TestName = "{m}(0x00_all_clear)")]
    [TestCase((byte)0x01, true, false, false, false, TestName = "{m}(0x01_emergency_stop)")]
    [TestCase((byte)0x02, false, true, false, false, TestName = "{m}(0x02_track_power_off)")]
    [TestCase((byte)0x04, false, false, true, false, TestName = "{m}(0x04_short_circuit)")]
    [TestCase((byte)0x20, false, false, false, true, TestName = "{m}(0x20_programming_mode)")]
    [TestCase((byte)0x07, true, true, true, false, TestName = "{m}(0x07_emergency_trackoff_short)")]
    [TestCase((byte)0x27, true, true, true, true, TestName = "{m}(0x27_all_four_flags)")]
    public void TryParseXBusStatus_ParsesFlagsFromLanXStatusChanged(
        byte bitmask,
        bool expectedEmergencyStop,
        bool expectedTrackOff,
        bool expectedShortCircuit,
        bool expectedProgramming)
    {
        var xor = (byte)(0x62 ^ 0x22 ^ bitmask);
        var data = new byte[] { 0x08, 0x00, 0x40, 0x00, 0x62, 0x22, bitmask, xor };

        var status = Z21MessageParser.TryParseXBusStatus(data);

        Assert.That(status, Is.EqualTo(new XBusStatus(
            expectedEmergencyStop,
            expectedTrackOff,
            expectedShortCircuit,
            expectedProgramming)));
    }

    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x00, 0x61, 0x00, 0x61 }, false, true, false, false, TestName = "{m}(61_00_61)")]
    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x00, 0x61, 0x01, 0x60 }, false, false, false, false, TestName = "{m}(61_01_60)")]
    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x00, 0x61, 0x02, 0x63 }, false, false, false, true, TestName = "{m}(61_02_63)")]
    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x00, 0x61, 0x08, 0x69 }, false, true, true, false, TestName = "{m}(61_08_69)")]
    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x00, 0x81, 0x00, 0x81 }, true, false, false, false, TestName = "{m}(81_00_81)")]
    public void TryParseXBusStatus_ParsesDiscreteLanXBroadcastFrames(
        byte[] data,
        bool expectedEmergencyStop,
        bool expectedTrackOff,
        bool expectedShortCircuit,
        bool expectedProgramming)
    {
        var status = Z21MessageParser.TryParseXBusStatus(data);

        Assert.That(status, Is.EqualTo(new XBusStatus(
            expectedEmergencyStop,
            expectedTrackOff,
            expectedShortCircuit,
            expectedProgramming)
        {
            // Emergency stop (0x81) and programming mode (0x61 0x02) say nothing about track power.
            ReportsTrackPower = !expectedEmergencyStop && !expectedProgramming
        }));
    }

    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x00, 0x61, 0x12, 0x73 }, TestName = "{m}(61_12_cv_nack_sc)")]
    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x00, 0x61, 0x13, 0x72 }, TestName = "{m}(61_13_cv_nack)")]
    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x00, 0x61, 0x82, 0xE3 }, TestName = "{m}(61_82_unknown_command)")]
    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x00, 0x61, 0x03, 0x62 }, TestName = "{m}(61_03_unknown_db0)")]
    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x00, 0x81, 0x01, 0x80 }, TestName = "{m}(81_01_unknown_db0)")]
    [TestCase(new byte[] { 0x08, 0x00, 0x40, 0x00, 0x62, 0x21, 0x00, 0x43 }, TestName = "{m}(62_21_unknown_db0)")]
    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x00, 0x61, 0x00, 0x60 }, TestName = "{m}(61_00_bad_xor)")]
    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x00, 0x81, 0x00, 0x80 }, TestName = "{m}(81_00_bad_xor)")]
    [TestCase(new byte[] { 0x08, 0x00, 0x40, 0x00, 0x62, 0x22, 0x07, 0x46 }, TestName = "{m}(62_22_bad_xor)")]
    [TestCase(new byte[0], TestName = "{m}(empty_frame)")]
    [TestCase(new byte[] { 0x06, 0x00, 0x40, 0x00, 0x61, 0x00 }, TestName = "{m}(61_truncated)")]
    [TestCase(new byte[] { 0x06, 0x00, 0x40, 0x00, 0x81, 0x00 }, TestName = "{m}(81_truncated)")]
    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x00, 0x62, 0x22, 0x07 }, TestName = "{m}(62_truncated_no_xor)")]
    [TestCase(new byte[] { 0x08, 0x00, 0x40, 0x00, 0x61, 0x00, 0x61 }, TestName = "{m}(61_mismatched_datalen)")]
    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x00, 0x61, 0x00, 0x61, 0x00 }, TestName = "{m}(61_trailing_byte)")]
    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x01, 0x61, 0x00, 0x61 }, TestName = "{m}(non_zero_header_msb)")]
    [TestCase(new byte[] { 0x07, 0x00, 0x84, 0x00, 0x61, 0x00, 0x61 }, TestName = "{m}(non_lan_x_header)")]
    public void TryParseXBusStatus_InvalidOrUnknownFrames_ReturnsNull(byte[] data)
    {
        Assert.That(Z21MessageParser.TryParseXBusStatus(data), Is.Null);
    }

    [Test]
    public void TryParseXBusStatus_AgreesWithSimulatedZ21DeviceBroadcastsAndSystemState()
    {
        var device = new SimulatedZ21Device();
        device.Apply([0x08, 0x00, 0x50, 0x00, 0x01, 0x01, 0x00, 0x00]); // Driving (0x01) + SystemState (0x100)

        byte[] getStatusCmd = [0x07, 0x00, 0x40, 0x00, 0x21, 0x24, 0x05];
        byte[] trackPowerOffCmd = [0x07, 0x00, 0x40, 0x00, 0x21, 0x80, 0xA1];
        byte[] trackPowerOnCmd = [0x07, 0x00, 0x40, 0x00, 0x21, 0x81, 0xA0];
        byte[] stopCmd = [0x06, 0x00, 0x40, 0x00, 0x80, 0x80];

        AssertConsistentTransition(
            device.Apply(trackPowerOffCmd),
            device.Apply(getStatusCmd),
            new XBusStatus(emergencyStop: false, trackOff: true, shortCircuit: false, programming: false));

        AssertConsistentTransition(
            device.Apply(trackPowerOnCmd),
            device.Apply(getStatusCmd),
            new XBusStatus(emergencyStop: false, trackOff: false, shortCircuit: false, programming: false));

        AssertConsistentTransition(
            device.Apply(stopCmd),
            device.Apply(getStatusCmd),
            new XBusStatus(emergencyStop: true, trackOff: false, shortCircuit: false, programming: false));

        AssertConsistentTransition(
            device.Apply(trackPowerOnCmd),
            device.Apply(getStatusCmd),
            new XBusStatus(emergencyStop: false, trackOff: false, shortCircuit: false, programming: false));

        // TrackPowerOff -> Stop leaves track voltage off while activating emergency stop (CentralState = 0x03).
        var offResult = device.Apply(trackPowerOffCmd);
        var offStatus = Z21MessageParser.TryParseXBusStatus(offResult.Replies[0].ToArray());
        var stoppedWhileOffResult = device.Apply(stopCmd);
        var stoppedParsed = Z21MessageParser.TryParseXBusStatus(stoppedWhileOffResult.Replies[0].ToArray());
        var stoppedMerged = Z21MessageParser.MergeXBusStatus(
            stoppedWhileOffResult.Replies[0].ToArray(),
            stoppedParsed!,
            offStatus);
        var statusWhileOffAndStopped = Z21MessageParser.TryParseXBusStatus(device.Apply(getStatusCmd).Replies[0].ToArray());

        Assert.That(stoppedMerged, Is.EqualTo(new XBusStatus(emergencyStop: true, trackOff: true, shortCircuit: false, programming: false) { ReportsTrackPower = false }));
        Assert.That(statusWhileOffAndStopped, Is.EqualTo(stoppedMerged with { ReportsTrackPower = true }));

        // PowerOn -> Stop -> TrackPowerOff: simulator keeps EmergencyStop active when track voltage goes off (0x01 -> 0x03).
        device.Apply(trackPowerOnCmd);
        var stoppedAfterOn = device.Apply(stopCmd);
        var stoppedStatusAfterOn = Z21MessageParser.TryParseXBusStatus(stoppedAfterOn.Replies[0].ToArray());
        var powerOffAfterStop = device.Apply(trackPowerOffCmd);
        Assert.That(powerOffAfterStop.Replies, Has.Count.EqualTo(2));
        var bcStatus = Z21MessageParser.TryParseXBusStatus(powerOffAfterStop.Replies[0].ToArray());
        var mergedAfterOff = Z21MessageParser.MergeXBusStatus(
            powerOffAfterStop.Replies[0].ToArray(),
            bcStatus!,
            stoppedStatusAfterOn);
        var parsedSystemState = Z21MessageParser.TryParseSystemState(
            powerOffAfterStop.Replies[1].ToArray(),
            out _, out _, out _, out _, out _, out _,
            out var centralState, out _);
        Assert.That(parsedSystemState, Is.True);
        var reconciledStatus = new XBusStatus(
            emergencyStop: (centralState & Z21Protocol.CentralState.EmergencyStop) != 0,
            trackOff: (centralState & Z21Protocol.CentralState.TrackVoltageOff) != 0,
            shortCircuit: (centralState & Z21Protocol.CentralState.ShortCircuit) != 0,
            programming: (centralState & Z21Protocol.CentralState.ProgrammingModeActive) != 0);
        var expectedAfterOff = Z21MessageParser.TryParseXBusStatus(device.Apply(getStatusCmd).Replies[0].ToArray());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(mergedAfterOff, Is.EqualTo(expectedAfterOff));
            Assert.That(reconciledStatus, Is.EqualTo(expectedAfterOff));
        }
    }

    [Test]
    public void MergeXBusStatus_WithNullPrior_KeepsTrackOffTrueForPartialBroadcasts()
    {
        byte[] programming = [0x07, 0x00, 0x40, 0x00, 0x61, 0x02, 0x63];
        byte[] stopped = [0x07, 0x00, 0x40, 0x00, 0x81, 0x00, 0x81];

        var progMerged = Z21MessageParser.MergeXBusStatus(programming, Z21MessageParser.TryParseXBusStatus(programming)!, previous: null);
        var stoppedMerged = Z21MessageParser.MergeXBusStatus(stopped, Z21MessageParser.TryParseXBusStatus(stopped)!, previous: null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(progMerged, Is.EqualTo(new XBusStatus(emergencyStop: false, trackOff: true, shortCircuit: false, programming: true) { ReportsTrackPower = false }));
            Assert.That(stoppedMerged, Is.EqualTo(new XBusStatus(emergencyStop: true, trackOff: true, shortCircuit: false, programming: false) { ReportsTrackPower = false }));
        }
    }

    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x00, 0x61, 0x00, 0x61 }, true, TestName = "{m}(TrackPowerOff)")]
    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x00, 0x61, 0x01, 0x60 }, false, TestName = "{m}(TrackPowerOn)")]
    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x00, 0x61, 0x08, 0x69 }, true, TestName = "{m}(ShortCircuit)")]
    [TestCase(new byte[] { 0x08, 0x00, 0x40, 0x00, 0x62, 0x22, 0x00, 0x40 }, false, TestName = "{m}(StatusChanged)")]
    public void MergeXBusStatus_PowerFrameAfterAPartialFrame_ReportsTrackPower(byte[] frame, bool expectedTrackOff)
    {
        byte[] stopped = [0x07, 0x00, 0x40, 0x00, 0x81, 0x00, 0x81];
        var assumed = Z21MessageParser.MergeXBusStatus(stopped, Z21MessageParser.TryParseXBusStatus(stopped)!, previous: null);

        var merged = Z21MessageParser.MergeXBusStatus(frame, Z21MessageParser.TryParseXBusStatus(frame)!, assumed);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(assumed.ReportsTrackPower, Is.False);
            Assert.That(merged.ReportsTrackPower, Is.True);
            Assert.That(merged.TrackOff, Is.EqualTo(expectedTrackOff));
        }
    }

    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x00, 0x81, 0x00, 0x81 }, TestName = "{m}(EmergencyStop)")]
    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x00, 0x61, 0x02, 0x63 }, TestName = "{m}(ProgrammingMode)")]
    public void PartialFrame_NeverReportsTrackPower_EvenAfterAKnownStatus(byte[] frame)
    {
        var known = new XBusStatus(emergencyStop: false, trackOff: false, shortCircuit: false, programming: false);

        var parsed = Z21MessageParser.TryParseXBusStatus(frame)!;
        var merged = Z21MessageParser.MergeXBusStatus(frame, parsed, known);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(parsed.ReportsTrackPower, Is.False);
            Assert.That(merged.ReportsTrackPower, Is.False);
            Assert.That(merged.TrackOff, Is.False, "The earlier value is kept.");
        }
    }

    [Test]
    public void MergeXBusStatus_DiscreteBroadcastsOnlyUpdateTheirOwnConfirmedFlags()
    {
        byte[] trackOff = [0x07, 0x00, 0x40, 0x00, 0x61, 0x00, 0x61];
        byte[] shortCircuit = [0x07, 0x00, 0x40, 0x00, 0x61, 0x08, 0x69];
        byte[] programming = [0x07, 0x00, 0x40, 0x00, 0x61, 0x02, 0x63];

        var afterShortFromPowerOn = Z21MessageParser.MergeXBusStatus(
            shortCircuit,
            Z21MessageParser.TryParseXBusStatus(shortCircuit)!,
            new XBusStatus(emergencyStop: false, trackOff: false, shortCircuit: false, programming: false));
        var afterTrackOffFollowingShort = Z21MessageParser.MergeXBusStatus(
            trackOff,
            Z21MessageParser.TryParseXBusStatus(trackOff)!,
            afterShortFromPowerOn);
        var afterProgrammingFollowingShort = Z21MessageParser.MergeXBusStatus(
            programming,
            Z21MessageParser.TryParseXBusStatus(programming)!,
            afterShortFromPowerOn);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(afterShortFromPowerOn, Is.EqualTo(new XBusStatus(emergencyStop: false, trackOff: true, shortCircuit: true, programming: false)));
            Assert.That(afterTrackOffFollowingShort, Is.EqualTo(new XBusStatus(emergencyStop: false, trackOff: true, shortCircuit: true, programming: false)));
            Assert.That(afterProgrammingFollowingShort, Is.EqualTo(new XBusStatus(emergencyStop: false, trackOff: true, shortCircuit: true, programming: true) { ReportsTrackPower = false }));
        }
    }

    private static void AssertConsistentTransition(
        SimulatedZ21FrameResult broadcastResult,
        SimulatedZ21FrameResult statusQueryResult,
        XBusStatus expected)
    {
        Assert.That(broadcastResult.Replies, Has.Count.EqualTo(2));
        Assert.That(statusQueryResult.Replies, Has.Count.EqualTo(1));

        var xBusBroadcastStatus = Z21MessageParser.TryParseXBusStatus(broadcastResult.Replies[0].ToArray());
        var queriedStatus = Z21MessageParser.TryParseXBusStatus(statusQueryResult.Replies[0].ToArray());
        var systemStateOk = Z21MessageParser.TryParseSystemState(
            broadcastResult.Replies[1].ToArray(),
            out _, out _, out _, out _, out _, out _, out var centralState, out _);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(xBusBroadcastStatus, Is.EqualTo(expected with { ReportsTrackPower = !expected.EmergencyStop }));
            Assert.That(queriedStatus, Is.EqualTo(expected));
            Assert.That(systemStateOk, Is.True);
            Assert.That((centralState & Z21Protocol.CentralState.EmergencyStop) != 0, Is.EqualTo(expected.EmergencyStop));
            Assert.That((centralState & Z21Protocol.CentralState.TrackVoltageOff) != 0, Is.EqualTo(expected.TrackOff));
            Assert.That((centralState & Z21Protocol.CentralState.ShortCircuit) != 0, Is.EqualTo(expected.ShortCircuit));
            Assert.That((centralState & Z21Protocol.CentralState.ProgrammingModeActive) != 0, Is.EqualTo(expected.Programming));
        }
    }

    [Test]
    public void TryParseSystemState_Works()
    {
        // 14-00-84-00 + 16 bytes payload (20 bytes total per Z21 LAN Protocol §2.18)
        var data = new byte[]
        {
            0x14,0x00,0x84,0x00,
            0x10,0x00, // mainCurrent 16
            0x20,0x00, // progCurrent 32
            0x30,0x00, // filteredMainCurrent 48
            0x40,0x00, // temperature 64
            0x50,0x00, // supplyVoltage 80
            0x60,0x00, // vccVoltage 96
            0xAA,      // centralState
            0xBB,      // centralStateEx
            0x00,      // reserved
            0x79       // capabilities
        };
        var ok = Z21MessageParser.TryParseSystemState(data, out var main, out var prog, out var filt, out var temp, out var supply, out var vcc, out var st, out var stex);
        Assert.That(ok, Is.True);
        Assert.That(main, Is.EqualTo(16));
        Assert.That(prog, Is.EqualTo(32));
        Assert.That(filt, Is.EqualTo(48));
        Assert.That(temp, Is.EqualTo(64));
        Assert.That(supply, Is.EqualTo(80));
        Assert.That(vcc, Is.EqualTo(96));
        Assert.That(st, Is.EqualTo(0xAA));
        Assert.That(stex, Is.EqualTo(0xBB));
    }

    [TestCase(17, TestName = "{m}(17_bytes)")]
    [TestCase(18, TestName = "{m}(18_bytes)")]
    [TestCase(19, TestName = "{m}(19_bytes)")]
    public void TryParseSystemState_TruncatedFrame_ReturnsFalse(int length)
    {
        var data = new byte[length];
        data[0] = 0x14;
        data[2] = Z21Protocol.Header.LAN_SYSTEMSTATE;

        var ok = Z21MessageParser.TryParseSystemState(data, out _, out _, out _, out _, out _, out _, out _, out _);

        Assert.That(ok, Is.False);
    }

    [Test]
    public void TryParseSystemState_MismatchedDataLen_ReturnsFalse()
    {
        var data = new byte[20];
        data[0] = 0x12; // declares 18 instead of 20
        data[2] = Z21Protocol.Header.LAN_SYSTEMSTATE;

        var ok = Z21MessageParser.TryParseSystemState(data, out _, out _, out _, out _, out _, out _, out _, out _);

        Assert.That(ok, Is.False);
    }
}
