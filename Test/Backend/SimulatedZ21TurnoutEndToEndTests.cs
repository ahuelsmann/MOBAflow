// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Backend;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Events;
using Moba.Backend.Service.Interlocking;
using Moba.Backend.Simulation;
using Moba.Common.Events;
using Moba.Domain;
using Moba.Test.Helpers;

using System.Collections.Concurrent;

/// <summary>
/// The interlocking runtime switches turnouts through the real <see cref="Moba.Backend.Z21"/> and the simulated Z21
/// and sees them confirmed (#476 S3b, edge cases 77-79). The oracle is literal wire bytes: the SET_TURNOUT frames the
/// simulator captured and the TURNOUT_INFO frames it delivered. The raw frames are asserted because the parser
/// still reports the zero-based FAdr (the runtime converts it once).
/// </summary>
[TestFixture]
internal static class SimulatedZ21TurnoutEndToEndTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Test]
    public static async Task Case77_AThreeWayTurnoutOverTwoAddresses_IsConfirmedInEveryPosition()
    {
        var definition = new InterlockingDefinition { Turnouts = [ThreeWay(10)] };
        var turnout = definition.Turnouts[0];
        var rig = await Rig.StartAsync(definition).ConfigureAwait(false);
        await using var rigLifetime = rig.ConfigureAwait(false);
        (TurnoutPosition Position, string[] Sent, string[] Infos, int Zz10, int Zz11)[] steps =
        [
            (TurnoutPosition.Straight, ["09 00 40 00 53 00 09 88 D2", "09 00 40 00 53 00 0A 88 D1"],
                ["09 00 40 00 43 00 09 01 4B", "09 00 40 00 43 00 0A 01 48"], 1, 1),
            (TurnoutPosition.DivergingLeft, ["09 00 40 00 53 00 09 89 D3", "09 00 40 00 53 00 0A 88 D1"],
                ["09 00 40 00 43 00 09 02 48", "09 00 40 00 43 00 0A 01 48"], 2, 1),
            (TurnoutPosition.DivergingRight, ["09 00 40 00 53 00 09 88 D2", "09 00 40 00 53 00 0A 89 D0"],
                ["09 00 40 00 43 00 09 01 4B", "09 00 40 00 43 00 0A 02 4B"], 1, 2),
            (TurnoutPosition.Straight, ["09 00 40 00 53 00 09 88 D2", "09 00 40 00 53 00 0A 88 D1"],
                ["09 00 40 00 43 00 09 01 4B", "09 00 40 00 43 00 0A 01 48"], 1, 1),
            (TurnoutPosition.DivergingRight, ["09 00 40 00 53 00 09 88 D2", "09 00 40 00 53 00 0A 89 D0"],
                ["09 00 40 00 43 00 09 01 4B", "09 00 40 00 43 00 0A 02 4B"], 1, 2),
            (TurnoutPosition.DivergingLeft, ["09 00 40 00 53 00 09 89 D3", "09 00 40 00 53 00 0A 88 D1"],
                ["09 00 40 00 43 00 09 02 48", "09 00 40 00 43 00 0A 01 48"], 2, 1)
        ];

        foreach (var (position, sent, infos, zz10, zz11) in steps)
        {
            var infosBefore = rig.CommandInfos.Length;
            var sentBefore = rig.SentSetTurnout().Length;

            await rig.CommandAsync(turnout.Id, position).ConfigureAwait(false);
            await rig.WaitUntilAsync(() => rig.Runtime.Current.Turnouts[turnout.Id].Lifecycle == TurnoutLifecycle.Confirmed
                && rig.CommandInfos.Length >= infosBefore + 2).ConfigureAwait(false);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(rig.Runtime.Current.Turnouts[turnout.Id].ConfirmedPosition, Is.EqualTo(position));
                Assert.That(rig.SentSetTurnout().Skip(sentBefore), Is.EqualTo(sent.Select(FrameTestData.Hex)), $"{position}: SET frames");
                Assert.That(rig.CommandInfos.Skip(infosBefore), Is.EqualTo(infos.Select(FrameTestData.Hex)), $"{position}: TURNOUT_INFO frames");
                Assert.That(rig.Transport.GetTurnouts(), Is.EqualTo(new[]
                {
                    new SimulatedZ21TurnoutState(10, zz10), new SimulatedZ21TurnoutState(11, zz11)
                }));
            }
        }
    }

    [Test]
    public static async Task Case78_ATwoWayTurnout_ConfirmsARepeatedCommandForTheSamePosition_InsteadOfTimingOut()
    {
        var definition = new InterlockingDefinition { Turnouts = [TwoWay(5)] };
        var turnout = definition.Turnouts[0];
        var rig = await Rig.StartAsync(definition).ConfigureAwait(false);
        await using var rigLifetime = rig.ConfigureAwait(false);
        await rig.CommandAsync(turnout.Id, TurnoutPosition.Straight).ConfigureAwait(false);
        await rig.WaitUntilAsync(() => rig.Runtime.Current.Turnouts[turnout.Id].Lifecycle == TurnoutLifecycle.Confirmed).ConfigureAwait(false);

        var repeat = await rig.CommandAsync(turnout.Id, TurnoutPosition.Straight).ConfigureAwait(false);
        await rig.WaitUntilAsync(() => rig.CommandInfos.Length == 2).ConfigureAwait(false);
        await rig.WaitUntilAsync(() => rig.Runtime.Current.Turnouts[turnout.Id].Lifecycle == TurnoutLifecycle.Confirmed).ConfigureAwait(false);
        rig.Time.Advance(TimeSpan.FromSeconds(30));
        await rig.Runtime.WhenIdleAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            // The simulator answers at once: the report can arrive before the dispatch completes, which confirms the command directly.
            Assert.That(repeat.Status, Is.EqualTo(TurnoutCoordinatorStatus.Pending).Or.EqualTo(TurnoutCoordinatorStatus.Accepted));
            Assert.That(rig.SentSetTurnout(), Is.EqualTo(new[] { FrameTestData.Hex("09 00 40 00 53 00 04 88 DF"), FrameTestData.Hex("09 00 40 00 53 00 04 88 DF") }));
            Assert.That(rig.CommandInfos, Is.EqualTo(new[] { FrameTestData.Hex("09 00 40 00 43 00 04 01 46"), FrameTestData.Hex("09 00 40 00 43 00 04 01 46") }),
                "The position did not change, but the simulator reports it again.");
            Assert.That(rig.Runtime.Current.Turnouts[turnout.Id].Lifecycle, Is.EqualTo(TurnoutLifecycle.Confirmed), "Not failed by the confirmation timeout.");
        }
    }

    [Test]
    public static async Task Case79_AfterConnecting_TheInterlockingQueriesThePositions_SoEarlierSwitchingIsConfirmedAndOthersStayUnknown()
    {
        var definition = new InterlockingDefinition { Turnouts = [TwoWay(5), TwoWay(7)] };
        using var transport = new SimulatedZ21Transport(
            NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System);
        var first = await Rig.StartAsync(definition, transport).ConfigureAwait(false);
        await using (first.ConfigureAwait(false))
        {
            await first.CommandAsync(definition.Turnouts[0].Id, TurnoutPosition.DivergingLeft).ConfigureAwait(false);
            await first.WaitUntilAsync(() => first.Runtime.Current.Turnouts[definition.Turnouts[0].Id].Lifecycle == TurnoutLifecycle.Confirmed).ConfigureAwait(false);
        }

        var second = await Rig.StartAsync(definition, transport, connect: false).ConfigureAwait(false);
        await using (second.ConfigureAwait(false))
        {
            await second.ConnectAsync().ConfigureAwait(false);
            await second.WaitUntilAsync(() => second.Observed >= 2).ConfigureAwait(false);

            var queries = transport.GetWireFrames().Select(frame => frame.Data.ToArray()).Where(frame => frame.Length > 4 && frame[4] == 0x43).ToArray();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(second.Runtime.Current.Turnouts[definition.Turnouts[0].Id].Lifecycle, Is.EqualTo(TurnoutLifecycle.Confirmed));
                Assert.That(second.Runtime.Current.Turnouts[definition.Turnouts[0].Id].ConfirmedPosition, Is.EqualTo(TurnoutPosition.DivergingLeft));
                Assert.That(second.Runtime.Current.Turnouts[definition.Turnouts[1].Id].Lifecycle, Is.EqualTo(TurnoutLifecycle.Unknown), "Never switched: ZZ = 00.");
                Assert.That(queries.TakeLast(2), Is.EqualTo(new[] { FrameTestData.Hex("08 00 40 00 43 00 04 47"), FrameTestData.Hex("08 00 40 00 43 00 06 45") }));
                Assert.That(second.TurnoutInfos, Is.EqualTo(new[] { FrameTestData.Hex("09 00 40 00 43 00 04 02 45"), FrameTestData.Hex("09 00 40 00 43 00 06 00 45") }));
            }
        }
    }

    private static TurnoutDefinition TwoWay(int decoderAddress) => new()
    {
        Id = Guid.NewGuid(),
        Name = $"W{decoderAddress}",
        DecoderAddress = decoderAddress,
        Kind = TurnoutKind.TwoWay,
        Commands =
        [
            Command(TurnoutPosition.Straight, (0, 0)),
            Command(TurnoutPosition.DivergingLeft, (0, 1))
        ],
        Confirmations =
        [
            Confirm(TurnoutPosition.Straight, (decoderAddress, false)),
            Confirm(TurnoutPosition.DivergingLeft, (decoderAddress, true))
        ]
    };

    private static TurnoutDefinition ThreeWay(int decoderAddress) => new()
    {
        Id = Guid.NewGuid(),
        Name = $"W{decoderAddress}",
        DecoderAddress = decoderAddress,
        Kind = TurnoutKind.ThreeWay,
        Commands =
        [
            Command(TurnoutPosition.Straight, (0, 0), (1, 0)),
            Command(TurnoutPosition.DivergingLeft, (0, 1), (1, 0)),
            Command(TurnoutPosition.DivergingRight, (0, 0), (1, 1))
        ],
        Confirmations =
        [
            Confirm(TurnoutPosition.Straight, (decoderAddress, false), (decoderAddress + 1, false)),
            Confirm(TurnoutPosition.DivergingLeft, (decoderAddress, true), (decoderAddress + 1, false)),
            Confirm(TurnoutPosition.DivergingRight, (decoderAddress, false), (decoderAddress + 1, true))
        ]
    };

    private static TurnoutCommandMapping Command(TurnoutPosition position, params (int Offset, int Output)[] commands) => new()
    {
        Position = position,
        Commands = [.. commands.Select(command => new TurnoutAccessoryCommand { AddressOffset = command.Offset, Output = command.Output })]
    };

    private static TurnoutConfirmationMapping Confirm(TurnoutPosition position, params (int Address, bool Output)[] conditions) => new()
    {
        Position = position,
        Conditions = [.. conditions.Select(condition => new TurnoutFeedbackCondition
        {
            FunctionAddress = condition.Address,
            OutputPosition = condition.Output
        })]
    };

    /// <summary>The real Z21 and the interlocking runtime over a simulated Z21 transport, with a manual clock.</summary>
    private sealed class Rig : IAsyncDisposable
    {
        private readonly SimulatedZ21Transport _ownedTransport;
        private readonly SemaphoreSlim _snapshots = new(0);
        private readonly ConcurrentQueue<byte[]> _turnoutInfos = new();
        private int _observed;
        private int _syncReplies;

        private Rig(InterlockingDefinition definition, SimulatedZ21Transport? transport)
        {
            Definition = definition;
            _ownedTransport = transport ?? new SimulatedZ21Transport(
                NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System);
            Transport = _ownedTransport;
            Transport.Received += OnReceived;
            Time = new ManualTimeProvider(new DateTimeOffset(2026, 12, 16, 8, 0, 0, TimeSpan.Zero));
            var bus = new EventBus(NullLogger<EventBus>.Instance);
            bus.Subscribe<InterlockingRuntimeSnapshotChangedEvent>(OnSnapshot);
            Z21 = TestRuntimes.CreateZ21(Transport, bus);
            Runtime = new InterlockingRuntimeService(Z21, bus, Time, NullLogger<InterlockingRuntimeService>.Instance);
            OwnsTransport = transport is null;
        }

        public InterlockingDefinition Definition { get; }

        public SimulatedZ21Transport Transport { get; }

        public Moba.Backend.Z21 Z21 { get; }

        public InterlockingRuntimeService Runtime { get; }

        public ManualTimeProvider Time { get; }

        public int Observed => Volatile.Read(ref _observed);

        public byte[][] TurnoutInfos => _turnoutInfos.ToArray();

        /// <summary>Gets the TURNOUT_INFO frames after the connect-time position queries were answered and processed.</summary>
        public byte[][] CommandInfos => [.. TurnoutInfos.Skip(_syncReplies)];

        private bool OwnsTransport { get; }

        public static async Task<Rig> StartAsync(InterlockingDefinition definition, SimulatedZ21Transport? transport = null, bool connect = true)
        {
            var rig = new Rig(definition, transport);
            await rig.Runtime.ActivateAsync(definition).ConfigureAwait(false);
            if (connect)
            {
                await rig.ConnectAsync().ConfigureAwait(false);
                await rig.WaitForConnectQueriesAsync().ConfigureAwait(false);
            }

            return rig;
        }

        public Task ConnectAsync() => Z21.ConnectAsync(SimulatedZ21Address.SimulatorAddress);

        /// <summary>Waits until the position queries the runtime sends on connect are answered and processed.</summary>
        public async Task WaitForConnectQueriesAsync()
        {
            var queried = Definition.Turnouts
                .SelectMany(turnout => turnout.Confirmations.SelectMany(mapping => mapping.Conditions).Select(condition => condition.FunctionAddress).Append(turnout.DecoderAddress))
                .Distinct()
                .Count();
            await WaitUntilAsync(() => TurnoutInfos.Length >= queried && Observed >= queried).ConfigureAwait(false);
            _syncReplies = queried;
        }

        public Task<TurnoutCoordinatorResult> CommandAsync(Guid turnoutId, TurnoutPosition position) =>
            Runtime.SetTurnoutAsync(turnoutId, position, Guid.NewGuid());

        public byte[][] SentSetTurnout() =>
            [.. Transport.GetWireFrames().Select(frame => frame.Data.ToArray()).Where(frame => frame.Length > 4 && frame[4] == 0x53)];

        public async Task WaitUntilAsync(Func<bool> condition)
        {
            using var timeout = new CancellationTokenSource(Timeout);
            while (!condition())
            {
                await _snapshots.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await Z21.DisconnectAsync().ConfigureAwait(false);
            await Runtime.DisposeAsync().ConfigureAwait(false);
            await Z21.DisposeAsync().ConfigureAwait(false);
            Transport.Received -= OnReceived;
            if (OwnsTransport)
            {
                _ownedTransport.Dispose();
            }

            _snapshots.Dispose();
        }

        private void OnSnapshot(InterlockingRuntimeSnapshotChangedEvent snapshot)
        {
            if (snapshot.Code == "turnout.observed")
            {
                Interlocked.Increment(ref _observed);
            }

            _snapshots.Release();
        }

        private void OnReceived(object? sender, Moba.Backend.Network.UdpReceivedEventArgs args)
        {
            if (args.Buffer.Length > 4 && args.Buffer[4] == 0x43)
            {
                _turnoutInfos.Enqueue(args.Buffer);
                _snapshots.Release();
            }
        }
    }
}
