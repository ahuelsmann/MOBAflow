// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Contracts;

using Moba.Contracts.Runtime;
using Moba.Domain;

[TestFixture]
internal sealed class RuntimeSnapshotRemoteFilterTests
{
    [Test]
    public void ForMobasmartBroadcast_KeepsSignalBoxAndJourneys_StripsLocomotiveStates()
    {
        var signalId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var journeyId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

        var full = new MobaRuntimeSnapshot
        {
            IsConnected = true,
            SignalBoxElements =
            (SignalBoxElementRuntimeSnapshot[])[
                new SignalBoxElementRuntimeSnapshot
                {
                    ElementId = signalId,
                    Name = "S1",
                    Kind = SignalBoxElementKind.Signal,
                    SignalAspect = SignalAspect.Hp0
                }
            ],
            JourneyStates = new Dictionary<Guid, JourneyRuntimeSnapshot>
            {
                [journeyId] = new JourneyRuntimeSnapshot
                {
                    JourneyId = journeyId,
                    IsActive = true
                }
            },
            LocomotiveStates = new Dictionary<int, LocomotiveRuntimeSnapshot>
            {
                [3] = new LocomotiveRuntimeSnapshot
                {
                    Address = 3,
                    Speed = 55,
                    IsForward = true,
                    Functions = 0x04
                }
            },
            LocomotiveFleet =
            (LocomotiveFleetSnapshot[])[
                new LocomotiveFleetSnapshot
                {
                    LocomotiveId = Guid.NewGuid(),
                    Name = "BR 110",
                    DigitalAddress = 3
                }
            ]
        };

        var slim = RuntimeSnapshotRemoteFilter.ForMobasmartBroadcast(full);

        Assert.Multiple(() =>
        {
            Assert.That(slim.LocomotiveStates, Is.Empty);
            Assert.That(slim.SignalBoxElements, Has.Count.EqualTo(1));
            Assert.That(slim.SignalBoxElements[0].SignalAspect, Is.EqualTo(SignalAspect.Hp0));
            Assert.That(slim.JourneyStates, Has.Count.EqualTo(1));
            Assert.That(slim.LocomotiveFleet, Has.Count.EqualTo(1));
            Assert.That(slim.IsConnected, Is.True);
        });
    }

    [Test]
    public void ForMobasmartBroadcast_KeepsWhetherTrackPowerIsKnown_AcrossJson([Values] bool isKnown)
    {
        var full = new MobaRuntimeSnapshot { IsConnected = true, IsTrackPowerKnown = isKnown };

        var json = RuntimeJsonSerializer.Serialize(RuntimeSnapshotRemoteFilter.ForMobasmartBroadcast(full));
        var received = RuntimeJsonSerializer.Deserialize(json);

        Assert.That(received!.IsTrackPowerKnown, Is.EqualTo(isKnown));
    }

    [Test]
    public void SnapshotWithoutTheTrackPowerKnownField_ReadsAsUnknown()
    {
        var received = RuntimeJsonSerializer.Deserialize("{\"isConnected\":true,\"isTrackPowerOn\":false}");

        Assert.That(received!.IsTrackPowerKnown, Is.False);
    }

    [Test]
    public void ForMobasmartBroadcast_ReducesPayloadSize_ForTypicalFleet()
    {
        var locomotiveStates = new Dictionary<int, LocomotiveRuntimeSnapshot>();
        for (var address = 1; address <= 20; address++)
        {
            locomotiveStates[address] = new LocomotiveRuntimeSnapshot
            {
                Address = address,
                Speed = address * 2,
                IsForward = address % 2 == 0,
                Functions = (uint)address
            };
        }

        var full = new MobaRuntimeSnapshot
        {
            IsConnected = true,
            LocomotiveStates = locomotiveStates,
            SignalBoxElements =
            (SignalBoxElementRuntimeSnapshot[])[
                new SignalBoxElementRuntimeSnapshot
                {
                    ElementId = Guid.NewGuid(),
                    Name = "S1",
                    Kind = SignalBoxElementKind.Signal,
                    SignalAspect = SignalAspect.Ks1
                }
            ]
        };

        var fullBytes = System.Text.Encoding.UTF8.GetByteCount(RuntimeJsonSerializer.Serialize(full));
        var slimBytes = System.Text.Encoding.UTF8.GetByteCount(
            RuntimeJsonSerializer.Serialize(RuntimeSnapshotRemoteFilter.ForMobasmartBroadcast(full)));

        Assert.That(slimBytes, Is.LessThan(fullBytes));
        TestContext.Out.WriteLine($"Full snapshot: {fullBytes} bytes, slim: {slimBytes} bytes");
    }
}
