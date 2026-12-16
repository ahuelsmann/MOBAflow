// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Backend;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Network;
using Moba.Backend.Simulation;

using Moq;

using System.Collections.Concurrent;
using System.Net;

/// <summary>
/// R-Bus feedback of the simulated Z21 on literal Z21 LAN protocol bytes (#476 S4a). <c>LAN_RMBUS_DATACHANGED</c> is
/// <c>0F 00 80 00 group</c> plus 10 status bytes, <c>LAN_RMBUS_GETDATA</c> is <c>05 00 81 00 group</c> (specification
/// 1.13, sections 7.1 and 7.2).
/// </summary>
[TestFixture]
internal static partial class SimulatedZ21FeedbackTests
{
    private const string Subscribe = "08 00 50 00 02 00 00 00";
    private const string SubscribeCombined = "08 00 50 00 03 01 00 00";
    private const string PollGroup0 = "05 00 81 00 00";
    private const string PollGroup1 = "05 00 81 00 01";
    private const string GetSerialNumber = "04 00 10 00";
    private const string Logoff = "04 00 30 00";
    private const string EmptyGroup0 = "0F 00 80 00 00 00 00 00 00 00 00 00 00 00 00";
    private const string EmptyGroup1 = "0F 00 80 00 01 00 00 00 00 00 00 00 00 00 00";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly int[] Ports1And80 = [1, 80];
    private static readonly int[] Port1 = [1];
    private static readonly int[] Port2 = [2];
    private static readonly int[] Port5 = [5];

    // ---------------------------------------------------------------- reports on the wire

    [TestCase(1, "0F 00 80 00 00 01 00 00 00 00 00 00 00 00 00")]
    [TestCase(8, "0F 00 80 00 00 80 00 00 00 00 00 00 00 00 00")]
    [TestCase(9, "0F 00 80 00 00 00 01 00 00 00 00 00 00 00 00")]
    [TestCase(80, "0F 00 80 00 00 00 00 00 00 00 00 00 00 00 80")]
    [TestCase(81, "0F 00 80 00 01 01 00 00 00 00 00 00 00 00 00")]
    [TestCase(160, "0F 00 80 00 01 00 00 00 00 00 00 00 00 00 80")]
    public static async Task AnOccupiedAndFreedInput_IsReportedWithTheLiteralFrames(int inPort, string occupied)
    {
        using var rig = await Rig.StartAsync(Subscribe).ConfigureAwait(false);

        var set = rig.Transport.SetFeedback(inPort, occupied: true);
        var cleared = rig.Transport.SetFeedback(inPort, occupied: false);
        await rig.FlushAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(set, Is.EqualTo(SimulatedZ21FeedbackOutcome.Reported));
            Assert.That(cleared, Is.EqualTo(SimulatedZ21FeedbackOutcome.Reported));
            rig.AssertReported(
                occupied,
                inPort <= 80 ? EmptyGroup0 : EmptyGroup1);
            Assert.That(rig.Transport.GetOccupiedInPorts(), Is.Empty);
        }
    }

    [Test]
    public static async Task InputsOfOneGroup_StayIndependent_AndEachQueuedReportKeepsItsOwnState()
    {
        using var rig = await Rig.StartAsync(SubscribeCombined).ConfigureAwait(false);

        rig.Transport.SetFeedback(1, occupied: true);
        rig.Transport.SetFeedback(80, occupied: true);
        rig.Transport.SetFeedback(2, occupied: true);
        rig.Transport.SetFeedback(2, occupied: false);
        rig.Transport.SetFeedback(81, occupied: true);
        rig.Transport.SetFeedback(81, occupied: false);
        await rig.FlushAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            rig.AssertReported(
                "0F 00 80 00 00 01 00 00 00 00 00 00 00 00 00",
                "0F 00 80 00 00 01 00 00 00 00 00 00 00 00 80",
                "0F 00 80 00 00 03 00 00 00 00 00 00 00 00 80",
                "0F 00 80 00 00 01 00 00 00 00 00 00 00 00 80",
                "0F 00 80 00 01 01 00 00 00 00 00 00 00 00 00",
                EmptyGroup1);
            Assert.That(rig.Transport.GetOccupiedInPorts(), Is.EqualTo(Ports1And80));
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public static async Task ARepeatedState_SendsNothing(bool occupied)
    {
        using var rig = await Rig.StartAsync(Subscribe).ConfigureAwait(false);
        rig.Transport.SetFeedback(5, occupied: true);
        if (!occupied)
        {
            rig.Transport.SetFeedback(5, occupied: false);
        }

        await rig.FlushAsync().ConfigureAwait(false);
        var before = rig.Feedback.Length;

        var outcome = rig.Transport.SetFeedback(5, occupied);
        await rig.FlushAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(outcome, Is.EqualTo(SimulatedZ21FeedbackOutcome.Unchanged));
            Assert.That(rig.Feedback, Has.Length.EqualTo(before));
        }
    }

    [TestCase(int.MinValue)]
    [TestCase(-1)]
    [TestCase(0)]
    [TestCase(161)]
    [TestCase(int.MaxValue)]
    public static async Task AnInPortOutsideTheRBus_IsRefused_AndStoresNothing(int inPort)
    {
        using var rig = await Rig.StartAsync(Subscribe).ConfigureAwait(false);

        Assert.Throws<ArgumentOutOfRangeException>(() => rig.Transport.SetFeedback(inPort, occupied: true));
        await rig.FlushAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rig.Feedback, Is.Empty);
            Assert.That(rig.Transport.GetOccupiedInPorts(), Is.Empty);
        }
    }

    [Test]
    public static async Task AnInjection_IsNotAFrameOfTheApp_SoItIsNeitherCapturedNorLogged()
    {
        using var rig = await Rig.StartAsync(Subscribe).ConfigureAwait(false);
        var frames = rig.Transport.GetWireFrames().Count;

        rig.Transport.SetFeedback(1, occupied: true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rig.Transport.GetWireFrames(), Has.Count.EqualTo(frames));
            Assert.That(rig.Transport.GetLog(), Has.Count.EqualTo(frames));
        }
    }

    // ---------------------------------------------------------------- LAN_RMBUS_GETDATA

    [Test]
    public static async Task APoll_ReportsTheStoredGroup_WithoutASubscription()
    {
        using var rig = await Rig.StartAsync("08 00 50 00 00 00 00 00").ConfigureAwait(false);

        var outcome = rig.Transport.SetFeedback(73, occupied: true);
        rig.Transport.SetFeedback(97, occupied: true);
        await rig.SendAsync(PollGroup0).ConfigureAwait(false);
        await rig.SendAsync(PollGroup1).ConfigureAwait(false);
        await rig.FlushAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(outcome, Is.EqualTo(SimulatedZ21FeedbackOutcome.NotSubscribed));
            rig.AssertReported(
                "0F 00 80 00 00 00 00 00 00 00 00 00 00 00 01",
                "0F 00 80 00 01 00 00 01 00 00 00 00 00 00 00"); // Only the polls were answered.
        }
    }

    [TestCase("04 00 81 00", TestName = "{m}(Without a group)")]
    [TestCase("06 00 81 00 00 00", TestName = "{m}(One byte too many)")]
    [TestCase("05 00 81 00 02", TestName = "{m}(Group 2 does not exist)")]
    [TestCase("05 00 81 00 FF", TestName = "{m}(Group 255 does not exist)")]
    public static void AMalformedPoll_IsRejected_WithoutAReplyOrAStateChange(string request)
    {
        var device = new SimulatedZ21Device();
        device.SetFeedback(5, occupied: true);

        var result = device.Apply(FrameTestData.Hex(request));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Rejected), result.Description);
            Assert.That(result.Replies, Is.Empty);
            Assert.That(device.OccupiedInPorts, Is.EqualTo(Port5));
        }
    }

    // ---------------------------------------------------------------- sessions and lifecycle

    [Test]
    public static async Task WithoutAConnection_TheStateIsKept_AndALaterPollReportsIt()
    {
        using var rig = new Rig();
        var offline = rig.Transport.SetFeedback(1, occupied: true);

        await rig.ConnectAsync(Subscribe).ConfigureAwait(false);
        await rig.SendAsync(PollGroup0).ConfigureAwait(false);
        await rig.FlushAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(offline, Is.EqualTo(SimulatedZ21FeedbackOutcome.NotConnected));
            rig.AssertReported(
                "0F 00 80 00 00 01 00 00 00 00 00 00 00 00 00");
        }
    }

    [Test]
    public static async Task AReconnect_KeepsTheInputs_ButNotTheSubscription()
    {
        using var rig = await Rig.StartAsync(Subscribe).ConfigureAwait(false);
        rig.Transport.SetFeedback(1, occupied: true);
        await rig.Transport.StopAsync().ConfigureAwait(false);
        var stopped = rig.Transport.SetFeedback(80, occupied: true);
        await rig.Transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);

        var beforeSubscribing = rig.Transport.SetFeedback(5, occupied: true);
        rig.Transport.SetFeedback(5, occupied: false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(stopped, Is.EqualTo(SimulatedZ21FeedbackOutcome.NotConnected));
            Assert.That(beforeSubscribing, Is.EqualTo(SimulatedZ21FeedbackOutcome.NotSubscribed));
            Assert.That(rig.Transport.GetOccupiedInPorts(), Is.EqualTo(Ports1And80));
        }
    }

    [Test]
    public static async Task Logoff_DiscardsQueuedFeedback_AndEndsTheSubscription()
    {
        using var rig = await Rig.StartAsync(Subscribe).ConfigureAwait(false);
        using var hold = rig.HoldNextDelivery();
        rig.Transport.SetFeedback(1, occupied: true);
        Assert.That(hold.Entered.Wait(Timeout), Is.True);
        rig.Transport.SetFeedback(2, occupied: true);

        await rig.SendAsync(Logoff).ConfigureAwait(false);
        var afterLogoff = rig.Transport.SetFeedback(1, occupied: false);
        hold.Release.Set();
        await rig.FlushAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            rig.AssertReported(
                "0F 00 80 00 00 01 00 00 00 00 00 00 00 00 00"); // Only the in-flight report arrived.
            Assert.That(afterLogoff, Is.EqualTo(SimulatedZ21FeedbackOutcome.NotSubscribed));
            Assert.That(rig.Transport.GetOccupiedInPorts(), Is.EqualTo(Port2));
        }
    }

    [Test]
    public static async Task SubscribingAgainAfterALogoff_DeliversFeedbackInTheSameSession()
    {
        using var rig = await Rig.StartAsync(Subscribe).ConfigureAwait(false);
        await rig.SendAsync(Logoff).ConfigureAwait(false);
        await rig.SendAsync(Subscribe).ConfigureAwait(false);

        var outcome = rig.Transport.SetFeedback(1, occupied: true);
        await rig.FlushAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(outcome, Is.EqualTo(SimulatedZ21FeedbackOutcome.Reported));
            rig.AssertReported("0F 00 80 00 00 01 00 00 00 00 00 00 00 00 00");
        }
    }

    [Test]
    public static async Task AFullReplyQueue_DropsAndCountsTheReport_AndAPollRecoversTheLatestState()
    {
        using var rig = await Rig.StartAsync(Subscribe, replyCapacity: 1).ConfigureAwait(false);
        using var hold = rig.HoldNextDelivery();
        rig.Transport.SetFeedback(1, occupied: true);
        Assert.That(hold.Entered.Wait(Timeout), Is.True);

        var queued = rig.Transport.SetFeedback(2, occupied: true);
        var dropped = rig.Transport.SetFeedback(3, occupied: true);
        hold.Release.Set();
        await Rig.WaitUntilAsync(() => rig.Feedback.Length == 2).ConfigureAwait(false);
        await rig.SendAsync(PollGroup0).ConfigureAwait(false);
        await Rig.WaitUntilAsync(() => rig.Feedback.Length == 3).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(queued, Is.EqualTo(SimulatedZ21FeedbackOutcome.Reported));
            Assert.That(dropped, Is.EqualTo(SimulatedZ21FeedbackOutcome.Dropped));
            Assert.That(rig.Transport.DroppedReplyCount, Is.EqualTo(1));
            rig.AssertReported(
                "0F 00 80 00 00 01 00 00 00 00 00 00 00 00 00",
                "0F 00 80 00 00 03 00 00 00 00 00 00 00 00 00",
                "0F 00 80 00 00 07 00 00 00 00 00 00 00 00 00");
        }
    }

    [Test]
    public static async Task AnInjectionFromAReceiveCallback_NeverWaits_AndIsDeliveredAfterwards()
    {
        using var rig = await Rig.StartAsync(Subscribe).ConfigureAwait(false);
        var outcomes = new ConcurrentQueue<SimulatedZ21FeedbackOutcome>();
        rig.Transport.Received += (_, e) =>
        {
            if (e.Buffer[2] == 0x80 && e.Buffer[6] == 0)
            {
                outcomes.Enqueue(rig.Transport.SetFeedback(9, occupied: true));
            }
        };

        rig.Transport.SetFeedback(1, occupied: true);
        await Rig.WaitUntilAsync(() => rig.Feedback.Length == 2).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(outcomes, Is.EqualTo(new[] { SimulatedZ21FeedbackOutcome.Reported }));
            rig.AssertReported(
                "0F 00 80 00 00 01 00 00 00 00 00 00 00 00 00",
                "0F 00 80 00 00 01 01 00 00 00 00 00 00 00 00");
        }
    }

    [Test]
    public static async Task ACallbackWhoseSessionEnded_CannotInject()
    {
        using var rig = await Rig.StartAsync(Subscribe).ConfigureAwait(false);
        var failure = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Transport.Received += (_, _) =>
        {
            // Inside a delivery a stop only closes the session and completes at once.
            _ = rig.Transport.StopAsync();
            try
            {
                rig.Transport.SetFeedback(2, occupied: true);
                failure.TrySetResult(null);
            }
            catch (UdpNotConnectedException ex)
            {
                failure.TrySetResult(ex);
            }
        };

        rig.Transport.SetFeedback(1, occupied: true);
        var observed = await failure.Task.WaitAsync(Timeout).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(observed, Is.TypeOf<UdpNotConnectedException>());
            Assert.That(rig.Transport.GetOccupiedInPorts(), Is.EqualTo(Port1));
        }
    }

    [Test]
    public static async Task AfterDispose_AnInjectionFails_AndStoresNothing()
    {
        using var rig = await Rig.StartAsync(Subscribe).ConfigureAwait(false);
        rig.Transport.Dispose();

        Assert.Throws<ObjectDisposedException>(() => rig.Transport.SetFeedback(1, occupied: true));
        Assert.That(rig.Transport.GetOccupiedInPorts(), Is.Empty);
    }

    [TestCase(false, TestName = "{m}(Stop)")]
    [TestCase(true, TestName = "{m}(Reconnect)")]
    public static async Task AnInjectionWhileTheSessionEnds_OnlyStoresTheState_AndNeverWaits(bool reconnect)
    {
        using var rig = await Rig.StartAsync(Subscribe).ConfigureAwait(false);
        using var hold = rig.HoldNextDelivery();
        rig.Transport.SetFeedback(1, occupied: true);
        Assert.That(hold.Entered.Wait(Timeout), Is.True);
        rig.Transport.SetFeedback(2, occupied: true);

        var transition = Task.Run(() => reconnect
            ? rig.Transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress)
            : rig.Transport.StopAsync());
        await Rig.WaitUntilAsync(() => !rig.Transport.IsConnected).ConfigureAwait(false);
        var outcome = rig.Transport.SetFeedback(80, occupied: true);
        var endedBeforeTheDelivery = transition.IsCompleted;
        hold.Release.Set();
        await transition.WaitAsync(Timeout).ConfigureAwait(false);
        await rig.ConnectAsync(Subscribe).ConfigureAwait(false);
        await rig.SendAsync(PollGroup0).ConfigureAwait(false);
        await rig.FlushAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(endedBeforeTheDelivery, Is.False, "The injection ran inside the transition.");
            Assert.That(outcome, Is.EqualTo(SimulatedZ21FeedbackOutcome.NotConnected));
            rig.AssertReported(
                "0F 00 80 00 00 01 00 00 00 00 00 00 00 00 00",
                "0F 00 80 00 00 03 00 00 00 00 00 00 00 00 80"); // The in-flight report, then only the poll reply of the new session.
        }
    }

    [Test]
    public static async Task AnInjectionWhileDisposeWaits_Fails_AndEveryDisposeWaitsForTheDelivery()
    {
        using var rig = await Rig.StartAsync(Subscribe).ConfigureAwait(false);
        using var hold = rig.HoldNextDelivery();
        rig.Transport.SetFeedback(1, occupied: true);
        Assert.That(hold.Entered.Wait(Timeout), Is.True);

        var first = Task.Run(rig.Transport.Dispose);
        await Rig.WaitUntilAsync(() => !rig.Transport.IsConnected).ConfigureAwait(false);
        var second = Task.Run(rig.Transport.Dispose);
        Assert.Throws<ObjectDisposedException>(() => rig.Transport.SetFeedback(2, occupied: true));
        var returnedEarly = await Task.WhenAny(first, second, Task.Delay(200)).ConfigureAwait(false);
        var waited = !first.IsCompleted && !second.IsCompleted;
        hold.Release.Set();
        await Task.WhenAll(first, second, returnedEarly).WaitAsync(Timeout).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(waited, Is.True, "Neither Dispose returns while the delivery still runs.");
            Assert.That(rig.Transport.GetOccupiedInPorts(), Is.EqualTo(Port1));
        }
    }

    [Test]
    public static async Task APollReplyAndAnInjectedReport_KeepTheirOrder_WhileBothAreQueued()
    {
        using var rig = await Rig.StartAsync(SubscribeCombined).ConfigureAwait(false);
        using var hold = rig.HoldNextDelivery();
        rig.Transport.SetFeedback(1, occupied: true);
        Assert.That(hold.Entered.Wait(Timeout), Is.True);

        await rig.SendAsync(PollGroup1).ConfigureAwait(false);
        rig.Transport.SetFeedback(81, occupied: true);
        await rig.SendAsync(PollGroup0).ConfigureAwait(false);
        rig.Transport.SetFeedback(1, occupied: false);
        hold.Release.Set();
        await rig.FlushAsync().ConfigureAwait(false);

        rig.AssertReported(
            "0F 00 80 00 00 01 00 00 00 00 00 00 00 00 00",
            EmptyGroup1,
            "0F 00 80 00 01 01 00 00 00 00 00 00 00 00 00",
            "0F 00 80 00 00 01 00 00 00 00 00 00 00 00 00",
            EmptyGroup0);
    }

    [Test]
    public static async Task InjectionsDuringReconnects_NeverFailOrDeadlock_AndKeepEveryInput()
    {
        using var rig = await Rig.StartAsync(Subscribe).ConfigureAwait(false);

        var inject = Task.Run(() =>
        {
            for (var inPort = 1; inPort <= 160; inPort++)
            {
                rig.Transport.SetFeedback(inPort, occupied: true);
                Thread.Yield();
            }
        });
        for (var round = 0; round < 20; round++)
        {
            await rig.Transport.StopAsync().WaitAsync(Timeout).ConfigureAwait(false);
            await rig.ConnectAsync(Subscribe).WaitAsync(Timeout).ConfigureAwait(false);
        }

        await inject.WaitAsync(Timeout).ConfigureAwait(false);

        Assert.That(rig.Transport.GetOccupiedInPorts(), Is.EqualTo(Enumerable.Range(1, 160)));
    }

    [Test]
    public static async Task WhileARealZ21IsConnected_ARetainedReferenceOnlyStoresTheState_AndReachesNobody()
    {
        using var simulated = Rig.CreateTransport();
        var real = new Mock<IUdpClientWrapper>();
        real.Setup(value => value.ConnectAsync(It.IsAny<IPAddress>(), It.IsAny<int>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        real.Setup(value => value.StopAsync()).Returns(Task.CompletedTask);
        using var selector = new Z21TransportSelector(
            new Z21TransportPolicy(Z21TransportMode.SimulatorEnabled), () => real.Object, () => simulated);
        var received = 0;
        selector.Received += (_, _) => Interlocked.Increment(ref received);
        await selector.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
        await selector.SendAsync(FrameTestData.Hex(Subscribe)).ConfigureAwait(false);

        await selector.ConnectAsync(IPAddress.Parse("192.168.0.111")).ConfigureAwait(false);
        var outcome = simulated.SetFeedback(1, occupied: true);

        using (Assert.EnterMultipleScope())
        {
            real.Verify(value => value.ConnectAsync(IPAddress.Parse("192.168.0.111"), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Once);
            Assert.That(outcome, Is.EqualTo(SimulatedZ21FeedbackOutcome.NotConnected));
            Assert.That(Volatile.Read(ref received), Is.Zero);
            real.Verify(value => value.SendAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>(), It.IsAny<int>()), Times.Never);
        }
    }

    private sealed partial class Hold : IDisposable
    {
        public ManualResetEventSlim Entered { get; } = new();

        public ManualResetEventSlim Release { get; } = new();

        public void Dispose()
        {
            Release.Set();
            Entered.Dispose();
        }
    }

    private sealed partial class Rig : IDisposable
    {
        private readonly ConcurrentQueue<byte[]> _received = new();
        private Hold? _hold;

        public Rig(int replyCapacity = SimulatedZ21Transport.DefaultReplyCapacity)
        {
            Transport = CreateTransport(replyCapacity);
            Transport.Received += OnReceived;
        }

        public SimulatedZ21Transport Transport { get; }

        /// <summary>Gets the delivered R-Bus reports as hex, in order.</summary>
        public string[] Feedback =>
            [.. _received.Where(frame => frame[2] == 0x80).Select(frame => BitConverter.ToString(frame).Replace('-', ' '))];

        public static SimulatedZ21Transport CreateTransport(int replyCapacity = SimulatedZ21Transport.DefaultReplyCapacity) =>
            new(NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System, replyCapacity);

        public static async Task<Rig> StartAsync(string subscribe, int replyCapacity = SimulatedZ21Transport.DefaultReplyCapacity)
        {
            var rig = new Rig(replyCapacity);
            await rig.ConnectAsync(subscribe).ConfigureAwait(false);
            return rig;
        }

        public async Task ConnectAsync(string subscribe)
        {
            await Transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
            await SendAsync(subscribe).ConfigureAwait(false);
        }

        public Task SendAsync(string hex) => Transport.SendAsync(FrameTestData.Hex(hex));

        /// <summary>Blocks the next delivery until it is released.</summary>
        public Hold HoldNextDelivery() => _hold = new Hold();

        /// <summary>Waits until everything queued so far was delivered: the serial number reply is queued last.</summary>
        public async Task FlushAsync()
        {
            var before = _received.Count(frame => frame[2] == 0x10);
            await SendAsync(GetSerialNumber).ConfigureAwait(false);
            await WaitUntilAsync(() => _received.Count(frame => frame[2] == 0x10) > before).ConfigureAwait(false);
        }

        public static async Task WaitUntilAsync(Func<bool> condition)
        {
            var deadline = DateTime.UtcNow + Timeout;
            while (!condition())
            {
                Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "The condition was not met in time.");
                await Task.Delay(5).ConfigureAwait(false);
            }
        }

        public void AssertReported(params string[] expected) => Assert.That(Feedback, Is.EqualTo(expected));

        public void Dispose()
        {
            _hold?.Dispose();
            Transport.Dispose();
        }

        private void OnReceived(object? sender, UdpReceivedEventArgs e)
        {
            _received.Enqueue(e.Buffer);
            if (Interlocked.Exchange(ref _hold, null) is { } hold)
            {
                hold.Entered.Set();
                hold.Release.Wait(Timeout);
            }
        }
    }
}
