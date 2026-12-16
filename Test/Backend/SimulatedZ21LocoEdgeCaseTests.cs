// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Backend;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Network;
using Moba.Backend.Service.ProjectRuntimes;
using Moba.Backend.Simulation;
using Moba.Common.Events;
using Moba.Domain;
using Moba.Test.Helpers;
using Moba.Test.Mocks;

using System.Collections.Concurrent;
using System.Net;

/// <summary>
/// The class H edge-case list of #476 S3a (design note revision 2): does the simulator's state and reply match what a
/// real Z21 does for the frames the app sends, and does nothing leak to real hardware? Each test names its case.
/// Cases 17-20 and 23 (address boundaries, markers, rejection precedence) are rows of
/// <see cref="SimulatedZ21LocoDriveTests"/>.
/// </summary>
[TestFixture]
internal static class SimulatedZ21LocoEdgeCaseTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly int[] Loco3 = [3];

    // ---------------------------------------------------------------- Ordering / races

    [Test]
    public static async Task Case01_ConcurrentDrivesOnOneLoco_EndInTheLastCapturedState_AndReplyInCaptureOrder()
    {
        var session = await Session.StartAsync(0x0000_0001).ConfigureAwait(false);
        await using var sessionLifetime = session.ConfigureAwait(false);
        await session.SendAsync(SimulatedZ21TestFrames.GetLocoInfo3).ConfigureAwait(false);
        await session.WaitForLocoInfosAsync(1).ConfigureAwait(false);

        await Task.WhenAll(Enumerable.Range(0, 50).Select(index =>
            Task.Run(() => session.SendAsync(SimulatedZ21TestFrames.DriveShort(3, (byte)(0x80 | (index + 2))))))).ConfigureAwait(false);
        await session.WaitForLocoInfosAsync(51).ConfigureAwait(false);

        var capturedSpeeds = session.Transport.GetWireFrames()
            .Select(frame => frame.Data.ToArray())
            .Where(frame => frame[4] == 0xE4)
            .Select(frame => frame[8])
            .ToArray();
        var deliveredSpeeds = session.LocoInfos.Skip(1).Select(frame => frame[8]).ToArray();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(capturedSpeeds, Has.Length.EqualTo(50));
            Assert.That(deliveredSpeeds, Is.EqualTo(capturedSpeeds), "LOCO_INFO order equals capture order, none lost.");
            Assert.That(session.Transport.GetLocos().Single().RawSpeed, Is.EqualTo(capturedSpeeds[^1] & 0x7F));
        }
    }

    [Test]
    public static async Task Case02_ConcurrentDrivesOnTwoLocos_KeepEachLocosOwnLastState()
    {
        var session = await Session.StartAsync(0x0001_0000).ConfigureAwait(false);
        await using var sessionLifetime = session.ConfigureAwait(false);

        await Task.WhenAll(Enumerable.Range(0, 40).Select(index => Task.Run(() => session.SendAsync(index % 2 == 0
            ? SimulatedZ21TestFrames.DriveShort(3, (byte)(0x80 | (index + 2)))
            : Drive128((byte)(index + 2)))))).ConfigureAwait(false);

        var frames = session.Transport.GetWireFrames().Select(frame => frame.Data.ToArray()).ToArray();
        var last3 = frames.Last(frame => frame[7] == 0x03)[8];
        var last128 = frames.Last(frame => frame[6] == 0xC0)[8];
        Assert.That(session.Transport.GetLocos(), Is.EqualTo(new[]
        {
            new SimulatedZ21LocoState(3, Forward: true, RawSpeed: (byte)(last3 & 0x7F)),
            new SimulatedZ21LocoState(128, Forward: false, RawSpeed: last128)
        }));
    }

    [Test]
    public static async Task Case03_ALocoInfoQueuedWhenTheSessionStops_IsNeverDelivered_ButTheStateIsApplied()
    {
        var session = await Session.StartAsync(0x0000_0001, blockFirstDelivery: true).ConfigureAwait(false);
        await using var sessionLifetime = session.ConfigureAwait(false);
        await session.SendAsync(SimulatedZ21TestFrames.GetLocoInfo3).ConfigureAwait(false);
        session.WaitUntilBlocked();
        await session.SendAsync(SimulatedZ21TestFrames.Drive3ForwardStep10).ConfigureAwait(false);

        var stop = Task.Run(session.Transport.StopAsync);
        Assert.That(SpinWait.SpinUntil(() => !session.Transport.IsConnected, Timeout), Is.True);
        session.Release();
        await stop.WaitAsync(Timeout).ConfigureAwait(false);
        await session.Transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
        await session.SendAsync(SimulatedZ21TestFrames.GetStatus).ConfigureAwait(false);
        await session.WaitForAsync(frame => frame[4] == 0x62).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.LocoInfos, Is.EqualTo(new[] { SimulatedZ21TestFrames.LocoInfo3ForwardStop }));
            Assert.That(session.Transport.GetLocos(), Is.EqualTo(new[] { new SimulatedZ21LocoState(3, true, 0x0B) }));
        }
    }

    [Test]
    public static async Task Case04_DisposeDuringALocoInfoDelivery_DeliversNothingAfterItReturned()
    {
        var session = await Session.StartAsync(0x0001_0000, blockFirstDelivery: true).ConfigureAwait(false);
        await using var sessionLifetime = session.ConfigureAwait(false);
        await session.SendAsync(SimulatedZ21TestFrames.Drive3ForwardStep10).ConfigureAwait(false);
        session.WaitUntilBlocked();
        await session.SendAsync(SimulatedZ21TestFrames.Drive3ReverseStep10).ConfigureAwait(false);

        var dispose = Task.Run(session.Transport.Dispose);
        // Dispose has closed the transport and now waits for the blocked delivery; only then is it released.
        Assert.That(SpinWait.SpinUntil(() => !session.Transport.IsConnected, Timeout), Is.True);
        session.Release();
        await dispose.WaitAsync(Timeout).ConfigureAwait(false);
        var deliveredAtDispose = session.LocoInfos.Length;
        await Task.Delay(100).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(deliveredAtDispose, Is.EqualTo(1));
            Assert.That(session.LocoInfos, Has.Length.EqualTo(1));
        }
    }

    [Test]
    public static async Task Case05_AHandlerThatDrivesAgain_DoesNotDeadlock_AndKeepsFifoOrder()
    {
        var session = await Session.StartAsync(0x0001_0000).ConfigureAwait(false);
        await using var sessionLifetime = session.ConfigureAwait(false);
        var sentFromHandler = 0;
        session.Transport.Received += (_, args) =>
        {
            if (args.Buffer[4] == 0xEF && Interlocked.Exchange(ref sentFromHandler, 1) == 0)
            {
                _ = session.Transport.SendAsync(SimulatedZ21TestFrames.Drive3ReverseStep10);
            }
        };

        await session.SendAsync(SimulatedZ21TestFrames.Drive3ForwardStep10).ConfigureAwait(false);
        await session.WaitForLocoInfosAsync(2).ConfigureAwait(false);

        Assert.That(session.LocoInfos, Is.EqualTo(new[]
        {
            SimulatedZ21TestFrames.LocoInfo3ForwardStep10, SimulatedZ21TestFrames.LocoInfo3ReverseStep10
        }));
    }

    [Test]
    public static async Task Case06_AStopRacingADrive_EndsInTheCaptureOrder_AndRepliesFollowIt()
    {
        var session = await Session.StartAsync(0x0000_0001).ConfigureAwait(false);
        await using var sessionLifetime = session.ConfigureAwait(false);
        await session.SendAsync(SimulatedZ21TestFrames.Drive3ForwardStep10).ConfigureAwait(false);
        await session.SendAsync(SimulatedZ21TestFrames.GetLocoInfo3).ConfigureAwait(false);
        await session.WaitForLocoInfosAsync(1).ConfigureAwait(false);

        await Task.WhenAll(
            Task.Run(() => session.SendAsync(SimulatedZ21TestFrames.Stop)),
            Task.Run(() => session.SendAsync(SimulatedZ21TestFrames.Drive3ReverseStep10))).ConfigureAwait(false);
        await session.WaitForAsync(frame => frame[4] == 0x81).ConfigureAwait(false);
        await session.WaitForLocoInfosAsync(2).ConfigureAwait(false);

        var stopFirst = session.Transport.GetWireFrames()[^2].Data.Span[4] == 0x80;
        var order = session.Received.Where(frame => frame[4] is 0x81 or 0xEF).Skip(1).Select(frame => frame[4]).ToArray();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(order, Is.EqualTo(stopFirst ? new byte[] { 0x81, 0xEF } : [0xEF, 0x81]));
            Assert.That(session.Transport.GetLocos().Single(),
                Is.EqualTo(new SimulatedZ21LocoState(3, Forward: false, RawSpeed: stopFirst ? (byte)0x0B : (byte)0x01)));
        }
    }

    // ---------------------------------------------------------------- Stale state

    [Test]
    public static async Task Case07_AReconnect_ResetsFlagsAndSubscriptions_ButKeepsTheLocoState()
    {
        var session = await Session.StartAsync(0x0000_0001).ConfigureAwait(false);
        await using var sessionLifetime = session.ConfigureAwait(false);
        await session.SendAsync(SimulatedZ21TestFrames.GetLocoInfo3).ConfigureAwait(false);
        await session.SendAsync(SimulatedZ21TestFrames.Drive3ForwardStep10).ConfigureAwait(false);

        await session.Transport.StopAsync().ConfigureAwait(false);
        await session.Transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.Transport.GetState().BroadcastFlags, Is.Zero);
            Assert.That(session.Transport.GetSubscribedLocos(), Is.Empty);
            Assert.That(session.Transport.GetLocos(), Is.EqualTo(new[] { new SimulatedZ21LocoState(3, true, 0x0B) }));
        }
    }

    [Test]
    public static void Case08_Logoff_ClearsFlagsAndSubscriptions_ALaterDriveGetsNoLocoInfo_TheStateStays()
    {
        var device = new SimulatedZ21Device();
        device.Apply(SimulatedZ21TestFrames.SetFlags(0x0000_0001));
        device.Apply(SimulatedZ21TestFrames.GetLocoInfo3);
        device.Apply(SimulatedZ21TestFrames.Drive3ForwardStep10);

        var logoff = device.Apply(SimulatedZ21TestFrames.Logoff);
        var drive = device.Apply(SimulatedZ21TestFrames.Drive3ReverseStep10);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(logoff.EndsSubscription, Is.True);
            SimulatedZ21TestFrames.AssertReplies(drive);
            Assert.That(device.State.BroadcastFlags, Is.Zero);
            Assert.That(device.SubscribedLocos, Is.Empty);
            Assert.That(device.Locos, Is.EqualTo(new[] { new SimulatedZ21LocoState(3, false, 0x0B) }));
        }
    }

    [Test]
    public static async Task Case09_RepliesQueuedBeforeALogoff_AreNotDelivered_LaterRepliesAre()
    {
        var session = await Session.StartAsync(0x0000_0001, blockFirstDelivery: true).ConfigureAwait(false);
        await using var sessionLifetime = session.ConfigureAwait(false);
        await session.SendAsync(SimulatedZ21TestFrames.GetStatus).ConfigureAwait(false);
        session.WaitUntilBlocked();
        await session.SendAsync(SimulatedZ21TestFrames.GetLocoInfo3).ConfigureAwait(false);
        await session.SendAsync(SimulatedZ21TestFrames.Logoff).ConfigureAwait(false);
        await session.SendAsync(SimulatedZ21TestFrames.GetLocoInfo128).ConfigureAwait(false);

        session.Release();
        await session.WaitForLocoInfosAsync(1).ConfigureAwait(false);
        await Task.Delay(50).ConfigureAwait(false);

        Assert.That(session.LocoInfos, Is.EqualTo(new[]
        {
            new byte[] { 0x0F, 0x00, 0x40, 0x00, 0xEF, 0xC0, 0x80, 0x04, 0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0x2B }
        }), "Only the reply to the GET after the logoff arrives.");
    }

    [Test]
    public static async Task Case10_ASubscriptionFromTheLastSession_NeverYieldsABroadcastInTheNextOne()
    {
        var session = await Session.StartAsync(0x0000_0001).ConfigureAwait(false);
        await using var sessionLifetime = session.ConfigureAwait(false);
        await session.SendAsync(SimulatedZ21TestFrames.GetLocoInfo3).ConfigureAwait(false);
        await session.WaitForLocoInfosAsync(1).ConfigureAwait(false);

        await session.Transport.StopAsync().ConfigureAwait(false);
        await session.Transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
        await session.SendAsync(SimulatedZ21TestFrames.SetFlags(0x0000_0001)).ConfigureAwait(false);
        await session.SendAsync(SimulatedZ21TestFrames.Drive3ForwardStep10).ConfigureAwait(false);
        await session.SendAsync(SimulatedZ21TestFrames.GetStatus).ConfigureAwait(false);
        await session.WaitForAsync(frame => frame[4] == 0x62).ConfigureAwait(false);

        Assert.That(session.LocoInfos, Has.Length.EqualTo(1));
    }

    [Test]
    public static async Task Case11And12_AProjectSwitchKeepsTheSimulatedZ21_ARebuiltConnectionStartsEmpty()
    {
        var transports = new List<SimulatedZ21Transport>();
        var realTransports = 0;
        var policy = new Z21TransportPolicy(Z21TransportMode.SimulatorEnabled);
        var applicationBus = new EventBus(NullLogger<EventBus>.Instance);
        var registry = new Z21ConnectionRegistry(
            () => new ForwardingEventBus(new EventBus(NullLogger<EventBus>.Instance), applicationBus),
            bus => TestRuntimes.CreateZ21(new Z21TransportSelector(
                policy,
                () =>
                {
                    Interlocked.Increment(ref realTransports);
                    return new FakeUdpClientWrapper();
                },
                () =>
                {
                    var transport = new SimulatedZ21Transport(
                        NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System);
                    transports.Add(transport);
                    return transport;
                }), bus));
        await using var registryLifetime = registry.ConfigureAwait(false);
        var projectA = SimulatedProject("A");
        var projectB = SimulatedProject("B");

        var leaseA = registry.Acquire(projectA);
        var conflicting = registry.Acquire(projectB);
        await leaseA.Z21.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
        await leaseA.Z21.SetLocoDriveAsync(3, 10, forward: true).ConfigureAwait(false);
        conflicting.Release();
        leaseA.Release();
        var leaseB = registry.Acquire(projectB);
        var sameZ21 = ReferenceEquals(leaseB.Z21, leaseA.Z21);
        var locosAfterSwitch = transports.Single().GetLocos();
        leaseB.Release();

        await registry.DisconnectUnusedAsync().ConfigureAwait(false);
        var rebuilt = registry.Acquire(projectA);
        await rebuilt.Z21.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(conflicting.ConflictProjectName, Is.EqualTo("A"), "One client session at a time.");
            Assert.That(sameZ21, Is.True, "A project switch reuses the connection of the one simulated Z21.");
            Assert.That(locosAfterSwitch, Is.EqualTo(new[] { new SimulatedZ21LocoState(3, true, 0x0B) }));
            Assert.That(transports, Has.Count.EqualTo(2));
            Assert.That(transports[^1].GetLocos(), Is.Empty, "A rebuilt connection owns a new, empty device.");
            Assert.That(realTransports, Is.Zero);
        }

        rebuilt.Release();
    }

    [Test]
    public static void Case13_TheSeventeenthSubscription_EvictsTheOldest()
    {
        var device = new SimulatedZ21Device();
        device.Apply(SimulatedZ21TestFrames.SetFlags(0x0000_0001));
        for (byte address = 1; address <= 17; address++)
        {
            device.Apply(SimulatedZ21TestFrames.GetLocoInfoShort(address));
        }

        var evicted = device.Apply(SimulatedZ21TestFrames.DriveShort(1, 0x85));
        var kept = device.Apply(SimulatedZ21TestFrames.DriveShort(17, 0x85));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(device.SubscribedLocos, Is.EqualTo(Enumerable.Range(2, 16)));
            SimulatedZ21TestFrames.AssertReplies(evicted);
            Assert.That(kept.Replies, Has.Count.EqualTo(1));
        }
    }

    [Test]
    public static void Case14_ARepeatedGet_UsesNoExtraSlot_AndDoesNotRefreshItsPosition()
    {
        var device = new SimulatedZ21Device();
        for (byte address = 1; address <= 16; address++)
        {
            device.Apply(SimulatedZ21TestFrames.GetLocoInfoShort(address));
        }

        var repeated = device.Apply(SimulatedZ21TestFrames.GetLocoInfoShort(1));
        var afterRepeat = device.SubscribedLocos.ToArray();
        device.Apply(SimulatedZ21TestFrames.GetLocoInfoShort(17));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(repeated.Replies, Has.Count.EqualTo(1), "A repeated GET is still answered.");
            Assert.That(afterRepeat, Is.EqualTo(Enumerable.Range(1, 16)));
            Assert.That(device.SubscribedLocos, Is.EqualTo(Enumerable.Range(2, 16)), "Loco 1 stays the oldest.");
        }
    }

    [Test]
    public static void Case15_DriveFrames_LeaveTheSubscriptionsUnchanged()
    {
        var device = new SimulatedZ21Device();
        device.Apply(SimulatedZ21TestFrames.GetLocoInfo3);

        device.Apply(SimulatedZ21TestFrames.Drive128ForwardStep1);
        device.Apply(SimulatedZ21TestFrames.Drive3ForwardStep10);

        Assert.That(device.SubscribedLocos, Is.EqualTo(Loco3));
    }

    // ---------------------------------------------------------------- Identity

    [Test]
    public static void Case16_TheLongFormOfAddress3_IsLoco3_AndTheEchoUsesTheShortForm()
    {
        var device = new SimulatedZ21Device();
        device.Apply(SimulatedZ21TestFrames.SetFlags(0x0000_0001));
        device.Apply(SimulatedZ21TestFrames.GetLocoInfo3);

        var longForm = device.Apply([0x0A, 0x00, 0x40, 0x00, 0xE4, 0x13, 0xC0, 0x03, 0x80, 0xB4]);
        var shortForm = device.Apply(SimulatedZ21TestFrames.Drive3ReverseStep10);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(longForm.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Accepted));
            Assert.That(longForm.Description, Does.Contain("long-form short address"));
            Assert.That(longForm.Drive!.LongForm, Is.True);
            SimulatedZ21TestFrames.AssertReplies(longForm, SimulatedZ21TestFrames.LocoInfo3ForwardStop);
            SimulatedZ21TestFrames.AssertReplies(shortForm, SimulatedZ21TestFrames.LocoInfo3ReverseStep10);
            Assert.That(device.Locos, Is.EqualTo(new[] { new SimulatedZ21LocoState(3, false, 0x0B) }));
        }
    }

    [Test]
    public static async Task Case21_RejectedUnsupportedAndNotModelledFrames_StayInTheWireCaptureByteExact()
    {
        var session = await Session.StartAsync(0).ConfigureAwait(false);
        await using var sessionLifetime = session.ConfigureAwait(false);
        byte[][] frames =
        [
            [0x0A, 0x00, 0x40, 0x00, 0xE4, 0x13, 0x00, 0x80, 0x82, 0xF5],
            [0x0A, 0x00, 0x40, 0x00, 0xE4, 0x12, 0x00, 0x03, 0x80, 0x75],
            [0x0A, 0x00, 0x40, 0x00, 0xE4, 0xF8, 0x00, 0x03, 0x40, 0x5F]
        ];

        foreach (var frame in frames)
        {
            await session.SendAsync(frame).ConfigureAwait(false);
        }

        var captured = session.Transport.GetWireFrames().Skip(1).Select(frame => frame.Data.ToArray());
        var outcomes = session.Transport.GetLog().Skip(1).Select(entry => entry.Outcome);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(captured, Is.EqualTo(frames));
            Assert.That(outcomes, Is.EqualTo(new[]
            {
                SimulatedZ21FrameOutcome.Rejected, SimulatedZ21FrameOutcome.Unsupported, SimulatedZ21FrameOutcome.NotModelled
            }));
        }
    }

    [Test]
    public static async Task Case22_DrivesReachOnlyTheirOwnTransport_TheSimulatorNeverAnotherOne()
    {
        var policy = new Z21TransportPolicy(Z21TransportMode.SimulatorEnabled);
        using var real = new FakeUdpClientWrapper();
        var realCreated = 0;
        var simulatorCreated = 0;
        using var simulated = new SimulatedZ21Transport(
            NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System);
        IUdpClientWrapper CreateReal()
        {
            Interlocked.Increment(ref realCreated);
            return real;
        }

        IUdpClientWrapper CreateSimulated()
        {
            Interlocked.Increment(ref simulatorCreated);
            return simulated;
        }

        using var simulatedSelector = new Z21TransportSelector(policy, CreateReal, CreateSimulated);
        using var realSelector = new Z21TransportSelector(policy, CreateReal, CreateSimulated);
        var simulatedZ21 = TestRuntimes.CreateZ21(simulatedSelector, new EventBus(NullLogger<EventBus>.Instance));
        var realZ21 = TestRuntimes.CreateZ21(realSelector, new EventBus(NullLogger<EventBus>.Instance));
        try
        {
            await simulatedZ21.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
            await simulatedZ21.SetLocoDriveAsync(3, 10, forward: true).ConfigureAwait(false);
            var realAfterSimulatedDrive = Volatile.Read(ref realCreated);
            await realZ21.ConnectAsync(IPAddress.Parse("192.168.0.111")).ConfigureAwait(false);
            await realZ21.SetLocoDriveAsync(128, 1, forward: true).ConfigureAwait(false);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(realAfterSimulatedDrive, Is.Zero, "A simulated drive creates no real transport.");
                Assert.That(simulatorCreated, Is.EqualTo(1));
                Assert.That(simulated.GetWireFrames().Select(frame => frame.Data.ToArray()),
                    Has.Some.EqualTo(SimulatedZ21TestFrames.Drive3ForwardStep10));
                Assert.That(simulated.GetWireFrames().Select(frame => frame.Data.ToArray()),
                    Has.None.EqualTo(SimulatedZ21TestFrames.Drive128ForwardStep1));
                Assert.That(real.SentPayloads, Has.Some.EqualTo(SimulatedZ21TestFrames.Drive128ForwardStep1));
                Assert.That(real.SentPayloads, Has.None.EqualTo(SimulatedZ21TestFrames.Drive3ForwardStep10));
            }
        }
        finally
        {
            await simulatedZ21.DisposeAsync().ConfigureAwait(false);
            await realZ21.DisposeAsync().ConfigureAwait(false);
        }
    }

    // ---------------------------------------------------------------- Cancellation / disposal

    [Test]
    public static async Task Case24_ACancelledSend_ReturnsACancelledTask_CapturesNothing_ChangesNothing()
    {
        var session = await Session.StartAsync(0).ConfigureAwait(false);
        await using var sessionLifetime = session.ConfigureAwait(false);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync().ConfigureAwait(false);

        Task? send = null;
        Assert.DoesNotThrow(() => send = session.Transport.SendAsync(SimulatedZ21TestFrames.Drive3ForwardStep10, cancellation.Token));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(send!.IsCanceled, Is.True);
            Assert.That(session.Transport.GetWireFrames(), Has.Count.EqualTo(1), "Only the flags frame of the setup.");
            Assert.That(session.Transport.GetLocos(), Is.Empty);
        }
    }

    [Test]
    public static async Task Case25_SendsAfterStopOrDispose_OrWithoutPayload_ReturnFaultedTasks_NeverThrowSynchronously()
    {
        var transport = new SimulatedZ21Transport(NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System);
        Task? beforeConnect = null;
        Task? withoutPayload = null;
        Task? afterStop = null;
        Task? afterDispose = null;

        Assert.DoesNotThrow(() => beforeConnect = transport.SendAsync(SimulatedZ21TestFrames.Handshake));
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
        Assert.DoesNotThrow(() => withoutPayload = transport.SendAsync(null!));
        await transport.StopAsync().ConfigureAwait(false);
        Assert.DoesNotThrow(() => afterStop = transport.SendAsync(SimulatedZ21TestFrames.Drive3ForwardStep10));
        transport.Dispose();
        Assert.DoesNotThrow(() => afterDispose = transport.SendAsync(SimulatedZ21TestFrames.Drive3ForwardStep10));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(beforeConnect!.Exception?.InnerException, Is.TypeOf<UdpNotConnectedException>());
            Assert.That(withoutPayload!.Exception?.InnerException, Is.TypeOf<ArgumentNullException>());
            Assert.That(afterStop!.Exception?.InnerException, Is.TypeOf<UdpNotConnectedException>());
            Assert.That(afterDispose!.Exception?.InnerException, Is.TypeOf<UdpNotConnectedException>());
            Assert.That(transport.GetWireFrames(), Is.Empty);
        }
    }

    [Test]
    public static async Task Case26_ACancelledHandshakeFollowedByDisconnect_LeavesNoSession_ALaterDriveFailsUncaptured()
    {
        using var transport = new SimulatedZ21Transport(
            NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System);
        var z21 = TestRuntimes.CreateZ21(transport, new EventBus(NullLogger<EventBus>.Instance));
        using var cancellation = new CancellationTokenSource();
        transport.Received += (_, _) => cancellation.Cancel();
        try
        {
            await Assert.CatchAsync<OperationCanceledException>(
                () => z21.ConnectAsync(SimulatedZ21Address.SimulatorAddress, cancellationToken: cancellation.Token)).ConfigureAwait(false);
            await z21.DisconnectAsync().ConfigureAwait(false);

            await Assert.ThrowsAsync<UdpNotConnectedException>(() => z21.SetLocoDriveAsync(3, 10, forward: true)).ConfigureAwait(false);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(transport.IsConnected, Is.False);
                Assert.That(transport.GetWireFrames().Where(frame => frame.Data.Length > 4 && frame.Data.Span[4] == 0xE4), Is.Empty);
                Assert.That(transport.GetLocos(), Is.Empty);
            }
        }
        finally
        {
            await z21.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Test]
    public static async Task Case27_ACancelledReconnect_InstallsNoSessionAndNoSubscriptions()
    {
        var session = await Session.StartAsync(0x0000_0001).ConfigureAwait(false);
        await using var sessionLifetime = session.ConfigureAwait(false);
        await session.SendAsync(SimulatedZ21TestFrames.GetLocoInfo3).ConfigureAwait(false);
        using var cancellation = new CancellationTokenSource();
        session.Transport.BeforeSessionInstall = cancellation.Cancel;

        await Assert.CatchAsync<OperationCanceledException>(() => session.Transport.ConnectAsync(
            SimulatedZ21Address.SimulatorAddress, cancellationToken: cancellation.Token)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.Transport.IsConnected, Is.False);
            Assert.That(session.Transport.GetSubscribedLocos(), Is.Empty);
            Assert.That(session.Transport.GetState().BroadcastFlags, Is.Zero);
        }
    }

    // ---------------------------------------------------------------- Mode switching

    [Test]
    public static void Case28_ADriveDuringTheEmergencyStop_IsStoredAsSent_AndTheStopStays()
    {
        var device = new SimulatedZ21Device();
        device.Apply(SimulatedZ21TestFrames.Stop);

        var drive = device.Apply(SimulatedZ21TestFrames.Drive3ForwardStep10);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(drive.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Accepted));
            Assert.That(drive.Description, Does.Contain("stored during emergency stop"));
            SimulatedZ21TestFrames.AssertReplies(device.Apply(SimulatedZ21TestFrames.GetStatus), SimulatedZ21TestFrames.StatusChanged(0x01));
            Assert.That(device.Locos, Is.EqualTo(new[] { new SimulatedZ21LocoState(3, true, 0x0B) }));
        }
    }

    [Test]
    public static void Case29_SetStop_SetsEveryKnownLocoToV1_KeepsTheDirection_WithoutALocoInfoBurst()
    {
        var device = new SimulatedZ21Device();
        device.Apply(SimulatedZ21TestFrames.SetFlags(0x0000_0001));
        device.Apply(SimulatedZ21TestFrames.Drive3ForwardStep10);
        device.Apply(SimulatedZ21TestFrames.Drive128ForwardStep1);
        device.Apply(SimulatedZ21TestFrames.GetLocoInfo3);

        var stop = device.Apply(SimulatedZ21TestFrames.Stop);
        var info = device.Apply(SimulatedZ21TestFrames.GetLocoInfo3);

        using (Assert.EnterMultipleScope())
        {
            SimulatedZ21TestFrames.AssertReplies(stop, SimulatedZ21TestFrames.BcStopped);
            SimulatedZ21TestFrames.AssertReplies(info, SimulatedZ21TestFrames.LocoInfo3ForwardEmergencyStop);
            Assert.That(device.Locos, Is.EqualTo(new[]
            {
                new SimulatedZ21LocoState(3, true, 0x01), new SimulatedZ21LocoState(128, true, 0x01)
            }));
        }
    }

    [TestCase(true, TestName = "{m}(Drive during the emergency stop)")]
    [TestCase(false, TestName = "{m}(Drive while track power is off)")]
    public static void Case30_ADriveDuringStopOrPowerOff_IsReportedTheSameBeforeAndAfterPowerOn(bool emergencyStop)
    {
        var device = new SimulatedZ21Device();
        device.Apply(emergencyStop ? SimulatedZ21TestFrames.Stop : SimulatedZ21TestFrames.TrackPowerOff);

        var drive = device.Apply(SimulatedZ21TestFrames.Drive3ForwardStep10);
        var before = device.Apply(SimulatedZ21TestFrames.GetLocoInfo3);
        device.Apply(SimulatedZ21TestFrames.TrackPowerOn);
        var after = device.Apply(SimulatedZ21TestFrames.GetLocoInfo3);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(drive.Description, Does.Contain(emergencyStop ? "stored during emergency stop" : "stored while track power is off"));
            SimulatedZ21TestFrames.AssertReplies(before, SimulatedZ21TestFrames.LocoInfo3ForwardStep10);
            SimulatedZ21TestFrames.AssertReplies(after, SimulatedZ21TestFrames.LocoInfo3ForwardStep10);
        }
    }

    [Test]
    public static void Case31And32_StopAndPowerOff_SetTheirOwnBits_InEitherOrder_PowerOnClearsBoth()
    {
        var stopFirst = new SimulatedZ21Device();
        stopFirst.Apply(SimulatedZ21TestFrames.Stop);
        stopFirst.Apply(SimulatedZ21TestFrames.TrackPowerOff);
        var offFirst = new SimulatedZ21Device();
        offFirst.Apply(SimulatedZ21TestFrames.TrackPowerOff);
        offFirst.Apply(SimulatedZ21TestFrames.Stop);

        var stopFirstStatus = stopFirst.Apply(SimulatedZ21TestFrames.GetStatus);
        var offFirstStatus = offFirst.Apply(SimulatedZ21TestFrames.GetStatus);
        stopFirst.Apply(SimulatedZ21TestFrames.TrackPowerOn);

        using (Assert.EnterMultipleScope())
        {
            SimulatedZ21TestFrames.AssertReplies(stopFirstStatus, SimulatedZ21TestFrames.StatusChanged(0x03));
            SimulatedZ21TestFrames.AssertReplies(offFirstStatus, SimulatedZ21TestFrames.StatusChanged(0x03));
            SimulatedZ21TestFrames.AssertReplies(stopFirst.Apply(SimulatedZ21TestFrames.GetStatus), SimulatedZ21TestFrames.StatusChanged(0x00));
        }
    }

    [Test]
    public static void Case33_APerLocoEmergencyStop_StopsOnlyThatLoco()
    {
        var device = new SimulatedZ21Device();
        device.Apply(SimulatedZ21TestFrames.Drive128ForwardStep1);

        device.Apply([0x0A, 0x00, 0x40, 0x00, 0xE4, 0x13, 0x00, 0x03, 0x81, 0x75]);

        using (Assert.EnterMultipleScope())
        {
            SimulatedZ21TestFrames.AssertReplies(device.Apply(SimulatedZ21TestFrames.GetStatus), SimulatedZ21TestFrames.StatusChanged(0x00));
            Assert.That(device.Locos, Is.EqualTo(new[]
            {
                new SimulatedZ21LocoState(3, true, 0x01), new SimulatedZ21LocoState(128, true, 0x02)
            }));
        }
    }

    [Test]
    public static void Case34_RepeatedCommands_AnswerTheRequesterEachTime_ButBroadcastTheStateChangeOnce()
    {
        var device = new SimulatedZ21Device();
        device.Apply(SimulatedZ21TestFrames.SetFlags(0x0000_0101));
        device.Apply(SimulatedZ21TestFrames.Drive3ForwardStep10);

        var firstStop = device.Apply(SimulatedZ21TestFrames.Stop);
        var secondStop = device.Apply(SimulatedZ21TestFrames.Stop);
        var firstOff = device.Apply(SimulatedZ21TestFrames.TrackPowerOff);
        var secondOff = device.Apply(SimulatedZ21TestFrames.TrackPowerOff);
        var firstOn = device.Apply(SimulatedZ21TestFrames.TrackPowerOn);
        var secondOn = device.Apply(SimulatedZ21TestFrames.TrackPowerOn);

        using (Assert.EnterMultipleScope())
        {
            SimulatedZ21TestFrames.AssertReplies(firstStop, SimulatedZ21TestFrames.BcStopped, SystemState(0x01));
            SimulatedZ21TestFrames.AssertReplies(secondStop, SimulatedZ21TestFrames.BcStopped);
            SimulatedZ21TestFrames.AssertReplies(firstOff, SimulatedZ21TestFrames.BcTrackPowerOff, SystemState(0x03));
            SimulatedZ21TestFrames.AssertReplies(secondOff, SimulatedZ21TestFrames.BcTrackPowerOff);
            SimulatedZ21TestFrames.AssertReplies(firstOn, SimulatedZ21TestFrames.BcTrackPowerOn, SystemState(0x00));
            SimulatedZ21TestFrames.AssertReplies(secondOn, SimulatedZ21TestFrames.BcTrackPowerOn);
        }
    }

    [Test]
    public static void Case34_ARepeatedStop_AfterADriveDuringTheStop_StopsThatLocoAgain_WithoutABroadcast()
    {
        var device = new SimulatedZ21Device();
        device.Apply(SimulatedZ21TestFrames.SetFlags(0x0000_0101));
        device.Apply(SimulatedZ21TestFrames.Stop);
        device.Apply(SimulatedZ21TestFrames.Drive3ForwardStep10);

        var repeated = device.Apply(SimulatedZ21TestFrames.Stop);

        using (Assert.EnterMultipleScope())
        {
            SimulatedZ21TestFrames.AssertReplies(repeated, SimulatedZ21TestFrames.BcStopped);
            Assert.That(device.Locos, Is.EqualTo(new[] { new SimulatedZ21LocoState(3, true, 0x01) }));
            Assert.That(repeated.Description, Does.Contain("(unchanged)").And.Contain("1 loco set to emergency stop"),
                "The log shows the rewrite even when the central state did not change.");
        }
    }

    // ---------------------------------------------------------------- Review round 1 regressions

    [Test]
    public static async Task Review1_StaleRepliesFillingTheQueueBeforeALogoff_DoNotCostTheNextReplyItsSlot()
    {
        var session = await Session.StartAsync(0x0000_0001, blockFirstDelivery: true, replyCapacity: 2).ConfigureAwait(false);
        await using var sessionLifetime = session.ConfigureAwait(false);
        await session.SendAsync(SimulatedZ21TestFrames.GetStatus).ConfigureAwait(false);
        session.WaitUntilBlocked();
        await session.SendAsync(SimulatedZ21TestFrames.GetStatus).ConfigureAwait(false);
        await session.SendAsync(SimulatedZ21TestFrames.GetStatus).ConfigureAwait(false);
        await session.SendAsync(SimulatedZ21TestFrames.Logoff).ConfigureAwait(false);

        await session.SendAsync(SimulatedZ21TestFrames.GetLocoInfo3).ConfigureAwait(false);
        session.Release();
        await session.WaitForLocoInfosAsync(1).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.Transport.DroppedReplyCount, Is.Zero, "The stale replies freed their slots at the logoff.");
            Assert.That(session.LocoInfos, Is.EqualTo(new[] { SimulatedZ21TestFrames.LocoInfo3ForwardStop }));
            Assert.That(session.Received.Count(frame => frame[4] == 0x62), Is.EqualTo(1), "Only the in-flight status reply arrived.");
        }
    }

    [Test]
    public static async Task Review1_AThrowingClock_FaultsTheSendTask_InsteadOfThrowing_AndCapturesNothing()
    {
        using var transport = new SimulatedZ21Transport(
            NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), new ThrowingTimeProvider());
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);

        Task? send = null;
        Assert.DoesNotThrow(() => send = transport.SendAsync(SimulatedZ21TestFrames.Drive3ForwardStep10));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(send!.IsFaulted, Is.True);
            Assert.That(send.Exception?.InnerException, Is.TypeOf<InvalidOperationException>());
            Assert.That(transport.GetWireFrames(), Is.Empty);
            Assert.That(transport.GetLog(), Is.Empty);
            Assert.That(transport.GetLocos(), Is.Empty, "A send that failed before capture applies nothing.");
        }
    }

    [Test]
    public static async Task Review3_AClockThatStopsTheTransport_FailsTheSend_AndCapturesNothing()
    {
        Action? onRead = null;
        using var transport = new SimulatedZ21Transport(
            NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), new CallbackTimeProvider(() => onRead?.Invoke()));
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
        var stop = Task.CompletedTask;
        onRead = () => stop = transport.StopAsync();

        var send = transport.SendAsync(SimulatedZ21TestFrames.Drive3ForwardStep10);
        await stop.WaitAsync(Timeout).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(send.Exception?.InnerException, Is.TypeOf<UdpNotConnectedException>());
            Assert.That(transport.GetWireFrames(), Is.Empty);
            Assert.That(transport.GetLocos(), Is.Empty, "A drive of the closed session does not reach the kept loco state.");
        }
    }

    [TestCase(new byte[] { 0x0A, 0x00, 0x40, 0x00, 0xE4, 0x10, 0x00, 0x00, 0x80, 0x74 }, "address 0", TestName = "{m}(14 steps, address 0)")]
    [TestCase(new byte[] { 0x0A, 0x00, 0x40, 0x00, 0xE4, 0x12, 0x40, 0x03, 0x80, 0x35 }, "partial 0xC0 marker", TestName = "{m}(28 steps, partial marker)")]
    [TestCase(new byte[] { 0x0A, 0x00, 0x40, 0x00, 0xE4, 0x12, 0x27, 0x10, 0x80, 0x41 }, "above 9999", TestName = "{m}(28 steps, address above 9999)")]
    [TestCase(new byte[] { 0x0A, 0x00, 0x40, 0x00, 0xE4, 0xF8, 0x00, 0x00, 0x01, 0x1D }, "address 0", TestName = "{m}(Function, address 0)")]
    public static void Review1_AnInvalidAddress_IsRejected_BeforeTheSpeedModeOrFunctionIsJudged(byte[] frame, string reason)
    {
        var device = new SimulatedZ21Device();

        var result = device.Apply(frame);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Rejected));
            Assert.That(result.Description, Does.Contain(reason));
            Assert.That(device.Locos, Is.Empty);
        }
    }

    [Test]
    public static async Task Review2_ALoggerThatSendsALogoffForADroppedReply_DoesNotLetTheRestOfThatBatchOutliveTheLogoff()
    {
        Action? onLog = null;
        using var blocked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var received = new ConcurrentQueue<byte[]>();
        using var transport = new SimulatedZ21Transport(
            new CallbackLogger(() => Interlocked.Exchange(ref onLog, null)?.Invoke()), new SimulatedZ21Device(), TimeProvider.System, replyCapacity: 1);
        transport.Received += (_, args) =>
        {
            received.Enqueue(args.Buffer);
            blocked.Set();
            release.Wait(Timeout);
        };
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
        await transport.SendAsync(SimulatedZ21TestFrames.SetFlags(0x0000_0100)).ConfigureAwait(false);
        await transport.SendAsync(SimulatedZ21TestFrames.GetStatus).ConfigureAwait(false);
        Assert.That(blocked.Wait(Timeout), Is.True);
        await transport.SendAsync(SimulatedZ21TestFrames.GetStatus).ConfigureAwait(false);
        Task? logoff = null;
        onLog = () => logoff = transport.SendAsync(SimulatedZ21TestFrames.Logoff);

        // Two replies (BC_TRACK_POWER_OFF and SYSTEMSTATE) meet a full queue; the first drop triggers the logoff.
        await transport.SendAsync(SimulatedZ21TestFrames.TrackPowerOff).ConfigureAwait(false);
        await transport.SendAsync(SimulatedZ21TestFrames.GetLocoInfo3).ConfigureAwait(false);
        release.Set();
        Assert.That(SpinWait.SpinUntil(() => received.Any(frame => frame[4] == 0xEF) || received.Count > 1, Timeout), Is.True);
        await transport.StopAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(logoff?.IsCompletedSuccessfully, Is.True);
            Assert.That(received.Skip(1), Is.EqualTo(new[] { SimulatedZ21TestFrames.LocoInfo3ForwardStop }),
                "After the in-flight reply only the reply to the GET after the logoff arrives.");
            Assert.That(transport.DroppedReplyCount, Is.EqualTo(2), "Both replies of the batch were dropped.");
        }
    }

    [TestCase(new byte[] { 0x06, 0x00, 0x40, 0x00, 0x21, 0x21 }, "needs 7 bytes", TestName = "{m}(Truncated 0x21 frame)")]
    [TestCase(new byte[] { 0x08, 0x00, 0x40, 0x00, 0x21, 0x81, 0x00, 0xA0 }, "needs 7 bytes", TestName = "{m}(Long 0x21 frame)")]
    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x00, 0x80, 0x80, 0x00 }, "LAN_X_SET_STOP needs 6 bytes", TestName = "{m}(Long 0x80 frame)")]
    [TestCase(new byte[] { 0x0A, 0x00, 0x40, 0x00, 0x53, 0x00, 0xC8, 0x89, 0x00, 0x12 }, "needs 9 bytes", TestName = "{m}(Long 0x53 frame)")]
    [TestCase(new byte[] { 0x09, 0x00, 0x40, 0x00, 0x43, 0x00, 0xC8, 0x00, 0x8B }, "needs 8 bytes", TestName = "{m}(Long 0x43 frame)")]
    public static void Case35_KnownXHeadersWithTheWrongLength_AreRejected_NotUnhandled(byte[] frame, string reason)
    {
        var device = new SimulatedZ21Device();

        var result = device.Apply(frame);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Rejected));
            Assert.That(result.Description, Does.Contain(reason));
            SimulatedZ21TestFrames.AssertReplies(result);
            Assert.That(device.State, Is.EqualTo(new SimulatedZ21State(true, false, 0)));
        }
    }

    [TestCase(new byte[] { 0x0A, 0x00, 0x40, 0x00, 0xE4, 0xF8, 0x00, 0x03, 0x40, 0x5F }, TestName = "{m}(LAN_X_SET_LOCO_FUNCTION)")]
    [TestCase(new byte[] { 0x09, 0x00, 0x40, 0x00, 0x53, 0x00, 0xC8, 0x89, 0x12 }, TestName = "{m}(LAN_X_SET_TURNOUT)")]
    [TestCase(new byte[] { 0x08, 0x00, 0x40, 0x00, 0x43, 0x00, 0xC8, 0x8B }, TestName = "{m}(LAN_X_GET_TURNOUT_INFO)")]
    [TestCase(new byte[] { 0x0A, 0x00, 0x40, 0x00, 0x54, 0x00, 0x05, 0x03, 0x00, 0x52 }, TestName = "{m}(LAN_X_SET_EXT_ACCESSORY)")]
    public static void Case36_FunctionAndAccessoryFrames_AreNotModelledYet_WithoutReplyOrState(byte[] frame)
    {
        var device = new SimulatedZ21Device();
        device.Apply(SimulatedZ21TestFrames.SetFlags(0xFFFF_FFFF));

        var result = device.Apply(frame);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.NotModelled));
            Assert.That(result.Description, Does.Contain("not modelled yet"));
            SimulatedZ21TestFrames.AssertReplies(result);
            Assert.That(device.Locos, Is.Empty);
            Assert.That(device.SubscribedLocos, Is.Empty);
        }
    }

    // ---------------------------------------------------------------- Subscription flags

    [TestCase(0x0000_0000u, TestName = "{m}(Flags 0)")]
    [TestCase(0x0000_0001u, TestName = "{m}(Flags 0x01)")]
    public static void Case37And38_TheRequester_GetsExactlyOneReplyPerStopOrPowerCommand(uint flags)
    {
        var device = new SimulatedZ21Device();
        device.Apply(SimulatedZ21TestFrames.SetFlags(flags));

        using (Assert.EnterMultipleScope())
        {
            SimulatedZ21TestFrames.AssertReplies(device.Apply(SimulatedZ21TestFrames.Stop), SimulatedZ21TestFrames.BcStopped);
            SimulatedZ21TestFrames.AssertReplies(device.Apply(SimulatedZ21TestFrames.TrackPowerOff), SimulatedZ21TestFrames.BcTrackPowerOff);
            SimulatedZ21TestFrames.AssertReplies(device.Apply(SimulatedZ21TestFrames.TrackPowerOn), SimulatedZ21TestFrames.BcTrackPowerOn);
            SimulatedZ21TestFrames.AssertReplies(device.Apply(SimulatedZ21TestFrames.GetLocoInfo3), SimulatedZ21TestFrames.LocoInfo3ForwardStop);
        }
    }

    [Test]
    public static void Case37_WithFlags0_ASubscribedLocosDrive_SendsNoLocoInfo()
    {
        var device = new SimulatedZ21Device();
        device.Apply(SimulatedZ21TestFrames.GetLocoInfo3);

        SimulatedZ21TestFrames.AssertReplies(device.Apply(SimulatedZ21TestFrames.Drive3ForwardStep10));
    }

    [Test]
    public static void Case39_WithFlag01_AnUnsubscribedLocosDrive_SendsNoLocoInfo()
    {
        var device = new SimulatedZ21Device();
        device.Apply(SimulatedZ21TestFrames.SetFlags(0x0000_0001));

        SimulatedZ21TestFrames.AssertReplies(device.Apply(SimulatedZ21TestFrames.Drive3ForwardStep10));
    }

    [Test]
    public static void Case40_WithFlag01_ASubscribedLoco_GetsOneLocoInfoPerChange_AndNoneForAnIdenticalRepeat()
    {
        var device = new SimulatedZ21Device();
        device.Apply(SimulatedZ21TestFrames.SetFlags(0x0000_0001));
        device.Apply(SimulatedZ21TestFrames.GetLocoInfo3);

        var first = device.Apply(SimulatedZ21TestFrames.Drive3ForwardStep10);
        var repeat = device.Apply(SimulatedZ21TestFrames.Drive3ForwardStep10);

        using (Assert.EnterMultipleScope())
        {
            SimulatedZ21TestFrames.AssertReplies(first, SimulatedZ21TestFrames.LocoInfo3ForwardStep10);
            SimulatedZ21TestFrames.AssertReplies(repeat);
            Assert.That(repeat.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Accepted));
            Assert.That(repeat.Description, Does.Contain("unchanged"));
        }
    }

    [Test]
    public static void Case41_TheAllLocoInfoFlag_ReportsEveryChangedLoco_WithoutASubscription()
    {
        var device = new SimulatedZ21Device();
        device.Apply(SimulatedZ21TestFrames.SetFlags(0x0001_0000));

        using (Assert.EnterMultipleScope())
        {
            SimulatedZ21TestFrames.AssertReplies(device.Apply(SimulatedZ21TestFrames.Drive3ForwardStep10), SimulatedZ21TestFrames.LocoInfo3ForwardStep10);
            SimulatedZ21TestFrames.AssertReplies(device.Apply(SimulatedZ21TestFrames.Drive128ForwardStep1), SimulatedZ21TestFrames.LocoInfo128ForwardStep1);
        }
    }

    [Test]
    public static void Case42_AllFlagsAndASubscription_StillSendExactlyOneCopy()
    {
        var device = new SimulatedZ21Device();
        device.Apply(SimulatedZ21TestFrames.SetFlags(0xFFFF_FFFF));
        device.Apply(SimulatedZ21TestFrames.GetLocoInfo3);

        SimulatedZ21TestFrames.AssertReplies(device.Apply(SimulatedZ21TestFrames.Drive3ForwardStep10), SimulatedZ21TestFrames.LocoInfo3ForwardStep10);
    }

    [Test]
    public static async Task Case43_TheAppsBasicFlags_GetLocoInfoThenDrive_RaiseOnLocoInfoChangedThroughTheRealZ21()
    {
        using var transport = new SimulatedZ21Transport(
            NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System);
        var z21 = TestRuntimes.CreateZ21(transport, new EventBus(NullLogger<EventBus>.Instance));
        var drivenInfo = new TaskCompletionSource<(int Address, int Speed, bool Forward)>(TaskCreationOptions.RunContinuationsAsynchronously);
        z21.OnLocoInfoChanged += info =>
        {
            if (info.Speed == 10)
            {
                drivenInfo.TrySetResult((info.Address, info.Speed, info.IsForward));
            }
        };
        try
        {
            await z21.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
            await z21.GetLocoInfoAsync(3).ConfigureAwait(false);
            await z21.SetLocoDriveAsync(3, 10, forward: true).ConfigureAwait(false);

            var info = await drivenInfo.Task.WaitAsync(Timeout).ConfigureAwait(false);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(transport.GetState().BroadcastFlags, Is.EqualTo(0x0000_0103u));
                Assert.That(info, Is.EqualTo((3, 10, true)));
            }
        }
        finally
        {
            await z21.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Test]
    public static async Task Case44_ASecondConnectInheritsNothing_AndTwoSimulatorsNeverCrossTalk()
    {
        var first = await Session.StartAsync(0x0000_0001).ConfigureAwait(false);
        await using var firstLifetime = first.ConfigureAwait(false);
        var second = await Session.StartAsync(0x0001_0000).ConfigureAwait(false);
        await using var secondLifetime = second.ConfigureAwait(false);
        await first.SendAsync(SimulatedZ21TestFrames.GetLocoInfo3).ConfigureAwait(false);
        await first.SendAsync(SimulatedZ21TestFrames.Drive3ForwardStep10).ConfigureAwait(false);

        await first.Transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(first.Transport.GetState().BroadcastFlags, Is.Zero);
            Assert.That(first.Transport.GetSubscribedLocos(), Is.Empty);
            Assert.That(second.Transport.GetLocos(), Is.Empty);
            Assert.That(second.Transport.GetWireFrames(), Has.Count.EqualTo(1));
        }
    }

    /// <summary>Address 128, reverse, raw speed V: E4 ^ 13 ^ C0 ^ 80 ^ V = 0x0B ^ ... computed per frame.</summary>
    private static byte[] Drive128(byte rawSpeed) =>
        [0x0A, 0x00, 0x40, 0x00, 0xE4, 0x13, 0xC0, 0x80, rawSpeed, (byte)(0xE4 ^ 0x13 ^ 0xC0 ^ 0x80 ^ rawSpeed)];

    /// <summary>LAN_SYSTEMSTATE_DATACHANGED of the simulated Z21 with the given central state (byte 16).</summary>
    private static byte[] SystemState(byte centralState) =>
        [0x14, 0x00, 0x84, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x1E, 0x00, 0x50, 0x46, 0x5C, 0x44, centralState, 0x00, 0x00, 0x79];

    private static Project SimulatedProject(string name) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        Z21 = new Z21Endpoint { IpAddress = SimulatedZ21Address.SimulatorAddress.ToString() }
    };

    /// <summary>A clock that runs an action on every read.</summary>
    private sealed class CallbackTimeProvider(Action onRead) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            onRead();
            return DateTimeOffset.UnixEpoch;
        }
    }

    /// <summary>A clock whose every read fails, standing in for a faulty injected <see cref="TimeProvider"/>.</summary>
    private sealed class ThrowingTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => throw new InvalidOperationException("The clock failed.");
    }

    /// <summary>A logger that runs a callback synchronously for every entry.</summary>
    private sealed class CallbackLogger(Action onLog) : ILogger<SimulatedZ21Transport>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => onLog();
    }

    /// <summary>A connected simulated transport that records every delivered reply.</summary>
    private sealed class Session : IAsyncDisposable
    {
        private readonly ConcurrentQueue<byte[]> _received = new();
        private readonly ManualResetEventSlim _blocked = new();
        private readonly ManualResetEventSlim _release = new();
        private readonly bool _blockFirstDelivery;
        private int _deliveries;

        private Session(bool blockFirstDelivery, int replyCapacity)
        {
            _blockFirstDelivery = blockFirstDelivery;
            Transport = new SimulatedZ21Transport(
                NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System, replyCapacity);
            Transport.Received += OnReceived;
        }

        public SimulatedZ21Transport Transport { get; }

        public byte[][] Received => _received.ToArray();

        public byte[][] LocoInfos => _received.Where(frame => frame.Length > 4 && frame[4] == 0xEF).ToArray();

        public static async Task<Session> StartAsync(
            uint flags, bool blockFirstDelivery = false, int replyCapacity = SimulatedZ21Transport.DefaultReplyCapacity)
        {
            var session = new Session(blockFirstDelivery, replyCapacity);
            await session.Transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
            await session.SendAsync(SimulatedZ21TestFrames.SetFlags(flags)).ConfigureAwait(false);
            return session;
        }

        public Task SendAsync(byte[] frame) => Transport.SendAsync(frame);

        public void WaitUntilBlocked() => Assert.That(_blocked.Wait(Timeout), Is.True, "The first delivery started.");

        public void Release() => _release.Set();

        public Task WaitForLocoInfosAsync(int count) => WaitUntilAsync(() => LocoInfos.Length >= count);

        public Task WaitForAsync(Func<byte[], bool> predicate) => WaitUntilAsync(() => _received.Any(predicate));

        public ValueTask DisposeAsync()
        {
            _release.Set();
            Transport.Dispose();
            _blocked.Dispose();
            _release.Dispose();
            return ValueTask.CompletedTask;
        }

        private static async Task WaitUntilAsync(Func<bool> condition)
        {
            var deadline = DateTime.UtcNow + Timeout;
            while (!condition())
            {
                Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "Timed out waiting for the simulated Z21.");
                await Task.Delay(5).ConfigureAwait(false);
            }
        }

        private void OnReceived(object? sender, UdpReceivedEventArgs args)
        {
            if (_blockFirstDelivery && Interlocked.Increment(ref _deliveries) == 1)
            {
                _blocked.Set();
                _release.Wait(Timeout);
            }

            _received.Enqueue(args.Buffer);
        }
    }
}
