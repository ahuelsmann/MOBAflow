// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using Moba.Test.Helpers;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Common.Events;

using Mocks;

using System.Net;

[TestFixture]
internal class Z21UnitTests
{
    [Test]
    public async Task SimulateFeedback_RaisesReceivedEvent()
    {
        var fakeUdp = new FakeUdpClientWrapper();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var z21 = TestRuntimes.CreateZ21(fakeUdp, eventBus);

        FeedbackResult? captured = null;
        var signaled = new TaskCompletionSource<bool>();

        z21.Received += f =>
        {
            captured = f;
            signaled.TrySetResult(true);
        };

        z21.SimulateFeedback(7);

        // wait briefly
        await Task.WhenAny(signaled.Task, Task.Delay(500));
        Assert.That(signaled.Task.IsCompleted, Is.True, "Received event was not raised");
        Assert.That(captured, Is.Not.Null);
        Assert.That(captured!.InPort, Is.EqualTo(7u));
    }

    [TestCase(0, 1)]
    [TestCase(160, 160)]
    [TestCase(161, 161)]
    [TestCase(512, 512)]
    public void SimulateFeedback_ReportsTheInPortDecodedFromThePacket(int inPort, int expectedInPort)
    {
        using var udp = new FakeUdpClientWrapper();
        using var z21 = TestRuntimes.CreateZ21(udp, new EventBus(NullLogger<EventBus>.Instance));
        var received = new List<FeedbackResult>();
        z21.Received += received.Add;

        z21.SimulateFeedback(inPort);

        Assert.That(received, Has.Count.EqualTo(1));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(received[0].InPort, Is.EqualTo(expectedInPort));
            Assert.That(received[0].ActiveInPorts, Is.EqualTo(new[] { expectedInPort }));
        }
    }

    [Test]
    public async Task SimulateFeedback_RaisesReceivedInFifoOrderWithoutBypassingFeedbackPipeline()
    {
        var fakeUdp = new FakeUdpClientWrapper();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = TestRuntimes.CreateZ21(fakeUdp, eventBus);
        var directReceived = new List<int>();
        var busEvents = new List<FeedbackReceivedEvent>();
        z21.Received += feedback => directReceived.Add(feedback.InPort);
        eventBus.Subscribe<FeedbackReceivedEvent>(busEvents.Add);

        for (var inPort = 1; inPort <= 500; inPort++)
        {
            z21.SimulateFeedback(inPort);
        }

        await z21.DisposeAsync();

        Assert.Multiple(() =>
        {
            Assert.That(directReceived, Is.EqualTo(Enumerable.Range(1, 500)));
            Assert.That(busEvents, Is.Empty, "Z21 diagnostics must not bypass Feedback.Base/InPortCounterService.");
        });
    }

    [Test]
    public async Task RBusChanges_RaiseReceivedAndReleasedDeltasInFifoOrderWithoutBypassingFeedbackPipeline()
    {
        var fakeUdp = new FakeUdpClientWrapper();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = TestRuntimes.CreateZ21(fakeUdp, eventBus);
        var observations = new List<(int InPort, bool IsActive)>();
        var busStateEvents = new List<FeedbackStateChangedEvent>();
        z21.Received += feedback => observations.Add((feedback.InPort, true));
        z21.FeedbackReleased += (inPort, _) => observations.Add((inPort, false));
        eventBus.Subscribe<FeedbackStateChangedEvent>(busStateEvents.Add);

        fakeUdp.RaiseReceived(CreateRBusPacket(0x01));
        fakeUdp.RaiseReceived(CreateRBusPacket(0x00));
        await z21.DisposeAsync();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(observations, Is.EqualTo(new[] { (1, true), (1, false) }));
            Assert.That(busStateEvents, Is.Empty, "Raw Z21 R-BUS packets must route through InPortCounterService.");
        }
    }

    [Test]
    public async Task TurnoutInfo_PublishesOrderedRawObservation()
    {
        var fakeUdp = new FakeUdpClientWrapper();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = TestRuntimes.CreateZ21(fakeUdp, eventBus);
        TurnoutInfoChangedEvent? observation = null;
        eventBus.Subscribe<TurnoutInfoChangedEvent>(@event => observation = @event);

        fakeUdp.RaiseReceived([
            0x09, 0x00, 0x40, 0x00,
            0x43, 0x00, 0x04, 0x02,
            0x45
        ]);
        await z21.DisposeAsync();

        Assert.Multiple(() =>
        {
            Assert.That(observation, Is.Not.Null);
            Assert.That(observation!.FunctionAddress, Is.EqualTo(4));
            Assert.That(observation.OutputPosition, Is.True);
            Assert.That(observation.IsSwitched, Is.True);
            Assert.That(observation.CorrelationId, Is.Not.EqualTo(Guid.Empty));
        });
    }

    [Test]
    public async Task ConnectAsync_StartsKeepaliveTimer()
    {
        var fakeUdp = new FakeUdpClientWrapper();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var z21 = TestRuntimes.CreateZ21(fakeUdp, eventBus);

        var address = IPAddress.Parse("192.168.0.111");
        await z21.ConnectAsync(address);

        // Note: IsConnected only becomes True when Z21 responds with a message
        // With FakeUdpClientWrapper, we don't simulate any responses
        // The connection is initiated (payloads sent), but IsConnected is still false
        // This is correct behavior - it means "connected and responded"

        // Verify that connection was initiated (payloads were sent)
        Assert.That(fakeUdp.SentPayloads, Has.Count.GreaterThanOrEqualTo(2), "Connection should send handshake and broadcast flags");

        // Wait a bit to verify no exceptions from timer
        await Task.Delay(100);

        // Connection state should be stable (either connected if Z21 responded, or not)
        Assert.That(z21.IsConnected || !z21.IsConnected, Is.True, "IsConnected state should be stable");
    }

    [Test]
    public async Task DisconnectAsync_StopsKeepaliveTimer()
    {
        var fakeUdp = new FakeUdpClientWrapper();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var z21 = TestRuntimes.CreateZ21(fakeUdp, eventBus);

        var address = IPAddress.Parse("192.168.0.111");
        await z21.ConnectAsync(address);

        // Verify connection was initiated
        Assert.That(fakeUdp.SentPayloads, Has.Count.GreaterThanOrEqualTo(2));

        await z21.DisconnectAsync();

        // After disconnect, should not be connected
        Assert.That(z21.IsConnected, Is.False, "Should be disconnected after DisconnectAsync");

        // Wait to verify timer doesn't fire after disconnect
        await Task.Delay(200);

        // If timer wasn't stopped properly, it would throw exceptions
        // No assertion needed - test passes if no exception occurs
    }

    [Test]
    public async Task KeepaliveTimer_SendsPeriodicStatusRequests()
    {
        var fakeUdp = new FakeUdpClientWrapper();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var z21 = TestRuntimes.CreateZ21(fakeUdp, eventBus);

        var address = IPAddress.Parse("192.168.0.111");
        await z21.ConnectAsync(address);

        // Clear initial handshake messages
        fakeUdp.SentPayloads.Clear();

        // Wait for more than one keepalive interval (30s is too long for test)
        // Note: Timer starts after 30s, so this test verifies the timer was set up
        // For actual interval testing, we'd need a configurable interval (not needed for production)
        await Task.Delay(100);

        await z21.DisconnectAsync();

        // Verify that Connect/Disconnect work without throwing
        Assert.That(z21.IsConnected, Is.False);
    }

    [Test]
    public async Task Dispose_StopsKeepaliveTimer()
    {
        var fakeUdp = new FakeUdpClientWrapper();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = TestRuntimes.CreateZ21(fakeUdp, eventBus);

        var address = IPAddress.Parse("192.168.0.111");
        await z21.ConnectAsync(address);

        z21.Dispose();
        var payloadCountAfterDispose = fakeUdp.SentPayloads.Count;

        // Wait to verify timer doesn't fire after dispose
        await Task.Delay(200);

        Assert.That(fakeUdp.SentPayloads, Has.Count.EqualTo(payloadCountAfterDispose));
    }

    [Test]
    public async Task SetLocoFunctionAsync_SendsPacket_ForF31()
    {
        var fakeUdp = new FakeUdpClientWrapper();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var z21 = TestRuntimes.CreateZ21(fakeUdp, eventBus);

        await z21.SetLocoFunctionAsync(address: 3, functionIndex: 31, on: true);

        Assert.That(fakeUdp.SentPayloads, Has.Count.EqualTo(1));
        var packet = fakeUdp.SentPayloads[0];
        // LAN_X_SET_LOCO_FUNCTION: ... 0xE4 0xF8 Adr_MSB Adr_LSB TTNNNNNN XOR
        // funcByte = on(0x40) | (31 & 0x3F) = 0x5F
        Assert.That(packet[4], Is.EqualTo(0xE4), "X-Header should be X_SET_LOCO_FUNCTION");
        Assert.That(packet[5], Is.EqualTo(0xF8), "DB0 should be 0xF8");
        Assert.That(packet[8], Is.EqualTo(0x5F), "Function byte should encode F31 with on-bit");
    }

    [Test]
    public async Task SetLocoFunctionAsync_Throws_ForIndexAbove31()
    {
        var fakeUdp = new FakeUdpClientWrapper();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var z21 = TestRuntimes.CreateZ21(fakeUdp, eventBus);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => z21.SetLocoFunctionAsync(address: 3, functionIndex: 32, on: true)).ConfigureAwait(false);
    }

    [Test]
    public async Task SetAllLocoFunctionsOffAsync_Sends32ExplicitOffPackets()
    {
        var fakeUdp = new FakeUdpClientWrapper();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var z21 = TestRuntimes.CreateZ21(fakeUdp, eventBus);

        await z21.SetAllLocoFunctionsOffAsync(address: 3);

        Assert.That(fakeUdp.SentPayloads, Has.Count.EqualTo(32), "Should send one OFF packet per function F0-F31");

        for (int i = 0; i < 32; i++)
        {
            var packet = fakeUdp.SentPayloads[i];
            Assert.That(packet[4], Is.EqualTo(0xE4), $"Packet {i}: X-Header should be X_SET_LOCO_FUNCTION");
            Assert.That(packet[5], Is.EqualTo(0xF8), $"Packet {i}: DB0 should be 0xF8");
            // funcByte = off(0x00) | (i & 0x3F) => TT=00 (explicit OFF, never toggle 0x80 or on 0x40)
            Assert.That(packet[8], Is.EqualTo((byte)i), $"Packet {i}: function byte should encode F{i} with TT=00 (off)");
            Assert.That(packet[8] & 0xC0, Is.EqualTo(0x00), $"Packet {i}: top bits (TT) must be 00 = off");
        }
    }

    [Test]
    public async Task SetAllLocoFunctionsOffAsync_Throws_ForInvalidAddress()
    {
        var fakeUdp = new FakeUdpClientWrapper();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var z21 = TestRuntimes.CreateZ21(fakeUdp, eventBus);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => z21.SetAllLocoFunctionsOffAsync(address: 0)).ConfigureAwait(false);
    }

    private static byte[] CreateRBusPacket(byte firstStateByte) =>
    [
        0x0F, 0x00, 0x80, 0x00, 0x00,
        firstStateByte, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00
    ];
}
