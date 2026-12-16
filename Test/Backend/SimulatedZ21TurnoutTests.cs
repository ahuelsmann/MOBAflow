// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Backend;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Network;
using Moba.Backend.Protocol;
using Moba.Backend.Simulation;

using System.Collections.Concurrent;

/// <summary>
/// Turnouts (accessory decoders) in the simulated Z21 on literal Z21 LAN protocol bytes (#476 S3b, edge cases 71-76,
/// 80-82). <c>LAN_X_SET_TURNOUT</c> is <c>53 FAdr_MSB FAdr_LSB 10Q0A00P</c>, <c>LAN_X_GET_TURNOUT_INFO</c> is
/// <c>43 FAdr_MSB FAdr_LSB</c> and <c>LAN_X_TURNOUT_INFO</c> is <c>43 FAdr_MSB FAdr_LSB ZZ</c> with ZZ = 00 never
/// switched, 01 for P = 0 and 02 for P = 1. FAdr is the one-based decoder address minus one.
/// <para>
/// A real Z21's behaviour for an unchanged position is not checked: the simulator answers every activation (policy).
/// </para>
/// </summary>
[TestFixture]
internal static class SimulatedZ21TurnoutTests
{
    private const string SetP0 = "09 00 40 00 53 00 C8 88 13";
    private const string SetP1 = "09 00 40 00 53 00 C8 89 12";
    private const string DeactivateP0 = "09 00 40 00 53 00 C8 80 1B";
    private const string DeactivateP1 = "09 00 40 00 53 00 C8 81 1A";
    private const string Get = "08 00 40 00 43 00 C8 8B";
    private const string InfoNotSwitched = "09 00 40 00 43 00 C8 00 8B";
    private const string InfoP0 = "09 00 40 00 43 00 C8 01 8A";
    private const string InfoP1 = "09 00 40 00 43 00 C8 02 89";

    // ---------------------------------------------------------------- 71 P, A, Q

    [TestCase(SetP0, InfoP0, 1, TestName = "{m}(P = 0)")]
    [TestCase(SetP1, InfoP1, 2, TestName = "{m}(P = 1)")]
    [TestCase("09 00 40 00 53 00 C8 A8 33", InfoP0, 1, TestName = "{m}(Q = 1, P = 0: the queue bit has no effect on the state)")]
    [TestCase("09 00 40 00 53 00 C8 A9 32", InfoP1, 2, TestName = "{m}(Q = 1, P = 1: the queue bit has no effect on the state)")]
    public static void Activation_StoresThePosition_AndAnswersWithTheLiteralTurnoutInfo(string request, string expected, int position)
    {
        var device = Device(0x0000_0001);

        var result = device.Apply(Hex(request));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Accepted), result.Description);
            AssertReplies(result, expected);
            Assert.That(device.Turnouts, Is.EqualTo(new[] { new SimulatedZ21TurnoutState(201, position) }));
        }
    }

    [TestCase(SetP1, DeactivateP0, InfoP1, 2, TestName = "{m}(A = 0 for P = 0 after P = 1)")]
    [TestCase(SetP0, DeactivateP1, InfoP0, 1, TestName = "{m}(A = 0 for P = 1 after P = 0)")]
    [TestCase(SetP1, DeactivateP1, InfoP1, 2, TestName = "{m}(A = 0 for the active output)")]
    public static void Deactivation_WithAKnownPosition_ChangesNothing_AndSendsNothing(string activate, string deactivate, string expectedGet, int position)
    {
        var device = Device(0x0000_0001);
        device.Apply(Hex(activate));

        var result = device.Apply(Hex(deactivate));
        var query = device.Apply(Hex(Get));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Accepted), result.Description);
            AssertReplies(result);
            AssertReplies(query, expectedGet);
            Assert.That(device.Turnouts, Is.EqualTo(new[] { new SimulatedZ21TurnoutState(201, position) }));
        }
    }

    [Test]
    public static void Deactivation_OfANeverSwitchedTurnout_StoresNothing()
    {
        var device = Device(0x0000_0001);

        var result = device.Apply(Hex(DeactivateP0));
        var query = device.Apply(Hex(Get));

        using (Assert.EnterMultipleScope())
        {
            AssertReplies(result);
            AssertReplies(query, InfoNotSwitched);
            Assert.That(device.Turnouts, Is.Empty);
        }
    }

    // ---------------------------------------------------------------- 72 fixed bits of 10Q0A00P

    [TestCase("09 00 40 00 53 00 C8 09 92", TestName = "{m}(bit 7 clear)")]
    [TestCase("09 00 40 00 53 00 C8 C9 52", TestName = "{m}(bit 6 set)")]
    [TestCase("09 00 40 00 53 00 C8 99 02", TestName = "{m}(bit 4 set)")]
    [TestCase("09 00 40 00 53 00 C8 8D 16", TestName = "{m}(bit 2 set)")]
    [TestCase("09 00 40 00 53 00 C8 8B 10", TestName = "{m}(bit 1 set)")]
    [TestCase("09 00 40 00 53 00 C8 00 9B", TestName = "{m}(command byte 0)")]
    public static void WrongFixedBitsInTheCommandByte_AreRejected_AndTheStateStaysUnchanged(string request)
    {
        var device = Device(0xFFFF_FFFF);
        device.Apply(Hex(SetP0));

        var result = device.Apply(Hex(request));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Rejected));
            Assert.That(result.Description, Does.Contain("10Q0A00P"));
            AssertReplies(result);
            Assert.That(device.Turnouts, Is.EqualTo(new[] { new SimulatedZ21TurnoutState(201, 1) }));
        }
    }

    // ---------------------------------------------------------------- 73 the same position twice

    [TestCase(SetP1, InfoP1, TestName = "{m}(P = 1)")]
    [TestCase(SetP0, InfoP0, TestName = "{m}(P = 0)")]
    public static void TheSamePositionTwice_AnswersTwice(string request, string expected)
    {
        var device = Device(0x0000_0001);

        var first = device.Apply(Hex(request));
        var second = device.Apply(Hex(request));

        using (Assert.EnterMultipleScope())
        {
            AssertReplies(first, expected);
            AssertReplies(second, expected);
            Assert.That(second.Description, Does.Contain("unchanged"));
        }
    }

    // ---------------------------------------------------------------- 74 / 75 queries and flags

    [Test]
    public static void Case74_AQueryForANeverSwitchedTurnout_ReportsZZ00_AndTheAppReadsItAsNotSwitched()
    {
        var device = Device(0);

        var result = device.Apply(Hex(Get));

        var reply = result.Replies.Single().ToArray();
        using (Assert.EnterMultipleScope())
        {
            AssertReplies(result, InfoNotSwitched);
            Assert.That(Z21MessageParser.TryParseTurnoutInfo(reply, out var info), Is.True);
            Assert.That(info!.IsSwitched, Is.False);
            Assert.That(info.FunctionAddress, Is.EqualTo(200), "The Z21 reports the zero-based FAdr.");
        }
    }

    [Test]
    public static void Case74_AQueryForASwitchedTurnout_IsReadByTheAppAsSwitched()
    {
        var device = Device(0);
        device.Apply(Hex(SetP1));

        var result = device.Apply(Hex(Get));

        using (Assert.EnterMultipleScope())
        {
            AssertReplies(result, InfoP1);
            Assert.That(Z21MessageParser.TryParseTurnoutInfo(result.Replies.Single().ToArray(), out var info), Is.True);
            Assert.That((info!.IsSwitched, info.OutputPosition), Is.EqualTo((true, true)));
        }
    }

    [Test]
    public static void Case75_AQueryWithoutFlag01_IsAnswered_AndASetWithoutItStoresSilently()
    {
        var device = Device(0);

        var set = device.Apply(Hex(SetP1));
        var query = device.Apply(Hex(Get));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(set.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Accepted));
            AssertReplies(set);
            AssertReplies(query, InfoP1);
            Assert.That(device.Turnouts, Is.EqualTo(new[] { new SimulatedZ21TurnoutState(201, 2) }));
        }
    }

    [Test]
    public static void ABroadcast_NeedsFlag01_AndNotTheLocoInfoFlag()
    {
        var device = Device(0x0001_0000);

        var result = device.Apply(Hex(SetP1));

        using (Assert.EnterMultipleScope())
        {
            AssertReplies(result);
            Assert.That(device.Turnouts, Has.Count.EqualTo(1));
        }
    }

    // ---------------------------------------------------------------- 76 FAdr boundaries

    [TestCase("09 00 40 00 53 00 00 89 DA", "09 00 40 00 43 00 00 02 41", 1, TestName = "{m}(FAdr 0 is decoder address 1)")]
    [TestCase("09 00 40 00 53 00 FF 89 25", "09 00 40 00 43 00 FF 02 BE", 256, TestName = "{m}(FAdr 255)")]
    [TestCase("09 00 40 00 53 01 00 89 DB", "09 00 40 00 43 01 00 02 40", 257, TestName = "{m}(FAdr 256 carries the high byte)")]
    [TestCase("09 00 40 00 53 07 FB 89 26", "09 00 40 00 43 07 FB 02 BD", 2044, TestName = "{m}(FAdr 2043 is decoder address 2044)")]
    [TestCase("09 00 40 00 53 07 FF 89 22", "09 00 40 00 43 07 FF 02 B9", 2048, TestName = "{m}(FAdr 2047 is the last accepted one)")]
    public static void FAdrBoundaries_AreAccepted_WithTheirOwnAddressInTheReply(string request, string expected, int decoderAddress)
    {
        var device = Device(0x0000_0001);

        var result = device.Apply(Hex(request));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Accepted), result.Description);
            AssertReplies(result, expected);
            Assert.That(device.Turnouts, Is.EqualTo(new[] { new SimulatedZ21TurnoutState(decoderAddress, 2) }));
        }
    }

    [TestCase("09 00 40 00 53 08 00 89 D2", TestName = "{m}(SET FAdr 2048)")]
    [TestCase("09 00 40 00 53 FF FF 89 DA", TestName = "{m}(SET FAdr 65535)")]
    [TestCase("08 00 40 00 43 08 00 4B", TestName = "{m}(GET FAdr 2048)")]
    [TestCase("08 00 40 00 43 FF FF 43", TestName = "{m}(GET FAdr 65535)")]
    public static void AFAdrAbove2047_IsRejected_WithoutReplyOrState(string request)
    {
        var device = Device(0xFFFF_FFFF);

        var result = device.Apply(Hex(request));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Rejected));
            Assert.That(result.Description, Does.Contain("above 2047"));
            AssertReplies(result);
            Assert.That(device.Turnouts, Is.Empty);
        }
    }

    [Test]
    public static void Case76_TheHighByteIsNotLost_AddressesFarApartStayApart()
    {
        var device = Device(0x0000_0001);
        device.Apply(Hex("09 00 40 00 53 00 00 88 DB"));
        device.Apply(Hex("09 00 40 00 53 01 00 89 DB"));
        device.Apply(Hex("09 00 40 00 53 00 FF 88 24"));

        var atZero = device.Apply(Hex("08 00 40 00 43 00 00 43"));
        var at256 = device.Apply(Hex("08 00 40 00 43 01 00 42"));
        var at512 = device.Apply(Hex("08 00 40 00 43 02 00 41"));

        using (Assert.EnterMultipleScope())
        {
            AssertReplies(atZero, "09 00 40 00 43 00 00 01 42");
            AssertReplies(at256, "09 00 40 00 43 01 00 02 40");
            AssertReplies(at512, "09 00 40 00 43 02 00 00 41");
            Assert.That(device.Turnouts, Is.EqualTo(new[]
            {
                new SimulatedZ21TurnoutState(1, 1), new SimulatedZ21TurnoutState(256, 1), new SimulatedZ21TurnoutState(257, 2)
            }));
        }
    }

    [Test]
    public static void AQueryAtTheLastAddress_IsAnswered_AndLengthIsChecked()
    {
        var device = Device(0);

        var ok = device.Apply(Hex("08 00 40 00 43 07 FF BB"));
        var tooLong = device.Apply(Hex("09 00 40 00 43 07 FF 00 BB"));

        using (Assert.EnterMultipleScope())
        {
            AssertReplies(ok, "09 00 40 00 43 07 FF 00 BB");
            Assert.That(tooLong.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Rejected));
            Assert.That(tooLong.Description, Does.Contain("needs 8 bytes"));
        }
    }

    // ---------------------------------------------------------------- 80 power off and emergency stop

    [Test]
    public static void Case80_ATurnoutWhileTrackPowerIsOff_IsStored_WithThePolicyNote()
    {
        var device = Device(0x0000_0001);
        device.Apply(SimulatedZ21TestFrames.TrackPowerOff);

        var result = device.Apply(Hex(SetP1));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Accepted));
            Assert.That(result.Description, Does.Contain("policy: stored while track power is off"));
            AssertReplies(result, InfoP1);
            Assert.That(device.Turnouts, Has.Count.EqualTo(1));
        }
    }

    [Test]
    public static void Case80_ATurnoutDuringTheEmergencyStop_IsStored_WithThePolicyNote()
    {
        var device = Device(0x0000_0001);
        device.Apply(SimulatedZ21TestFrames.Stop);

        var result = device.Apply(Hex(SetP0));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Description, Does.Contain("policy: stored during emergency stop"));
            AssertReplies(result, InfoP0);
            Assert.That(device.Turnouts, Has.Count.EqualTo(1));
        }
    }

    [Test]
    public static void TheDecodedLog_NamesTheDecoderAddressAndTheFAdr()
    {
        var device = Device(0x0000_0001);

        var set = device.Apply(Hex(SetP1));
        var get = device.Apply(Hex(Get));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(set.Description, Does.Contain("decoder address 201").And.Contain("FAdr 200"));
            Assert.That(get.Description, Does.Contain("decoder address 201").And.Contain("FAdr 200"));
        }
    }

    // ---------------------------------------------------------------- 81 turnout 3 and loco 3

    [Test]
    public static void Case81_TurnoutAddress3AndLocoAddress3_DoNotInfluenceEachOther()
    {
        var device = Device(0x0000_0001);
        device.Apply(Hex("0A 00 40 00 E4 F8 00 03 40 5F"));
        device.Apply(Hex("0A 00 40 00 E4 13 00 03 8B 7F"));
        var turnout = device.Apply(Hex("09 00 40 00 53 00 02 89 D8"));
        var turnoutQuery = device.Apply(Hex("08 00 40 00 43 00 02 41"));

        using (Assert.EnterMultipleScope())
        {
            AssertReplies(turnout, "09 00 40 00 43 00 02 02 43");
            AssertReplies(turnoutQuery, "09 00 40 00 43 00 02 02 43");
            Assert.That(device.Turnouts, Is.EqualTo(new[] { new SimulatedZ21TurnoutState(3, 2) }));
            Assert.That(device.Locos, Is.EqualTo(new[] { new SimulatedZ21LocoState(3, true, 0x0B, Functions: 1) }));
        }

        device.Apply(Hex("09 00 40 00 53 00 02 88 D9"));
        Assert.That(device.Locos, Is.EqualTo(new[] { new SimulatedZ21LocoState(3, true, 0x0B, Functions: 1) }), "Switching the turnout leaves the loco alone.");
    }

    // ---------------------------------------------------------------- 82 queued TURNOUT_INFO and the session end

    [Test]
    public static async Task Case82_ATurnoutInfoQueuedWhenTheSessionStops_IsNeverDelivered_ButThePositionStays()
    {
        var session = await Session.StartAsync(0x0000_0001, blockFirstDelivery: true).ConfigureAwait(false);
        await using var sessionLifetime = session.ConfigureAwait(false);
        await session.SendAsync(Hex("09 00 40 00 E3 F0 00 03 10")).ConfigureAwait(false);
        session.WaitUntilBlocked();
        await session.SendAsync(Hex(SetP1)).ConfigureAwait(false);

        var stop = Task.Run(session.Transport.StopAsync);
        Assert.That(SpinWait.SpinUntil(() => !session.Transport.IsConnected, TimeSpan.FromSeconds(5)), Is.True);
        session.Release();
        await stop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        await session.Transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
        await session.SendAsync(SimulatedZ21TestFrames.GetStatus).ConfigureAwait(false);
        await session.WaitForAsync(frame => frame[4] == 0x62).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.Received.Where(frame => frame[4] == 0x43), Is.Empty, "The queued TURNOUT_INFO never reaches the next session.");
            Assert.That(session.Transport.GetTurnouts(), Is.EqualTo(new[] { new SimulatedZ21TurnoutState(201, 2) }));
        }
    }

    [Test]
    public static async Task Case82_ATurnoutInfoQueuedWhenTheTransportIsDisposed_IsNeverDelivered()
    {
        var session = await Session.StartAsync(0x0000_0001, blockFirstDelivery: true).ConfigureAwait(false);
        await using var sessionLifetime = session.ConfigureAwait(false);
        await session.SendAsync(Hex("09 00 40 00 E3 F0 00 03 10")).ConfigureAwait(false);
        session.WaitUntilBlocked();
        await session.SendAsync(Hex(SetP1)).ConfigureAwait(false);

        var dispose = Task.Run(session.Transport.Dispose);
        Assert.That(SpinWait.SpinUntil(() => !session.Transport.IsConnected, TimeSpan.FromSeconds(5)), Is.True);
        session.Release();
        await dispose.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        Assert.That(session.Received.Where(frame => frame[4] == 0x43), Is.Empty, "Nothing is delivered after Dispose returned.");
    }

    [Test]
    public static async Task ATurnoutInfo_IsDeliveredThroughTheTransport_InCommandOrder()
    {
        var session = await Session.StartAsync(0x0000_0001, blockFirstDelivery: false).ConfigureAwait(false);
        await using var sessionLifetime = session.ConfigureAwait(false);

        await session.SendAsync(Hex(SetP0)).ConfigureAwait(false);
        await session.SendAsync(Hex(SetP1)).ConfigureAwait(false);
        await session.WaitForAsync(frame => frame[4] == 0x43 && frame[7] == 0x02).ConfigureAwait(false);

        Assert.That(session.Received.Where(frame => frame[4] == 0x43), Is.EqualTo(new[] { Hex(InfoP0), Hex(InfoP1) }));
    }

    private static SimulatedZ21Device Device(uint flags)
    {
        var device = new SimulatedZ21Device();
        device.Apply(SimulatedZ21TestFrames.SetFlags(flags));
        return device;
    }

    private static byte[] Hex(string hex) => FrameTestData.Hex(hex);

    private static void AssertReplies(SimulatedZ21FrameResult result, params string[] expected) =>
        Assert.That(result.Replies.Select(reply => reply.ToArray()), Is.EqualTo(expected.Select(Hex)));

    /// <summary>A connected simulated transport that records every delivered reply and can block the first delivery.</summary>
    private sealed class Session : IAsyncDisposable
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
        private readonly ConcurrentQueue<byte[]> _received = new();
        private readonly ManualResetEventSlim _blocked = new();
        private readonly ManualResetEventSlim _release = new();
        private readonly SemaphoreSlim _arrival = new(0);
        private readonly bool _blockFirstDelivery;
        private int _deliveries;

        private Session(bool blockFirstDelivery)
        {
            _blockFirstDelivery = blockFirstDelivery;
            Transport = new SimulatedZ21Transport(
                NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System);
            Transport.Received += OnReceived;
        }

        public SimulatedZ21Transport Transport { get; }

        public byte[][] Received => _received.ToArray();

        public static async Task<Session> StartAsync(uint flags, bool blockFirstDelivery)
        {
            var session = new Session(blockFirstDelivery);
            await session.Transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
            await session.SendAsync(SimulatedZ21TestFrames.SetFlags(flags)).ConfigureAwait(false);
            return session;
        }

        public Task SendAsync(byte[] frame) => Transport.SendAsync(frame);

        public void WaitUntilBlocked() => Assert.That(_blocked.Wait(Timeout), Is.True, "The first delivery started.");

        public void Release() => _release.Set();

        public async Task WaitForAsync(Func<byte[], bool> predicate)
        {
            using var timeout = new CancellationTokenSource(Timeout);
            while (!_received.Any(predicate))
            {
                await _arrival.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
        }

        public ValueTask DisposeAsync()
        {
            _release.Set();
            Transport.Dispose();
            _blocked.Dispose();
            _release.Dispose();
            _arrival.Dispose();
            return ValueTask.CompletedTask;
        }

        private void OnReceived(object? sender, UdpReceivedEventArgs args)
        {
            if (_blockFirstDelivery && Interlocked.Increment(ref _deliveries) == 1)
            {
                _blocked.Set();
                _release.Wait(Timeout);
            }

            _received.Enqueue(args.Buffer);
            _arrival.Release();
        }
    }
}
