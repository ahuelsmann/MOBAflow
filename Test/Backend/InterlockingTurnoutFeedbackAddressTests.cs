// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using global::Moba.Backend.Interface;
using global::Moba.Backend.Protocol;
using global::Moba.Backend.Service.Interlocking;
using global::Moba.Common.Events;
using global::Moba.Domain;
using global::Moba.Test.Helpers;
using global::Moba.Test.Mocks;

using Microsoft.Extensions.Logging.Abstractions;

using Moq;

/// <summary>
/// Turnout feedback addressing in the operational runtime (#589). The Z21 reports the zero-based FAdr (address - 1)
/// while the project configures the one-based accessory address; a reply for turnout 5 must reach turnout 5, and a
/// turnout that was never switched (ZZ=00) must not reset the others.
/// </summary>
[TestFixture]
internal static class InterlockingTurnoutFeedbackAddressTests
{
    // Request (LAN_X_GET_TURNOUT_INFO) and reply (LAN_X_TURNOUT_INFO, ZZ=10 means P=1) as literal bytes.
    [TestCase(1, "08 00 40 00 43 00 00 43", "09 00 40 00 43 00 00 02 41", TestName = "{m}(address 1, FAdr 0)")]
    [TestCase(100, "08 00 40 00 43 00 63 20", "09 00 40 00 43 00 63 02 22", TestName = "{m}(address 100, FAdr 99)")]
    [TestCase(2044, "08 00 40 00 43 07 FB BF", "09 00 40 00 43 07 FB 02 BD", TestName = "{m}(address 2044, FAdr 2043)")]
    public static async Task RequestAndLiteralReplyBytes_ThroughTheRealZ21_ConfirmTheRequestedTurnout(
        int address, string requestHex, string replyHex)
    {
        using var udp = new FakeUdpClientWrapper();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        var turnout = Turnout(100, Map(TurnoutPosition.Straight, (address, true)));
        var runtime = new InterlockingRuntimeService(z21, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var lifetime = runtime.ConfigureAwait(false);
        await runtime.ActivateAsync(new InterlockingDefinition { Turnouts = [turnout] }).ConfigureAwait(false);

        await z21.GetTurnoutInfoAsync(address).ConfigureAwait(false);
        var request = udp.SentPayloads[^1];
        udp.RaiseReceived(FrameTestData.Hex(replyHex));
        await WaitUntilAsync(() => runtime.Current.Turnouts[turnout.Id].Lifecycle == TurnoutLifecycle.Confirmed).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(request, Is.EqualTo(FrameTestData.Hex(requestHex)));
            Assert.That(runtime.Current.Turnouts[turnout.Id].ConfirmedPosition, Is.EqualTo(TurnoutPosition.Straight));
        }
    }

    [Test]
    public static async Task AdjacentTurnouts_EachShowTheirOwnPosition()
    {
        var rig = await Rig.CreateAsync(
            Turnout(101, Map(TurnoutPosition.Straight, (5, true)), Map(TurnoutPosition.DivergingLeft, (5, false))),
            Turnout(102, Map(TurnoutPosition.Straight, (6, true)), Map(TurnoutPosition.DivergingLeft, (6, false)))).ConfigureAwait(false);
        await using var rigLifetime = rig.ConfigureAwait(false);

        await rig.ObserveAsync(5, Zz.P1).ConfigureAwait(false);
        await rig.ObserveAsync(6, Zz.P0).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rig.Position(0), Is.EqualTo(TurnoutPosition.Straight));
            Assert.That(rig.Position(1), Is.EqualTo(TurnoutPosition.DivergingLeft));
            rig.AssertNoSwitching();
        }
    }

    [Test]
    public static async Task AReplyForAnAddressNobodyConfigured_ChangesNoTurnoutState()
    {
        var rig = await Rig.CreateAsync(Turnout(101, Map(TurnoutPosition.Straight, (5, true)))).ConfigureAwait(false);
        await using var rigLifetime = rig.ConfigureAwait(false);
        await rig.ObserveAsync(5, Zz.P1).ConfigureAwait(false);

        await rig.ObserveAsync(7, Zz.P1).ConfigureAwait(false);
        await rig.ObserveAsync(7, Zz.NotSwitched).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rig.Lifecycle(0), Is.EqualTo(TurnoutLifecycle.Confirmed));
            rig.AssertNoSwitching();
        }
    }

    [TestCase("5,6,7", TestName = "{m}(order 5 6 7)")]
    [TestCase("7,6,5", TestName = "{m}(order 7 6 5)")]
    [TestCase("6,7,5", TestName = "{m}(order 6 7 5)")]
    public static async Task ATurnoutThatWasNeverSwitched_DoesNotResetTheKnownOnes(string order)
    {
        var rig = await Rig.CreateAsync(
            Turnout(101, Map(TurnoutPosition.Straight, (5, true))),
            Turnout(102, Map(TurnoutPosition.Straight, (6, true))),
            Turnout(103, Map(TurnoutPosition.Straight, (7, true)))).ConfigureAwait(false);
        await using var rigLifetime = rig.ConfigureAwait(false);

        foreach (var address in order.Split(',').Select(int.Parse))
            await rig.ObserveAsync(address, address == 7 ? Zz.NotSwitched : Zz.P1).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rig.Lifecycle(0), Is.EqualTo(TurnoutLifecycle.Confirmed));
            Assert.That(rig.Lifecycle(1), Is.EqualTo(TurnoutLifecycle.Confirmed));
            Assert.That(rig.Lifecycle(2), Is.EqualTo(TurnoutLifecycle.Unknown));
            rig.AssertNoSwitching();
        }
    }

    [Test]
    public static async Task NotSwitched_ForAConfirmedTurnout_MakesOnlyThatTurnoutUnknown()
    {
        var rig = await Rig.CreateAsync(
            Turnout(101, Map(TurnoutPosition.Straight, (5, true))),
            Turnout(102, Map(TurnoutPosition.Straight, (6, true)))).ConfigureAwait(false);
        await using var rigLifetime = rig.ConfigureAwait(false);
        await rig.ObserveAsync(5, Zz.P1).ConfigureAwait(false);
        await rig.ObserveAsync(6, Zz.P1).ConfigureAwait(false);

        await rig.ObserveAsync(5, Zz.NotSwitched).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rig.Lifecycle(0), Is.EqualTo(TurnoutLifecycle.Unknown));
            Assert.That(rig.Lifecycle(1), Is.EqualTo(TurnoutLifecycle.Confirmed));
        }
    }

    [TestCase(false, TurnoutLifecycle.Pending, TestName = "{m}(command pending)")]
    [TestCase(true, TurnoutLifecycle.Requested, TestName = "{m}(command requested)")]
    public static async Task NotSwitched_ForAnotherAddress_DoesNotTouchACommandedTurnout(bool holdDispatch, TurnoutLifecycle expected)
    {
        var rig = await Rig.CreateAsync(
            Turnout(101, Map(TurnoutPosition.Straight, (5, true))),
            Turnout(102, Map(TurnoutPosition.Straight, (20, true)))).ConfigureAwait(false);
        await using var rigLifetime = rig.ConfigureAwait(false);
        await rig.ObserveAsync(5, Zz.P1).ConfigureAwait(false);
        var command = rig.StartCommand(1, holdDispatch);
        if (holdDispatch)
            await rig.DispatchStarted.ConfigureAwait(false);
        else
            await command.ConfigureAwait(false);
        await rig.Runtime.WhenIdleAsync().ConfigureAwait(false);

        await rig.ObserveAsync(5, Zz.NotSwitched).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rig.Lifecycle(0), Is.EqualTo(TurnoutLifecycle.Unknown));
            Assert.That(rig.Lifecycle(1), Is.EqualTo(expected));
        }

        rig.ReleaseDispatch();
        await command.ConfigureAwait(false);
    }

    [Test]
    public static async Task NotSwitched_ForTheCommandedTurnoutItself_KeepsTheCommandUntilAMatchingReplyConfirms()
    {
        var rig = await Rig.CreateAsync(Turnout(101, Map(TurnoutPosition.Straight, (20, true)))).ConfigureAwait(false);
        await using var rigLifetime = rig.ConfigureAwait(false);
        await rig.StartCommand(0, hold: false).ConfigureAwait(false);

        await rig.ObserveAsync(20, Zz.NotSwitched).ConfigureAwait(false);
        var afterNotSwitched = rig.Lifecycle(0);
        await rig.ObserveAsync(20, Zz.P1).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(afterNotSwitched, Is.EqualTo(TurnoutLifecycle.Pending));
            Assert.That(rig.Lifecycle(0), Is.EqualTo(TurnoutLifecycle.Confirmed));
        }
    }

    [Test]
    public static async Task ThreeWayTurnout_WhenOneAddressIsNotSwitched_KeepsNoStaleConfirmation()
    {
        var rig = await Rig.CreateAsync(Turnout(
            101,
            Map(TurnoutPosition.Straight, (10, false), (11, false)),
            Map(TurnoutPosition.DivergingLeft, (10, true), (11, false)),
            Map(TurnoutPosition.DivergingRight, (10, false), (11, true)))).ConfigureAwait(false);
        await using var rigLifetime = rig.ConfigureAwait(false);
        await rig.ObserveAsync(10, Zz.P1).ConfigureAwait(false);
        await rig.ObserveAsync(11, Zz.P0).ConfigureAwait(false);
        var confirmed = rig.Position(0);

        await rig.ObserveAsync(11, Zz.NotSwitched).ConfigureAwait(false);
        var afterNotSwitched = rig.Lifecycle(0);
        await rig.ObserveAsync(10, Zz.P1).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(confirmed, Is.EqualTo(TurnoutPosition.DivergingLeft));
            Assert.That(afterNotSwitched, Is.EqualTo(TurnoutLifecycle.Unknown));
            Assert.That(rig.Lifecycle(0), Is.EqualTo(TurnoutLifecycle.Unknown), "Address 11 has no feedback any more.");
        }
    }

    [Test]
    public static async Task TwoTurnoutsSharingAFunctionAddress_BothReact()
    {
        var rig = await Rig.CreateAsync(
            Turnout(101, Map(TurnoutPosition.Straight, (5, true))),
            Turnout(102, Map(TurnoutPosition.DivergingLeft, (5, true)))).ConfigureAwait(false);
        await using var rigLifetime = rig.ConfigureAwait(false);

        await rig.ObserveAsync(5, Zz.P1).ConfigureAwait(false);
        var both = (rig.Lifecycle(0), rig.Lifecycle(1));
        await rig.ObserveAsync(5, Zz.NotSwitched).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(both, Is.EqualTo((TurnoutLifecycle.Confirmed, TurnoutLifecycle.Confirmed)));
            Assert.That(rig.Lifecycle(0), Is.EqualTo(TurnoutLifecycle.Unknown));
            Assert.That(rig.Lifecycle(1), Is.EqualTo(TurnoutLifecycle.Unknown));
        }
    }

    [Test]
    public static async Task DeferredObservationsOfOtherAddresses_SurviveANotSwitchedReplyDuringACommand()
    {
        var rig = await Rig.CreateAsync(
            Turnout(101, Map(TurnoutPosition.Straight, (4, true))),
            Turnout(102, Map(TurnoutPosition.Straight, (5, true))),
            Turnout(103, Map(TurnoutPosition.Straight, (6, true)))).ConfigureAwait(false);
        await using var rigLifetime = rig.ConfigureAwait(false);
        var command = rig.StartCommand(0, hold: true);
        await rig.DispatchStarted.ConfigureAwait(false);
        await rig.Runtime.WhenIdleAsync().ConfigureAwait(false);

        await rig.ObserveAsync(5, Zz.P1).ConfigureAwait(false);
        await rig.ObserveAsync(6, Zz.P1).ConfigureAwait(false);
        await rig.ObserveAsync(6, Zz.NotSwitched).ConfigureAwait(false);
        rig.ReleaseDispatch();
        await command.ConfigureAwait(false);
        await rig.Runtime.WhenIdleAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rig.Lifecycle(1), Is.EqualTo(TurnoutLifecycle.Confirmed), "The reply for 5 was deferred and must survive.");
            Assert.That(rig.Lifecycle(2), Is.Not.EqualTo(TurnoutLifecycle.Confirmed), "The reply for 6 was withdrawn by ZZ=00.");
        }
    }

    [Test]
    public static async Task ARealConnectionLoss_StillResetsEveryTurnout()
    {
        var rig = await Rig.CreateAsync(
            Turnout(101, Map(TurnoutPosition.Straight, (5, true))),
            Turnout(102, Map(TurnoutPosition.Straight, (6, true)))).ConfigureAwait(false);
        await using var rigLifetime = rig.ConfigureAwait(false);
        await rig.ObserveAsync(5, Zz.P1).ConfigureAwait(false);
        await rig.ObserveAsync(6, Zz.P1).ConfigureAwait(false);

        rig.EventBus.Publish(new Z21ConnectionLostEvent());
        await rig.Runtime.WhenIdleAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rig.Lifecycle(0), Is.EqualTo(TurnoutLifecycle.Unknown));
            Assert.That(rig.Lifecycle(1), Is.EqualTo(TurnoutLifecycle.Unknown));
        }
    }

    [Test]
    public static async Task TheSameCorrelationIdTwice_IsProcessedOnce()
    {
        var rig = await Rig.CreateAsync(Turnout(101, Map(TurnoutPosition.Straight, (5, true)))).ConfigureAwait(false);
        await using var rigLifetime = rig.ConfigureAwait(false);
        var correlation = Guid.NewGuid();
        await rig.ObserveAsync(5, Zz.P1, correlation).ConfigureAwait(false);

        await rig.ObserveAsync(5, Zz.NotSwitched, correlation).ConfigureAwait(false);

        Assert.That(rig.Lifecycle(0), Is.EqualTo(TurnoutLifecycle.Confirmed));
    }

    private enum Zz
    {
        NotSwitched = 0,
        P0 = 1,
        P1 = 2
    }

    private static TurnoutConfirmationMapping Map(TurnoutPosition position, params (int Address, bool Output)[] conditions) => new()
    {
        Position = position,
        Conditions = [.. conditions.Select(condition => new TurnoutFeedbackCondition
        {
            FunctionAddress = condition.Address,
            OutputPosition = condition.Output
        })]
    };

    private static TurnoutDefinition Turnout(int decoderAddress, params TurnoutConfirmationMapping[] confirmations) => new()
    {
        Id = Guid.NewGuid(),
        Name = $"W{decoderAddress}",
        DecoderAddress = decoderAddress,
        Commands =
        [
            new TurnoutCommandMapping { Position = TurnoutPosition.Straight, Commands = [new TurnoutAccessoryCommand { Output = 0 }] }
        ],
        Confirmations = [.. confirmations]
    };

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!predicate())
            await Task.Delay(10, timeout.Token).ConfigureAwait(false);
    }

    /// <summary>A literal LAN_X_TURNOUT_INFO reply: FAdr = address - 1, XOR computed here and not by a builder.</summary>
    private static byte[] ReplyFrame(int address, Zz zz)
    {
        var fAdr = address - 1;
        var msb = (byte)(fAdr >> 8);
        var lsb = (byte)(fAdr & 0xFF);
        var data = (byte)zz;
        return [0x09, 0x00, 0x40, 0x00, 0x43, msb, lsb, data, (byte)(0x43 ^ msb ^ lsb ^ data)];
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _hold;

        private Rig(InterlockingDefinition definition)
        {
            Definition = definition;
            EventBus = new EventBus(NullLogger<EventBus>.Instance);
            Z21 = new Mock<IZ21>();
            Z21.SetupGet(item => item.IsConnected).Returns(true);
            Z21.Setup(item => item.GetStatusAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            Z21.Setup(item => item.GetTurnoutInfoAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            Z21.Setup(item => item.SetTurnoutAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Returns(async (int address, int output, bool activate, bool queue, CancellationToken token) =>
                {
                    _started.TrySetResult();
                    if (_hold)
                        await _release.Task.WaitAsync(token).ConfigureAwait(false);
                });
            Runtime = new InterlockingRuntimeService(Z21.Object, EventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        }

        public InterlockingDefinition Definition { get; }

        public EventBus EventBus { get; }

        public Mock<IZ21> Z21 { get; }

        public InterlockingRuntimeService Runtime { get; }

        public Task DispatchStarted => _started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        public static async Task<Rig> CreateAsync(params TurnoutDefinition[] turnouts)
        {
            var rig = new Rig(new InterlockingDefinition { Turnouts = [.. turnouts] });
            await rig.Runtime.ActivateAsync(rig.Definition).ConfigureAwait(false);
            return rig;
        }

        public TurnoutLifecycle Lifecycle(int index) => Runtime.Current.Turnouts[Definition.Turnouts[index].Id].Lifecycle;

        public TurnoutPosition? Position(int index) => Runtime.Current.Turnouts[Definition.Turnouts[index].Id].ConfirmedPosition;

        /// <summary>Feeds a literal reply through the parser exactly as the Z21 receive path does, then waits for the runtime.</summary>
        public async Task ObserveAsync(int address, Zz zz, Guid? correlationId = null)
        {
            Assert.That(Z21MessageParser.TryParseTurnoutInfo(ReplyFrame(address, zz), out var info), Is.True);
            EventBus.Publish(new TurnoutInfoChangedEvent(info!.FunctionAddress, info.OutputPosition, correlationId ?? Guid.NewGuid(), info.IsSwitched));
            await Runtime.WhenIdleAsync().ConfigureAwait(false);
        }

        public Task<TurnoutCoordinatorResult> StartCommand(int index, bool hold)
        {
            _hold = hold;
            return Runtime.SetTurnoutAsync(Definition.Turnouts[index].Id, TurnoutPosition.Straight, Guid.NewGuid());
        }

        public void ReleaseDispatch() => _release.TrySetResult();

        public void AssertNoSwitching() =>
            Z21.Verify(item => item.SetTurnoutAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);

        public async ValueTask DisposeAsync()
        {
            _release.TrySetResult();
            await Runtime.DisposeAsync().ConfigureAwait(false);
        }
    }
}
