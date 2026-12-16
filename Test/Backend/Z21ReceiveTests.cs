// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using Moba.Test.Helpers;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Model;
using Moba.Backend.Network;
using Moba.Backend.Protocol;
using Moba.Backend.Service;
using Moba.Common.Events;
using Moba.Test.TestData;

using Mocks;

/// <summary>
/// Receive-side contracts of <see cref="Z21"/>: packet dispatch, connection confirmation, ordering and overload.
/// </summary>
[TestFixture]
internal sealed class Z21ReceiveTests
{
    private static readonly byte[] LocoInfoAddress3 =
    [
        0x0B, 0x00, 0x40, 0x00, 0xEF,
        0x00, 0x03, // address 3
        0x04,       // 128 speed steps
        0x8B,       // forward, raw speed 11 => speed step 10
        0x11,       // DB4: F0 and F1
        0x05        // DB5: F5 and F7
    ];

    private static readonly byte[] SystemStatePacket =
    [
        0x14, 0x00, 0x84, 0x00,
        0xE8, 0x03, // main current 1000 mA
        0x14, 0x00, // programming current 20 mA
        0xDE, 0x03, // filtered main current 990 mA
        0x23, 0x00, // temperature 35 C
        0x50, 0x46, // supply voltage 18000 mV
        0x5C, 0x44, // VCC voltage 17500 mV
        0x02,       // central state
        0x01,       // extended central state
        0x00, 0x00
    ];

    private static readonly byte[] SerialNumber0x12345678 = [0x08, 0x00, 0x10, 0x00, 0x78, 0x56, 0x34, 0x12];

    private static readonly byte[] HardwareInfo =
    [
        0x0C, 0x00, 0x1A, 0x00,
        0x01, 0x02, 0x00, 0x00, // hardware type 0x0201
        0x20, 0x01, 0x00, 0x00  // firmware 0x0120
    ];

    private static readonly int[] ExpectedLocoAddresses = [3];
    private static readonly bool[] FirstFeedbackActive = [true];
    private static readonly bool[] InactiveThenActive = [false, true];

    private static readonly byte[] LanXVersionXBus0x40 = [0x09, 0x00, 0x40, 0x00, 0x63, 0x21, 0x40, 0x00, 0x12];

    [Test]
    public async Task PacketsShorterThanTheHeader_AreDroppedBeforeTrafficLogging()
    {
        var monitor = new Z21Monitor(NullLogger<Z21Monitor>.Instance);
        var harness = new Harness(monitor);

        harness.Udp.RaiseReceived([0x03, 0x00, 0x40]);
        harness.Udp.RaiseReceived([0x04, 0x00, 0x99, 0x00]);
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(monitor.GetPackets().Single().Data, Has.Length.EqualTo(4));
            Assert.That(harness.Events, Is.Empty);
            Assert.That(harness.Z21.IsConnected, Is.False);
        }
    }

    [Test]
    public async Task FirstResponse_ConfirmsTheConnectionExactlyOnce()
    {
        var harness = new Harness();
        var connectedChanges = new List<bool>();
        harness.Z21.OnConnectedChanged += connectedChanges.Add;

        harness.Udp.RaiseReceived(Z21Packets.XBusStatusChangedAllFlags);
        harness.Udp.RaiseReceived(Z21Packets.XBusStatusChangedAllFlags);
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(harness.Z21.IsConnected, Is.True);
            Assert.That(connectedChanges, Has.Count.EqualTo(1).And.All.True);
            Assert.That(harness.Events.OfType<Z21ConnectionEstablishedEvent>().Count(), Is.EqualTo(1));
            Assert.That(harness.Events[0], Is.TypeOf<Z21ConnectionEstablishedEvent>());
        }
    }

    [Test]
    public async Task XBusStatus_PublishesEveryFlag()
    {
        var harness = new Harness();
        XBusStatus? raised = null;
        harness.Z21.OnXBusStatusChanged += status => raised = status;

        harness.Udp.RaiseReceived(Z21Packets.XBusStatusChangedAllFlags);
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        var published = harness.Events.OfType<XBusStatusChangedEvent>().Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(published.EmergencyStop, Is.True);
            Assert.That(published.TrackOff, Is.True);
            Assert.That(published.ShortCircuit, Is.True);
            Assert.That(published.Programming, Is.False);
            Assert.That(raised, Is.EqualTo(new XBusStatus(true, true, true, false)));
        }
    }

    [Test]
    public async Task MultiDatasetUdpDatagram_ProcessesAllConcatenatedDatasetsInOrder()
    {
        var harness = new Harness();
        byte[] bcStopped = [0x07, 0x00, 0x40, 0x00, 0x81, 0x00, 0x81];
        byte[] combined = [.. bcStopped, .. SystemStatePacket];

        harness.Udp.RaiseReceived(combined);
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        var xBusEvent = harness.Events.OfType<XBusStatusChangedEvent>().Single();
        var systemStateEvent = harness.Events.OfType<SystemStateChangedEvent>().Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(harness.Events.Select(@event => @event.GetType()), Is.EqualTo(new[]
            {
                typeof(Z21ConnectionEstablishedEvent),
                typeof(XBusStatusChangedEvent),
                typeof(SystemStateChangedEvent)
            }));
            Assert.That(xBusEvent.EmergencyStop, Is.True);
            Assert.That(xBusEvent.TrackOff, Is.True);
            Assert.That(systemStateEvent.CentralState, Is.EqualTo(0x02));
            Assert.That(harness.Z21.CurrentSystemState.IsTrackPowerOn, Is.False);
        }
    }

    [Test]
    public async Task ShortCircuitAndTrackPowerOffBroadcasts_PreserveUnrelatedFlags()
    {
        var harness = new Harness();
        byte[] trackOn = [0x07, 0x00, 0x40, 0x00, 0x61, 0x01, 0x60];
        byte[] shortCircuit = [0x07, 0x00, 0x40, 0x00, 0x61, 0x08, 0x69];
        byte[] trackOff = [0x07, 0x00, 0x40, 0x00, 0x61, 0x00, 0x61];

        harness.Udp.RaiseReceived(trackOn);
        harness.Udp.RaiseReceived(shortCircuit);
        harness.Udp.RaiseReceived(trackOff);
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        var statuses = harness.Events.OfType<XBusStatusChangedEvent>()
            .Select(s => (s.EmergencyStop, s.TrackOff, s.ShortCircuit, s.Programming))
            .ToArray();
        Assert.That(statuses, Is.EqualTo(new[]
        {
            (false, false, false, false),
            (false, true, true, false),
            (false, true, true, false)
        }));
    }

    [TestCase(new byte[] { 0x03, 0x00, 0x10, 0x00, 0x01, 0x02, 0x03, 0x04 }, TestName = "{m}(datalen_below_4)")]
    [TestCase(new byte[] { 0x0A, 0x00, 0x10, 0x00, 0x12, 0x34, 0x56, 0x78 }, TestName = "{m}(datalen_exceeding_datagram)")]
    public async Task InvalidDatasetLength_IsRejectedBeforeConnectionConfirmation(byte[] frame)
    {
        var harness = new Harness();

        harness.Udp.RaiseReceived(frame);
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(harness.Z21.IsConnected, Is.False);
            Assert.That(harness.Events, Is.Empty);
        }
    }

    [Test]
    public async Task Reconnect_ClearsXBusStatusCache()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var statuses = new List<XBusStatusChangedEvent>();
        var session1Delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        eventBus.Subscribe<XBusStatusChangedEvent>(e =>
        {
            statuses.Add(e);
            session1Delivered.TrySetResult();
        });

        var udp = new LateStopUdpWrapper();
        await using var z21 = TestRuntimes.CreateZ21(udp, eventBus);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        udp.RaiseReceived([0x07, 0x00, 0x40, 0x00, 0x61, 0x01, 0x60]); // TrackPowerOn on session 1
        await session1Delivered.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        // Even if the old transport delivers a late TrackPowerOn inside StopAsync(), the new session must not inherit TrackOff=false.
        udp.LatePacketOnStop = [0x07, 0x00, 0x40, 0x00, 0x61, 0x01, 0x60];
        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);

        // First packet of session 2 is 81 00 81 (emergency stop); must not inherit TrackOff=false from session 1.
        udp.RaiseReceived([0x07, 0x00, 0x40, 0x00, 0x81, 0x00, 0x81]);
        await z21.DisposeAsync().ConfigureAwait(false);

        Assert.That(statuses.Select(s => (s.EmergencyStop, s.TrackOff, s.ShortCircuit, s.Programming)).ToArray()[^1],
            Is.EqualTo((true, true, false, false)));
    }

    private sealed class LateStopUdpWrapper : Moba.Backend.Network.IUdpClientWrapper
    {
        public event EventHandler<Moba.Backend.Network.UdpReceivedEventArgs>? Received;
        public bool IsConnected { get; private set; }
        public byte[]? LatePacketOnStop { get; set; }

        public async Task ConnectAsync(System.Net.IPAddress address, int port, CancellationToken cancellationToken = default)
        {
            if (IsConnected)
            {
                await StopAsync().ConfigureAwait(false);
            }

            IsConnected = true;
        }

        public Task SendAsync(byte[] data, CancellationToken cancellationToken = default, int maxRetries = 3) => Task.CompletedTask;

        public Task StopAsync()
        {
            if (LatePacketOnStop is { } packet)
            {
                Received?.Invoke(this, new Moba.Backend.Network.UdpReceivedEventArgs(packet, new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 21105)));
            }

            IsConnected = false;
            return Task.CompletedTask;
        }

        public void RaiseReceived(byte[] data) => Received?.Invoke(this, new Moba.Backend.Network.UdpReceivedEventArgs(data, new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 21105)));
        public void Dispose() { }
    }

    [Test]
    public async Task Reconnect_DropsDelayedOldCallbackPausedInPacketLoggedFromUpdatingStatusCache()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var monitor = new Z21Monitor(NullLogger<Z21Monitor>.Instance);
        var statuses = new List<XBusStatusChangedEvent>();
        eventBus.Subscribe<XBusStatusChangedEvent>(statuses.Add);

        var udp = new FakeUdpClientWrapper();
        await using var z21 = TestRuntimes.CreateZ21(udp, eventBus, trafficMonitor: monitor);
        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);

        using var enteredPacketLogged = new ManualResetEventSlim();
        using var releasePacketLogged = new ManualResetEventSlim();
        var blockFirst = 1;
        monitor.PacketLogged += (_, _) =>
        {
            if (Interlocked.Exchange(ref blockFirst, 0) == 1)
            {
                enteredPacketLogged.Set();
                releasePacketLogged.Wait(TimeSpan.FromSeconds(5));
            }
        };

        var delayedOldCallback = Task.Run(() =>
            udp.RaiseReceived([0x07, 0x00, 0x40, 0x00, 0x61, 0x01, 0x60]));
        Assert.That(enteredPacketLogged.Wait(TimeSpan.FromSeconds(5)), Is.True);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);

        releasePacketLogged.Set();
        await delayedOldCallback.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        udp.RaiseReceived([0x07, 0x00, 0x40, 0x00, 0x81, 0x00, 0x81]);
        await z21.DisposeAsync().ConfigureAwait(false);

        Assert.That(statuses.Select(s => (s.EmergencyStop, s.TrackOff, s.ShortCircuit, s.Programming)), Is.EqualTo(new[]
        {
            (true, true, false, false)
        }));
    }

    [Test]
    public async Task Reconnect_DropsStaleTransportSessionPacketDeliveredAfterReconnectCompletes()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var statuses = new List<XBusStatusChangedEvent>();
        eventBus.Subscribe<XBusStatusChangedEvent>(statuses.Add);

        var udp = new StaleSessionDeliveryUdpWrapper();
        await using var z21 = TestRuntimes.CreateZ21(udp, eventBus);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        var staleSessionArgs = udp.CapturePacketForCurrentSession([0x07, 0x00, 0x40, 0x00, 0x61, 0x01, 0x60]);

        // Reconnect advances the transport session id.
        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);

        // Delayed delivery from the prior transport session must be dropped even though it arrives after ConnectAsync.
        udp.Deliver(staleSessionArgs);
        var connectedAfterStale = z21.IsConnected;

        // First packet of session 2 (81 00 81) must still see TrackOff=true.
        udp.Deliver(udp.CapturePacketForCurrentSession([0x07, 0x00, 0x40, 0x00, 0x81, 0x00, 0x81]));
        await z21.DisposeAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(connectedAfterStale, Is.False);
            Assert.That(statuses.Select(s => (s.EmergencyStop, s.TrackOff, s.ShortCircuit, s.Programming)), Is.EqualTo(new[]
            {
                (true, true, false, false)
            }));
        }
    }

    private sealed class StaleSessionDeliveryUdpWrapper : Moba.Backend.Network.IUdpClientWrapper
    {
        private long _sessionId;
        public event EventHandler<Moba.Backend.Network.UdpReceivedEventArgs>? Received;
        public bool IsConnected { get; private set; }

        public Task ConnectAsync(System.Net.IPAddress address, int port, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _sessionId);
            IsConnected = true;
            return Task.CompletedTask;
        }

        public Task SendAsync(byte[] data, CancellationToken cancellationToken = default, int maxRetries = 3) => Task.CompletedTask;

        public Task StopAsync()
        {
            Interlocked.Increment(ref _sessionId);
            IsConnected = false;
            return Task.CompletedTask;
        }

        public Moba.Backend.Network.UdpReceivedEventArgs CapturePacketForCurrentSession(byte[] data)
        {
            var captured = Volatile.Read(ref _sessionId);
            return new Moba.Backend.Network.UdpReceivedEventArgs(
                data,
                new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 21105),
                () => Volatile.Read(ref _sessionId) == captured);
        }

        public void Deliver(Moba.Backend.Network.UdpReceivedEventArgs args) => Received?.Invoke(this, args);
        public void Dispose() { }
    }

    [Test]
    public async Task RecoverConnectionAsync_WhileDisconnectAsyncStopsUdp_SerializesAfterDisconnect()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var statuses = new List<XBusStatusChangedEvent>();
        var firstStatusPublished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        eventBus.Subscribe<XBusStatusChangedEvent>(e =>
        {
            statuses.Add(e);
            firstStatusPublished.TrySetResult();
        });

        var udp = new PausingStopUdpWrapper();
        await using var z21 = TestRuntimes.CreateZ21(udp, eventBus);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        udp.RaiseReceived([0x07, 0x00, 0x40, 0x00, 0x61, 0x00, 0x61]);
        await firstStatusPublished.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        Assert.That(z21.IsConnected, Is.True);

        var disconnectTask = z21.DisconnectAsync();
        await udp.StopStarted.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        var recoverTask = z21.RecoverConnectionAsync(System.Net.IPAddress.Loopback);
        udp.ReleaseStop();

        await Task.WhenAll(disconnectTask, recoverTask).ConfigureAwait(false);

        udp.RaiseReceived([0x07, 0x00, 0x40, 0x00, 0x61, 0x01, 0x60]);
        await z21.DisposeAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(udp.IsConnected, Is.True);
            Assert.That(z21.IsConnected, Is.True);
            Assert.That(statuses.Select(s => (s.EmergencyStop, s.TrackOff, s.ShortCircuit, s.Programming)), Is.EqualTo(new[]
            {
                (false, true, false, false),
                (false, false, false, false)
            }));
        }
    }

    private sealed class PausingStopUdpWrapper : Moba.Backend.Network.IUdpClientWrapper
    {
        private readonly TaskCompletionSource _stopStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseStop = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public event EventHandler<Moba.Backend.Network.UdpReceivedEventArgs>? Received;
        public bool IsConnected { get; private set; }
        public Task StopStarted => _stopStarted.Task;

        public Task ConnectAsync(System.Net.IPAddress address, int port, CancellationToken cancellationToken = default)
        {
            IsConnected = true;
            return Task.CompletedTask;
        }

        public Task SendAsync(byte[] data, CancellationToken cancellationToken = default, int maxRetries = 3) => Task.CompletedTask;

        public async Task StopAsync()
        {
            _stopStarted.TrySetResult();
            await _releaseStop.Task.ConfigureAwait(false);
            IsConnected = false;
        }

        public void ReleaseStop() => _releaseStop.TrySetResult();
        public void RaiseReceived(byte[] data) => Received?.Invoke(this, new Moba.Backend.Network.UdpReceivedEventArgs(data, new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 21105)));
        public void Dispose() { }
    }

    [Test]
    public async Task TruncatedRBusPacket_DoesNotClearActiveFeedbackInput()
    {
        var harness = new Harness();

        harness.Udp.RaiseReceived(RBusGroup0(0x01));
        harness.Udp.RaiseReceived([0x05, 0x00, 0x80, 0x00, 0x00]);
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        var changes = harness.Events.OfType<FeedbackStateChangedEvent>().ToArray();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(changes, Has.Length.EqualTo(1));
            Assert.That(changes[0].InPort, Is.EqualTo(1));
            Assert.That(changes[0].IsActive, Is.True);
        }
    }

    [Test]
    public async Task SlowStatusSubscriber_DoesNotDeliverStaleStatusToLaterSubscriberAfterReconnect()
    {
        var harness = new Harness();
        var secondSubscriberReceived = false;
        var subscriber1Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSubscriber1 = new ManualResetEventSlim();

        harness.Z21.OnXBusStatusChanged += _ =>
        {
            if (subscriber1Entered.TrySetResult())
            {
                Assert.That(releaseSubscriber1.Wait(TimeSpan.FromSeconds(5)), Is.True);
            }
        };
        harness.Z21.OnXBusStatusChanged += _ => secondSubscriberReceived = true;

        var oldDelivery = Task.Run(() => harness.Udp.RaiseReceived([0x07, 0x00, 0x40, 0x00, 0x61, 0x00, 0x61]));
        await subscriber1Entered.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        await harness.Z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        releaseSubscriber1.Set();
        await oldDelivery.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        Assert.That(secondSubscriberReceived, Is.False);
    }

    [Test]
    public async Task ConnectAsync_ClearsPreviousRBusFeedbackStateForNextCentral()
    {
        var harness = new Harness();
        await harness.Z21.ConnectAsync(System.Net.IPAddress.Parse("192.168.0.111")).ConfigureAwait(false);
        harness.Udp.RaiseReceived(RBusGroup0(0x01));

        await harness.Z21.ConnectAsync(System.Net.IPAddress.Parse("192.168.0.112")).ConfigureAwait(false);
        harness.Udp.RaiseReceived(RBusGroup0(0x01));
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        Assert.That(harness.Events.OfType<FeedbackReceivedEvent>().ToArray(), Has.Length.EqualTo(2));
    }

    [Test]
    public async Task ConnectAsync_ToSameEndpoint_PreservesOccupiedRBusInput()
    {
        var harness = new Harness();
        var endpoint = System.Net.IPAddress.Parse("192.168.0.111");
        var receivedCount = 0;
        harness.Z21.Received += _ => Interlocked.Increment(ref receivedCount);

        await harness.Z21.ConnectAsync(endpoint).ConfigureAwait(false);
        harness.Udp.RaiseReceived(RBusGroup0(0x01));

        await harness.Z21.ConnectAsync(endpoint).ConfigureAwait(false);
        harness.Udp.RaiseReceived(RBusGroup0(0x01));
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(receivedCount, Is.EqualTo(1));
            Assert.That(harness.Events.OfType<FeedbackReceivedEvent>().ToArray(), Has.Length.EqualTo(1));
            Assert.That(
                harness.Events.OfType<FeedbackStateChangedEvent>().Select(e => (e.InPort, e.IsActive)).ToArray(),
                Is.EqualTo(new[] { (1, true), (1, true) }));
        }
    }

    [Test]
    public async Task ConnectAsync_WhenHandshakeFails_StopsUdpWrapperCleanly()
    {
        var udp = new FakeUdpClientWrapper { SendFailuresRemaining = 1 };
        await using var z21 = TestRuntimes.CreateZ21(udp, new EventBus(NullLogger<EventBus>.Instance));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            z21.ConnectAsync(System.Net.IPAddress.Loopback)).ConfigureAwait(false);

        Assert.That(udp.IsConnected, Is.False);
    }

    [Test]
    public async Task ConnectAsync_WhenHandshakeFailsAfterInitialStatusResponse_PublishesDisconnectedFalse()
    {
        var udp = new FailingSecondSendUdpWrapper();
        await using var z21 = TestRuntimes.CreateZ21(udp, new EventBus(NullLogger<EventBus>.Instance));
        var connectionStates = new List<bool>();
        z21.OnConnectedChanged += connectionStates.Add;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            z21.ConnectAsync(System.Net.IPAddress.Loopback)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(udp.IsConnected, Is.False);
            Assert.That(z21.IsConnected, Is.False);
            Assert.That(connectionStates, Is.EqualTo(new[] { true, false }));
        }
    }

    [Test]
    public async Task SendCommandAsync_QueuedBeforeConnectToReplacementStation_NeverSendsToReplacement()
    {
        var monitor = new Z21Monitor(NullLogger<Z21Monitor>.Instance);
        var logEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseLog = new ManualResetEventSlim();
        byte[] commandForA = [0x06, 0x00, 0x40, 0x00, 0x80, 0x80];
        byte[] queuedDuringSwapCommand = [0x07, 0x00, 0x40, 0x00, 0x21, 0x80, 0xA1];
        monitor.PacketLogged += (_, packet) =>
        {
            if (packet.IsSent && packet.Data.SequenceEqual(commandForA))
            {
                logEntered.TrySetResult();
                Assert.That(releaseLog.Wait(TimeSpan.FromSeconds(5)), Is.True);
            }
        };

        var udp = new BlockingFirstSendUdpWrapper();
        await using var z21 = TestRuntimes.CreateZ21(udp, new EventBus(NullLogger<EventBus>.Instance), trafficMonitor: monitor);
        await z21.ConnectAsync(System.Net.IPAddress.Parse("192.168.0.111")).ConfigureAwait(false);

        var sendToAPausedInLog = Task.Run(() => z21.SendCommandAsync(commandForA));
        await logEntered.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        udp.BlockNextConnect = true;
        var reconnectToB = Task.Run(() => z21.ConnectAsync(System.Net.IPAddress.Parse("192.168.0.112")));
        Assert.That(
            SpinWait.SpinUntil(() => z21.SendLockWaiterCountForTest == 1, TimeSpan.FromSeconds(5)),
            Is.True,
            "ConnectAsync must contend on _sendLock while active SendAsync logs.");

        releaseLog.Set();
        await sendToAPausedInLog.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        await udp.BlockedConnectEntered.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        // Start a second SendAsync WHILE ConnectAsync is paused mid-UDP-connect for station B.
        // Because _sendSessionEpoch only advances after UDP connect completes, this send must reject cleanly.
        var queuedDuringConnect = Task.Run(() => z21.SendCommandAsync(queuedDuringSwapCommand));
        Assert.That(
            SpinWait.SpinUntil(() => z21.SendLockWaiterCountForTest == 1, TimeSpan.FromSeconds(5)),
            Is.True,
            "SendAsync started during station B UDP connect must contend on _sendLock.");
        Assert.That(reconnectToB.IsCompleted, Is.False);

        udp.ReleaseBlockedConnect();
        await reconnectToB.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        await Assert.ThrowsAsync<Moba.Backend.Network.UdpNotConnectedException>(() => queuedDuringConnect.WaitAsync(TimeSpan.FromSeconds(5))).ConfigureAwait(false);

        var sentToB = udp.SentToEndpoints
            .Where(entry => entry.Address.Equals(System.Net.IPAddress.Parse("192.168.0.112")))
            .Select(entry => entry.Payload)
            .ToArray();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(sentToB, Does.Not.Contain(commandForA));
            Assert.That(sentToB, Does.Not.Contain(queuedDuringSwapCommand));
        }
    }

    [Test]
    public async Task ConnectAsync_ToDifferentCentralAfterPreConfirmRBus_EmitsConnectionLostEventAndResetsCurrentSystemState()
    {
        var harness = new Harness();
        await harness.Z21.ConnectAsync(System.Net.IPAddress.Parse("192.168.0.111")).ConfigureAwait(false);
        harness.Udp.RaiseReceived(SystemStatePacket);
        Assert.That(harness.Z21.CurrentSystemState.MainCurrent, Is.EqualTo(1000));

        await harness.Z21.DisconnectAsync().ConfigureAwait(false);

        // Pre-confirmation R-Bus packet on session 2 (before IsConnected becomes true)
        await harness.Z21.ConnectAsync(System.Net.IPAddress.Parse("192.168.0.111")).ConfigureAwait(false);
        harness.Udp.RaiseReceived(RBusGroup0(0x01));
        Assert.That(harness.Z21.IsConnected, Is.False);

        // Replace with central B: must emit Z21ConnectionLostEvent for Interlocking cleanup and clear CurrentSystemState
        await harness.Z21.ConnectAsync(System.Net.IPAddress.Parse("192.168.0.112")).ConfigureAwait(false);
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(harness.Z21.CurrentSystemState.MainCurrent, Is.Zero);
            Assert.That(harness.Z21.CurrentSystemState.IsTrackPowerOn, Is.False);
            Assert.That(harness.Events.OfType<Z21ConnectionLostEvent>().ToArray(), Has.Length.EqualTo(2));
        }
    }

    [Test]
    public async Task ConnectAsync_ToDifferentCentralWhenPipelineFull_StillDeliversZ21ConnectionLostEvent()
    {
        using var releaseSubscriber = new ManualResetEventSlim();
        var subscriberEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness(blockFirstFeedback: () =>
        {
            subscriberEntered.TrySetResult();
            releaseSubscriber.Wait(TimeSpan.FromSeconds(10));
        });

        await harness.Z21.ConnectAsync(System.Net.IPAddress.Parse("192.168.0.111")).ConfigureAwait(false);
        harness.Udp.RaiseReceived(RBusGroup0(0x01));
        await subscriberEntered.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        for (var i = 0; i < 600; i++)
        {
            harness.Udp.RaiseReceived(RBusGroup0(0x00));
            harness.Udp.RaiseReceived(RBusGroup0(0x01));
        }

        Assert.That(harness.Z21.EventPipelineSnapshot.QueueDepth, Is.EqualTo(Z21EventPipeline.DefaultCapacity));

        await harness.Z21.ConnectAsync(System.Net.IPAddress.Parse("192.168.0.112")).ConfigureAwait(false);
        releaseSubscriber.Set();
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(harness.Events.OfType<Z21ConnectionLostEvent>().ToArray(), Has.Length.EqualTo(1));
            Assert.That(harness.Events.Last(), Is.TypeOf<Z21ConnectionLostEvent>());
        }
    }

    [Test]
    public async Task TurnoutInfo_QueuedBeforeSwitchToSecondCentral_IsDroppedBeforePublishing()
    {
        using var releaseSubscriber = new ManualResetEventSlim();
        var subscriberEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness(blockFirstFeedback: () =>
        {
            subscriberEntered.TrySetResult();
            releaseSubscriber.Wait(TimeSpan.FromSeconds(10));
        });

        await harness.Z21.ConnectAsync(System.Net.IPAddress.Parse("192.168.0.111")).ConfigureAwait(false);
        harness.Udp.RaiseReceived(RBusGroup0(0x01));
        await subscriberEntered.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        // Queue turnout info from central A while the pipeline consumer is stalled.
        byte[] turnoutInfoA = [0x09, 0x00, 0x40, 0x00, 0x43, 0x00, 0x04, 0x02, 0x45];
        harness.Udp.RaiseReceived(turnoutInfoA);

        // Switch to central B before the queued turnout event from A is published.
        await harness.Z21.ConnectAsync(System.Net.IPAddress.Parse("192.168.0.112")).ConfigureAwait(false);
        releaseSubscriber.Set();
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        Assert.That(harness.Events.OfType<TurnoutInfoChangedEvent>().ToArray(), Is.Empty);
    }

    [Test]
    public async Task ConnectAsync_FailedSwitchToSecondEndpoint_PreservesPhysicalRBusCacheOnReturnToFirst()
    {
        var udp = new BlockingFirstSendUdpWrapper();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var feedbackReceivedEvents = new List<FeedbackReceivedEvent>();
        eventBus.Subscribe<FeedbackReceivedEvent>(feedbackReceivedEvents.Add);

        await using var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        var endpointA = System.Net.IPAddress.Parse("192.168.0.111");
        var endpointB = System.Net.IPAddress.Parse("192.168.0.112");

        await z21.ConnectAsync(endpointA).ConfigureAwait(false);
        udp.RaiseReceived(RBusGroup0(0x01));

        // Simulate handshake failure AFTER UDP connect succeeded on B.
        udp.FailNextSend = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => z21.ConnectAsync(endpointB)).ConfigureAwait(false);

        await z21.ConnectAsync(endpointA).ConfigureAwait(false);
        udp.RaiseReceived(RBusGroup0(0x01));
        await z21.DisposeAsync().ConfigureAwait(false);

        Assert.That(feedbackReceivedEvents, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task ConnectAsync_SilentSwitchToSecondEndpoint_PreservesPhysicalRBusCacheOnReturnToFirst()
    {
        var harness = new Harness();
        var endpointA = System.Net.IPAddress.Parse("192.168.0.111");
        var endpointB = System.Net.IPAddress.Parse("192.168.0.112");

        await harness.Z21.ConnectAsync(endpointA).ConfigureAwait(false);
        harness.Udp.RaiseReceived(RBusGroup0(0x01));

        // Silent target B: UDP connect and startup sends succeed locally without any reply from B.
        await harness.Z21.ConnectAsync(endpointB).ConfigureAwait(false);

        await harness.Z21.ConnectAsync(endpointA).ConfigureAwait(false);
        harness.Udp.RaiseReceived(RBusGroup0(0x01));
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        Assert.That(harness.Events.OfType<FeedbackReceivedEvent>().ToArray(), Has.Length.EqualTo(1));
    }

    [Test]
    public async Task ConnectAsync_SwitchBetweenDefaultAndAlternativePortOnSameIp_PreservesPhysicalRBusCache()
    {
        var harness = new Harness();
        var endpoint = System.Net.IPAddress.Parse("192.168.0.111");

        await harness.Z21.ConnectAsync(endpoint, Z21Protocol.DefaultPort).ConfigureAwait(false);
        harness.Udp.RaiseReceived(RBusGroup0(0x01));

        await harness.Z21.ConnectAsync(endpoint, Z21Protocol.AlternativePort).ConfigureAwait(false);
        harness.Udp.RaiseReceived(RBusGroup0(0x01));
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        Assert.That(harness.Events.OfType<FeedbackReceivedEvent>().ToArray(), Has.Length.EqualTo(1));
    }

    [Test]
    public async Task ConnectAsync_ToSameEndpoint_PublishesSteadyInactivePortOnceForInterlocking()
    {
        var harness = new Harness();
        var endpoint = System.Net.IPAddress.Parse("192.168.0.111");

        await harness.Z21.ConnectAsync(endpoint).ConfigureAwait(false);
        harness.Udp.RaiseReceived(RBusGroup0(0x01));
        harness.Udp.RaiseReceived(RBusGroup0(0x00));
        await harness.Z21.DisconnectAsync().ConfigureAwait(false);

        await harness.Z21.ConnectAsync(endpoint).ConfigureAwait(false);
        harness.Udp.RaiseReceived(RBusGroup0(0x00));
        harness.Udp.RaiseReceived(RBusGroup0(0x00));
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        Assert.That(
            harness.Events.OfType<FeedbackStateChangedEvent>().Select(e => (e.InPort, e.IsActive)).ToArray(),
            Is.EqualTo(new[] { (1, true), (1, false), (1, false) }));
    }

    [Test]
    public async Task RBus_RetriesRejectedReleaseAfterQueueSaturationClears()
    {
        using var releaseSubscriber = new ManualResetEventSlim();
        var subscriberEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness(blockFirstFeedback: () =>
        {
            subscriberEntered.TrySetResult();
            releaseSubscriber.Wait(TimeSpan.FromSeconds(10));
        });

        harness.Udp.RaiseReceived(RBusGroup0(0x01));
        await subscriberEntered.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        for (var i = 0; i < 600; i++)
        {
            harness.Udp.RaiseReceived(RBusGroup0(0x00));
            harness.Udp.RaiseReceived(RBusGroup0(0x01));
        }

        // Queue is saturated; this release is rejected while physical state moves to inactive.
        harness.Udp.RaiseReceived(RBusGroup0(0x00));

        releaseSubscriber.Set();
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (harness.Z21.EventPipelineSnapshot.QueueDepth > 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10).ConfigureAwait(false);
        }

        // Next identical inactive frame must retry the rejected release for session subscribers.
        harness.Udp.RaiseReceived(RBusGroup0(0x00));
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        Assert.That(harness.Events.OfType<FeedbackStateChangedEvent>().Last().IsActive, Is.False);
    }

    [Test]
    public async Task DisposeAsync_CancelsQueuedSendWaitingOnLock()
    {
        var udp = new BlockingFirstSendUdpWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, new EventBus(NullLogger<EventBus>.Instance));
        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);

        udp.BlockNextSend = true;
        var inFlight = z21.SendCommandAsync([0x04, 0x00, 0x10, 0x00]);
        await udp.BlockedSendEntered.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        var queued = z21.SendCommandAsync([0x06, 0x00, 0x40, 0x00, 0x80, 0x80]);
        var disposeTask = z21.DisposeAsync().AsTask();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => queued.WaitAsync(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        udp.ReleaseBlockedSend();
        await Task.WhenAll(inFlight, disposeTask).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
    }

    [Test]
    public async Task DisposeAsync_CancelsUdpSendRetryBackoffWithoutAdditionalRetry()
    {
        var udp = new RetryBackoffUdpWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, new EventBus(NullLogger<EventBus>.Instance));
        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        udp.ArmBackoff = true;

        var sendTask = z21.SendCommandAsync([0x06, 0x00, 0x40, 0x00, 0x80, 0x80]);
        await udp.EnteredBackoff.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        await z21.DisposeAsync().ConfigureAwait(false);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => sendTask.WaitAsync(TimeSpan.FromSeconds(5))).ConfigureAwait(false);

        Assert.That(udp.SendAttempts, Is.EqualTo(1));
    }

    private sealed class RetryBackoffUdpWrapper : Moba.Backend.Network.IUdpClientWrapper
    {
        private readonly TaskCompletionSource _enteredBackoff = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public event EventHandler<Moba.Backend.Network.UdpReceivedEventArgs>? Received
        {
            add { }
            remove { }
        }

        public bool IsConnected { get; private set; }
        public bool ArmBackoff { get; set; }
        public int SendAttempts { get; private set; }
        public Task EnteredBackoff => _enteredBackoff.Task;

        public Task ConnectAsync(System.Net.IPAddress address, int port = 21105, CancellationToken cancellationToken = default)
        {
            IsConnected = true;
            return Task.CompletedTask;
        }

        public async Task SendAsync(byte[] data, CancellationToken cancellationToken = default, int maxRetries = 3)
        {
            if (!ArmBackoff)
            {
                return;
            }

            for (var attempt = 0; attempt <= maxRetries; attempt++)
            {
                SendAttempts++;
                _enteredBackoff.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }
        }

        public Task StopAsync()
        {
            IsConnected = false;
            return Task.CompletedTask;
        }

        public void Dispose() { }
    }

    [Test]
    public async Task SystemState_AfterStopAndPowerOff_ReconcilesMergeCacheForSubsequentDiscreteBroadcast()
    {
        var harness = new Harness();
        byte[] bcStopped = [0x07, 0x00, 0x40, 0x00, 0x81, 0x00, 0x81];
        byte[] powerOff = [0x07, 0x00, 0x40, 0x00, 0x61, 0x00, 0x61];
        byte[] programmingMode = [0x07, 0x00, 0x40, 0x00, 0x61, 0x02, 0x63];

        harness.Udp.RaiseReceived(bcStopped);
        harness.Udp.RaiseReceived(powerOff);
        harness.Udp.RaiseReceived(SystemStatePacket); // CentralState = 0x02 reconciles EmergencyStop back to false
        harness.Udp.RaiseReceived(programmingMode);
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        var lastStatus = harness.Events.OfType<XBusStatusChangedEvent>().Last();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(lastStatus.EmergencyStop, Is.False);
            Assert.That(lastStatus.TrackOff, Is.True);
            Assert.That(lastStatus.ShortCircuit, Is.False);
            Assert.That(lastStatus.Programming, Is.True);
        }
    }

    private sealed class FailingSecondSendUdpWrapper : Moba.Backend.Network.IUdpClientWrapper
    {
        private int _sendCount;
        public event EventHandler<Moba.Backend.Network.UdpReceivedEventArgs>? Received;
        public bool IsConnected { get; private set; }

        public Task ConnectAsync(System.Net.IPAddress address, int port, CancellationToken cancellationToken = default)
        {
            IsConnected = true;
            return Task.CompletedTask;
        }

        public Task SendAsync(byte[] data, CancellationToken cancellationToken = default, int maxRetries = 3)
        {
            if (Interlocked.Increment(ref _sendCount) == 1)
            {
                Received?.Invoke(this, new Moba.Backend.Network.UdpReceivedEventArgs(
                    SystemStatePacket,
                    new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 21105)));
                return Task.CompletedTask;
            }

            throw new InvalidOperationException("Simulated handshake failure");
        }

        public Task StopAsync()
        {
            IsConnected = false;
            return Task.CompletedTask;
        }

        public void Dispose() { }
    }

    private sealed class BlockingFirstSendUdpWrapper : Moba.Backend.Network.IUdpClientWrapper
    {
        private readonly TaskCompletionSource _blockedSendEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseBlockedSend = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _blockedConnectEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseBlockedConnect = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private System.Net.IPAddress _currentAddress = System.Net.IPAddress.Loopback;

        public event EventHandler<Moba.Backend.Network.UdpReceivedEventArgs>? Received;

        public bool IsConnected { get; private set; }
        public bool BlockNextSend { get; set; }
        public bool BlockNextConnect { get; set; }
        public bool FailNextSend { get; set; }
        public Task BlockedSendEntered => _blockedSendEntered.Task;
        public Task BlockedConnectEntered => _blockedConnectEntered.Task;
        public List<(System.Net.IPAddress Address, byte[] Payload)> SentToEndpoints { get; } = [];

        public async Task ConnectAsync(System.Net.IPAddress address, int port, CancellationToken cancellationToken = default)
        {
            if (BlockNextConnect)
            {
                BlockNextConnect = false;
                _blockedConnectEntered.TrySetResult();
                await _releaseBlockedConnect.Task.ConfigureAwait(false);
            }

            _currentAddress = address;
            IsConnected = true;
        }

        public async Task SendAsync(byte[] data, CancellationToken cancellationToken = default, int maxRetries = 3)
        {
            if (FailNextSend)
            {
                FailNextSend = false;
                throw new InvalidOperationException("Simulated UDP send failure");
            }
            if (BlockNextSend)
            {
                BlockNextSend = false;
                _blockedSendEntered.TrySetResult();
                await _releaseBlockedSend.Task.ConfigureAwait(false);
            }

            SentToEndpoints.Add((_currentAddress, data));
        }

        public Task StopAsync()
        {
            IsConnected = false;
            return Task.CompletedTask;
        }

        public void RaiseReceived(byte[] data) => Received?.Invoke(this, new Moba.Backend.Network.UdpReceivedEventArgs(data, new System.Net.IPEndPoint(_currentAddress, 21105)));
        public void ReleaseBlockedSend() => _releaseBlockedSend.TrySetResult();
        public void ReleaseBlockedConnect() => _releaseBlockedConnect.TrySetResult();
        public void Dispose() { }
    }

    [Test]
    public async Task ConnectAsync_PreservesStatusReceivedWhileUdpConnectCompletes()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var events = new List<IEvent>();
        var statuses = new List<XBusStatusChangedEvent>();
        eventBus.Subscribe<Z21ConnectionEstablishedEvent>(events.Add);
        eventBus.Subscribe<XBusStatusChangedEvent>(e =>
        {
            events.Add(e);
            statuses.Add(e);
        });

        var udp = new ReceiveDuringConnectUdpWrapper();
        await using var z21 = TestRuntimes.CreateZ21(udp, eventBus);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        udp.RaiseReceived([0x07, 0x00, 0x40, 0x00, 0x81, 0x00, 0x81]);
        await z21.DisposeAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(events[0], Is.TypeOf<Z21ConnectionEstablishedEvent>());
            Assert.That(statuses.Select(s => (s.EmergencyStop, s.TrackOff, s.ShortCircuit, s.Programming)), Is.EqualTo(new[]
            {
                (false, false, false, false),
                (true, false, false, false)
            }));
        }
    }

    private sealed class ReceiveDuringConnectUdpWrapper : Moba.Backend.Network.IUdpClientWrapper
    {
        public event EventHandler<Moba.Backend.Network.UdpReceivedEventArgs>? Received;
        public bool IsConnected { get; private set; }

        public Task ConnectAsync(System.Net.IPAddress address, int port, CancellationToken cancellationToken = default)
        {
            IsConnected = true;
            Received?.Invoke(this, new Moba.Backend.Network.UdpReceivedEventArgs(
                [0x07, 0x00, 0x40, 0x00, 0x61, 0x01, 0x60],
                new System.Net.IPEndPoint(address, port)));
            return Task.CompletedTask;
        }

        public Task SendAsync(byte[] data, CancellationToken cancellationToken = default, int maxRetries = 3) => Task.CompletedTask;
        public Task StopAsync() { IsConnected = false; return Task.CompletedTask; }
        public void RaiseReceived(byte[] data) => Received?.Invoke(this, new Moba.Backend.Network.UdpReceivedEventArgs(data, new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 21105)));
        public void Dispose() { }
    }

    [Test]
    public async Task DiscreteBroadcasts_PreserveUnrelatedFlagsFromPriorStatus()
    {
        var harness = new Harness();
        byte[] trackOff = [0x07, 0x00, 0x40, 0x00, 0x61, 0x00, 0x61];
        byte[] bcStopped = [0x07, 0x00, 0x40, 0x00, 0x81, 0x00, 0x81];
        byte[] programming = [0x07, 0x00, 0x40, 0x00, 0x61, 0x02, 0x63];

        harness.Udp.RaiseReceived(trackOff);
        harness.Udp.RaiseReceived(bcStopped);
        harness.Udp.RaiseReceived(programming);
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        var statuses = harness.Events.OfType<XBusStatusChangedEvent>()
            .Select(s => (s.EmergencyStop, s.TrackOff, s.ShortCircuit, s.Programming))
            .ToArray();
        Assert.That(statuses, Is.EqualTo(new[]
        {
            (false, true, false, false),
            (true, true, false, false),
            (true, true, false, true)
        }));
    }

    [Test]
    public async Task LocoInfo_PublishesDecodedStateAndConfirmsConnection()
    {
        var harness = new Harness();
        var raised = new List<LocoInfo>();
        harness.Z21.OnLocoInfoChanged += raised.Add;

        harness.Udp.RaiseReceived(LocoInfoAddress3);
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        var published = harness.Events.OfType<LocomotiveInfoChangedEvent>().Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(harness.Z21.IsConnected, Is.True);
            Assert.That(raised.Select(info => info.Address), Is.EqualTo(ExpectedLocoAddresses));
            Assert.That(published.Address, Is.EqualTo(3));
            Assert.That(published.Speed, Is.EqualTo(10));
            Assert.That(published.IsForward, Is.True);
            Assert.That(published.IsF0On, Is.True);
            Assert.That(published.IsF1On, Is.True);
            Assert.That(published.IsF2On, Is.False);
            Assert.That(published.IsF5On, Is.True);
            Assert.That(published.IsF6On, Is.False);
            Assert.That(published.IsF7On, Is.True);
        }
    }

    [Test]
    public async Task TruncatedLocoInfo_IsIgnored()
    {
        var harness = new Harness();

        harness.Udp.RaiseReceived(LocoInfoAddress3[..10]);
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(harness.Events, Is.Empty);
            Assert.That(harness.Z21.IsConnected, Is.False);
        }
    }

    [Test]
    public async Task SystemState_PublishesMeasurementsAndUpdatesCurrentState()
    {
        var harness = new Harness();
        SystemState? raised = null;
        harness.Z21.OnSystemStateChanged += state => raised = state;

        harness.Udp.RaiseReceived(SystemStatePacket);
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        var published = harness.Events.OfType<SystemStateChangedEvent>().Single();
        var current = harness.Z21.CurrentSystemState;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(harness.Z21.IsConnected, Is.True);
            Assert.That(raised, Is.SameAs(current));
            Assert.That(
                (current.MainCurrent, current.ProgCurrent, current.FilteredMainCurrent, current.Temperature,
                    current.SupplyVoltage, current.VccVoltage, current.CentralState, current.CentralStateEx),
                Is.EqualTo((1000, 20, 990, 35, 18000, 17500, (byte)0x02, (byte)0x01)));
            Assert.That(
                (published.MainCurrent, published.ProgCurrent, published.FilteredMainCurrent, published.Temperature,
                    published.SupplyVoltage, published.VccVoltage, published.CentralState, published.CentralStateEx),
                Is.EqualTo((1000, 20, 990, 35, 18000, 17500, 0x02, 0x01)));
        }
    }

    [Test]
    public async Task TruncatedSystemState_KeepsPreviousStateAndPublishesNothing()
    {
        var harness = new Harness();
        var previous = harness.Z21.CurrentSystemState;

        harness.Udp.RaiseReceived(SystemStatePacket[..17]);
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(harness.Z21.CurrentSystemState, Is.SameAs(previous));
            Assert.That(harness.Events, Is.Empty);
            Assert.That(harness.Z21.IsConnected, Is.False);
        }
    }

    [Test]
    public async Task SerialNumberAndHardwareInfo_AccumulateVersionInformation()
    {
        var harness = new Harness();
        var raisedSerialNumbers = new List<uint>();
        harness.Z21.OnVersionInfoChanged += info => raisedSerialNumbers.Add(info.SerialNumber);

        harness.Udp.RaiseReceived(SerialNumber0x12345678);
        harness.Udp.RaiseReceived(HardwareInfo);
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        var published = harness.Events.OfType<VersionInfoChangedEvent>()
            .Select(@event => (@event.SerialNumber, @event.HardwareTypeCode, @event.FirmwareVersionCode));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(harness.Z21.IsConnected, Is.True);
            Assert.That(published, Is.EqualTo(new[] { (0x12345678u, 0, 0), (0x12345678u, 0x0201, 0x0120) }));
            Assert.That(harness.Z21.VersionInfo?.SerialNumber, Is.EqualTo(0x12345678u));
            Assert.That(harness.Z21.VersionInfo?.HardwareTypeCode, Is.EqualTo(0x0201u));
            Assert.That(harness.Z21.VersionInfo?.FirmwareVersionCode, Is.EqualTo(0x0120u));
            Assert.That(raisedSerialNumbers, Has.Count.EqualTo(2).And.All.EqualTo(0x12345678u));
        }
    }

    [Test]
    public async Task LanXVersion_ShowsTheXBusVersionOnlyWhileTheHardwareIsUnknown()
    {
        var unknownHardware = new Harness();
        unknownHardware.Udp.RaiseReceived(LanXVersionXBus0x40);
        await unknownHardware.Z21.DisposeAsync().ConfigureAwait(false);

        var knownSerialNumber = new Harness();
        knownSerialNumber.Udp.RaiseReceived(SerialNumber0x12345678);
        knownSerialNumber.Udp.RaiseReceived(LanXVersionXBus0x40);
        await knownSerialNumber.Z21.DisposeAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(unknownHardware.Z21.IsConnected, Is.True);
            Assert.That(unknownHardware.Z21.VersionInfo?.FirmwareVersionCode, Is.EqualTo(0x40u));
            Assert.That(
                unknownHardware.Events.OfType<VersionInfoChangedEvent>().Single().FirmwareVersionCode,
                Is.EqualTo(0x40));
            Assert.That(knownSerialNumber.Z21.VersionInfo?.FirmwareVersionCode, Is.Zero);
            Assert.That(knownSerialNumber.Events.OfType<VersionInfoChangedEvent>().Count(), Is.EqualTo(2));
        }
    }

    [Test]
    public async Task MixedPackets_ArePublishedInArrivalOrder()
    {
        var harness = new Harness();

        harness.Udp.RaiseReceived(Z21Packets.XBusStatusChangedAllFlags);
        harness.Udp.RaiseReceived(LocoInfoAddress3);
        harness.Udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
        harness.Udp.RaiseReceived(SystemStatePacket);
        harness.Udp.RaiseReceived(SerialNumber0x12345678);
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        Assert.That(harness.Events.Select(@event => @event.GetType()), Is.EqualTo(new[]
        {
            typeof(Z21ConnectionEstablishedEvent),
            typeof(XBusStatusChangedEvent),
            typeof(LocomotiveInfoChangedEvent),
            typeof(FeedbackReceivedEvent),
            typeof(FeedbackStateChangedEvent),
            typeof(SystemStateChangedEvent),
            typeof(VersionInfoChangedEvent)
        }));
    }

    [Test]
    public async Task Overload_RejectsNewestEventsWithoutBlockingTheReceiverAndKeepsAcceptedOrder()
    {
        using var releaseSubscriber = new ManualResetEventSlim();
        var subscriberEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness(blockFirstFeedback: () =>
        {
            subscriberEntered.TrySetResult();
            releaseSubscriber.Wait(TimeSpan.FromSeconds(10));
        });

        // InPort 1 active: FeedbackReceived blocks the consumer, FeedbackStateChanged(true) waits in the queue.
        harness.Udp.RaiseReceived(RBusGroup0(0x01));
        await subscriberEntered.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        // Each inactive/active pair queues three events: StateChanged(false), Received, StateChanged(true).
        await Task.Run(() =>
        {
            for (var pair = 0; pair < 600; pair++)
            {
                harness.Udp.RaiseReceived(RBusGroup0(0x00));
                harness.Udp.RaiseReceived(RBusGroup0(0x01));
            }
        }).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        var duringOverload = harness.Z21.EventPipelineSnapshot;
        releaseSubscriber.Set();
        await harness.Z21.DisposeAsync().ConfigureAwait(false);

        var acceptedPairs = (Z21EventPipeline.DefaultCapacity - 1) / 3;
        var expectedStates = FirstFeedbackActive
            .Concat(Enumerable.Repeat(InactiveThenActive, acceptedPairs).SelectMany(states => states));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(duringOverload.QueueDepth, Is.EqualTo(Z21EventPipeline.DefaultCapacity));
            Assert.That(duringOverload.PeakQueueDepth, Is.EqualTo(Z21EventPipeline.DefaultCapacity));
            Assert.That(duringOverload.EnqueuedEvents, Is.EqualTo(Z21EventPipeline.DefaultCapacity + 1));
            Assert.That(duringOverload.RejectedEvents, Is.EqualTo((600 * 3) - (Z21EventPipeline.DefaultCapacity - 1)));
            Assert.That(harness.Z21.EventPipelineSnapshot.PublishedEvents, Is.EqualTo(Z21EventPipeline.DefaultCapacity + 1));
            Assert.That(
                harness.Events.OfType<FeedbackStateChangedEvent>().Select(@event => @event.IsActive),
                Is.EqualTo(expectedStates));
        }
    }

    private static byte[] RBusGroup0(byte firstStateByte) =>
    [
        0x0F, 0x00, 0x80, 0x00, 0x00,
        firstStateByte, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00,
        0x00
    ];

    private sealed class Harness
    {
        private readonly Lock _lock = new();
        private readonly List<IEvent> _events = [];

        public Harness(Z21Monitor? monitor = null, Action? blockFirstFeedback = null)
        {
            var eventBus = new EventBus(NullLogger<EventBus>.Instance);
            Subscribe<Z21ConnectionEstablishedEvent>(eventBus);
            Subscribe<Z21ConnectionLostEvent>(eventBus);
            Subscribe<XBusStatusChangedEvent>(eventBus);
            Subscribe<LocomotiveInfoChangedEvent>(eventBus);
            Subscribe<FeedbackStateChangedEvent>(eventBus);
            Subscribe<SystemStateChangedEvent>(eventBus);
            Subscribe<VersionInfoChangedEvent>(eventBus);
            Subscribe<TurnoutInfoChangedEvent>(eventBus);
            var feedbackCount = 0;
            eventBus.Subscribe<FeedbackReceivedEvent>(@event =>
            {
                if (Interlocked.Increment(ref feedbackCount) == 1)
                {
                    blockFirstFeedback?.Invoke();
                }

                Record(@event);
            });
            Z21 = TestRuntimes.CreateZ21(Udp, eventBus, trafficMonitor: monitor);
        }

        public FakeUdpClientWrapper Udp { get; } = new();

        public Z21 Z21 { get; }

        public IEvent[] Events
        {
            get
            {
                lock (_lock)
                {
                    return _events.ToArray();
                }
            }
        }

        private void Subscribe<TEvent>(EventBus eventBus) where TEvent : class, IEvent =>
            eventBus.Subscribe<TEvent>(Record);

        private void Record(IEvent @event)
        {
            lock (_lock)
            {
                _events.Add(@event);
            }
        }
    }
}
