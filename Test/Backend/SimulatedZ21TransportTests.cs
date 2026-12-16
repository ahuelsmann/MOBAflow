// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Backend;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Network;
using Moba.Backend.Simulation;
using Moba.Common.Events;
using Moba.Test.Helpers;

using System.Collections.Concurrent;
using System.Net;

/// <summary>
/// The in-process transport of the simulated Z21: exact wire capture, one ordered reply path per session,
/// a send that never waits on the receiver, and a clean handover between sessions (#476).
/// </summary>
[TestFixture]
internal static class SimulatedZ21TransportTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly byte[] Handshake = [0x04, 0x00, 0x85, 0x00];
    private static readonly byte[] GetSerialNumber = [0x04, 0x00, 0x10, 0x00];
    private static readonly byte[] GetHwInfo = [0x04, 0x00, 0x1A, 0x00];
    private static readonly byte[] Logoff = [0x04, 0x00, 0x30, 0x00];
    private static readonly long[] LastThreeSequences = [3, 4, 5];

    [TestCase("192.168.0.111")]
    [TestCase("192.0.2.22")]
    [TestCase("10.0.0.5")]
    public static async Task ConnectAsync_AcceptsOnlyTheSimulatedZ21(string address)
    {
        using var transport = CreateTransport();

        await Assert.ThrowsAsync<ArgumentException>(() => transport.ConnectAsync(IPAddress.Parse(address))).ConfigureAwait(false);
        Assert.That(transport.IsConnected, Is.False);
    }

    [Test]
    public static async Task SendAsync_WithoutASessionOrPayload_FailsClosed()
    {
        using var transport = CreateTransport();

        await Assert.ThrowsAsync<UdpNotConnectedException>(() => transport.SendAsync(Handshake)).ConfigureAwait(false);
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
        await Assert.ThrowsAsync<ArgumentNullException>(() => transport.SendAsync(null!)).ConfigureAwait(false);
        Assert.That(transport.GetWireFrames(), Is.Empty);
    }

    [Test]
    public static async Task SendAsync_CapturesTheExactBytesBeforeParsing_IncludingRejectedFrames()
    {
        using var transport = CreateTransport();
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
        var payload = (byte[])Handshake.Clone();
        byte[] malformed = [0x07, 0x00, 0x40, 0x00, 0x21, 0x81, 0xA1];

        await transport.SendAsync(payload).ConfigureAwait(false);
        payload[2] = 0xFF;
        await transport.SendAsync(malformed).ConfigureAwait(false);

        var frames = transport.GetWireFrames();
        var log = transport.GetLog();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(frames.Select(frame => frame.Data.ToArray()), Is.EqualTo(new[] { Handshake, malformed }));
            Assert.That(frames.Select(frame => frame.Sequence), Is.EqualTo(new long[] { 1, 2 }));
            Assert.That(log.Select(entry => (entry.Sequence, entry.Outcome)), Is.EqualTo(new[]
            {
                (1L, SimulatedZ21FrameOutcome.Accepted),
                (2L, SimulatedZ21FrameOutcome.Rejected)
            }));
        }
    }

    [Test]
    public static async Task Replies_ArriveFromTheSimulatedZ21Endpoint()
    {
        using var transport = CreateTransport();
        var received = new TaskCompletionSource<UdpReceivedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.Received += (_, e) => received.TrySetResult(e);
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress, 21106).ConfigureAwait(false);

        await transport.SendAsync(GetSerialNumber).ConfigureAwait(false);
        var reply = await received.Task.WaitAsync(Timeout).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(reply.RemoteEndPoint, Is.EqualTo(new IPEndPoint(SimulatedZ21Address.SimulatorAddress, 21106)));
            Assert.That(reply.Buffer, Is.EqualTo(new byte[] { 0x08, 0x00, 0x10, 0x00, 0x21, 0x60, 0x47, 0x00 }));
        }
    }

    [Test]
    public static async Task AReceiveHandlerThatSendsAgain_NeitherDeadlocksNorReorders()
    {
        using var transport = CreateTransport();
        var replies = new ConcurrentQueue<byte>();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.Received += (_, e) =>
        {
            replies.Enqueue(e.Buffer[2]);
            if (e.Buffer[2] == 0x84)
            {
                // Like Z21.OnUdpReceived starting its polling: a send from inside the delivery.
                transport.SendAsync(GetSerialNumber).GetAwaiter().GetResult();
            }
            else
            {
                done.TrySetResult();
            }
        };
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);

        await transport.SendAsync(Handshake).ConfigureAwait(false);
        await done.Task.WaitAsync(Timeout).ConfigureAwait(false);

        Assert.That(replies, Is.EqualTo(new byte[] { 0x84, 0x10 }));
    }

    [Test]
    public static async Task ConcurrentSends_KeepTheReplyOrderEqualToTheCaptureOrder()
    {
        using var transport = CreateTransport();
        var replies = new ConcurrentQueue<byte>();
        using var allReceived = new CountdownEvent(50);
        transport.Received += (_, e) =>
        {
            replies.Enqueue(e.Buffer[2]);
            allReceived.Signal();
        };
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);

        await Task.WhenAll(Enumerable.Range(0, 50).Select(index =>
            Task.Run(() => transport.SendAsync(index % 2 == 0 ? GetSerialNumber : GetHwInfo)))).ConfigureAwait(false);

        Assert.That(allReceived.Wait(Timeout), Is.True, "Every reply must be delivered.");
        var expected = transport.GetWireFrames().Select(frame => frame.Data.Span[2]);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(replies, Is.EqualTo(expected), "Reply n answers captured frame n.");
            Assert.That(transport.DroppedReplyCount, Is.Zero);
        }
    }

    [Test]
    public static async Task SendAsync_NeverWaitsOnABlockedReceiver_AndCountsOverflow()
    {
        using var transport = CreateTransport(replyCapacity: 2);
        using var handlerEntered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var deliveries = 0;
        transport.Received += (_, _) =>
        {
            Interlocked.Increment(ref deliveries);
            handlerEntered.Set();
            release.Wait(Timeout);
        };
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
        await transport.SendAsync(Handshake).ConfigureAwait(false);
        Assert.That(handlerEntered.Wait(Timeout), Is.True);

        var sends = Enumerable.Range(0, 5).Select(_ => transport.SendAsync(Handshake)).ToArray();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(sends.All(send => send.IsCompletedSuccessfully), Is.True, "A send completes while the receiver is blocked.");
            Assert.That(transport.DroppedReplyCount, Is.EqualTo(3), "Two replies fit the queue, three overflow.");
        }

        release.Set();
        await transport.StopAsync().ConfigureAwait(false);
    }

    [Test]
    public static async Task StopAndReconnect_WaitForTheInFlightDelivery_AndDiscardQueuedReplies()
    {
        using var transport = CreateTransport();
        using var handlerEntered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var received = new ConcurrentQueue<byte>();
        transport.Received += (_, e) =>
        {
            received.Enqueue(e.Buffer[2]);
            if (e.Buffer[2] == 0x84)
            {
                handlerEntered.Set();
                release.Wait(Timeout);
            }
        };
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
        await transport.SendAsync(Handshake).ConfigureAwait(false);
        Assert.That(handlerEntered.Wait(Timeout), Is.True);
        await transport.SendAsync(Handshake).ConfigureAwait(false);
        await transport.SendAsync(Handshake).ConfigureAwait(false);

        var reconnect = Task.Run(() => transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress));
        Assert.That(SpinWait.SpinUntil(() => !transport.IsConnected, Timeout), Is.True, "Reconnect closes the old session first.");
        var completedWhileDelivering = reconnect.IsCompleted;
        release.Set();
        await reconnect.WaitAsync(Timeout).ConfigureAwait(false);

        var serial = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.Received += (_, e) =>
        {
            if (e.Buffer[2] == 0x10)
            {
                serial.TrySetResult();
            }
        };
        await transport.SendAsync(GetSerialNumber).ConfigureAwait(false);
        await serial.Task.WaitAsync(Timeout).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(completedWhileDelivering, Is.False, "The new session waits for the old delivery to finish.");
            Assert.That(received, Is.EqualTo(new byte[] { 0x84, 0x10 }), "Queued replies of the old session are discarded.");
        }
    }

    [Test]
    public static async Task StopFromInsideADelivery_DoesNotDeadlock_AndDeliversNothingMore()
    {
        using var transport = CreateTransport();
        using var secondQueued = new ManualResetEventSlim();
        var deliveries = 0;
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.Received += (_, _) =>
        {
            if (Interlocked.Increment(ref deliveries) == 1)
            {
                // Hold the first delivery until the second reply is queued, so the stop always discards it.
                secondQueued.Wait(Timeout);
                transport.StopAsync().GetAwaiter().GetResult();
                stopped.TrySetResult();
            }
        };
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
        await transport.SendAsync(Handshake).ConfigureAwait(false);
        await transport.SendAsync(Handshake).ConfigureAwait(false);
        secondQueued.Set();

        await stopped.Task.WaitAsync(Timeout).ConfigureAwait(false);
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(deliveries, Is.EqualTo(1));
            Assert.That(transport.GetWireFrames(), Has.Count.EqualTo(2));
        }
    }

    [Test]
    public static async Task ConcurrentReconnects_WaitForTheOldCallback_AndItsLateSendNeverReachesTheNewSession()
    {
        using var transport = CreateTransport();
        using var handlerEntered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var lateSend = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.Received += (_, e) =>
        {
            if (e.Buffer[2] != 0x84 || handlerEntered.IsSet)
            {
                return;
            }

            handlerEntered.Set();
            release.Wait(Timeout);
            try
            {
                transport.SendAsync(GetSerialNumber).GetAwaiter().GetResult();
                lateSend.TrySetResult(null);
            }
            catch (UdpNotConnectedException ex)
            {
                lateSend.TrySetResult(ex);
            }
        };
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
        await transport.SendAsync(Handshake).ConfigureAwait(false);
        Assert.That(handlerEntered.Wait(Timeout), Is.True);

        var first = Task.Run(() => transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress));
        Assert.That(SpinWait.SpinUntil(() => !transport.IsConnected, Timeout), Is.True);
        var second = Task.Run(() => transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress));
        await Task.Delay(50).ConfigureAwait(false);
        var connectedWhileOldCallbackRuns = transport.IsConnected;
        release.Set();
        var lateSendFailure = await lateSend.Task.WaitAsync(Timeout).ConfigureAwait(false);
        await Task.WhenAll(first, second).WaitAsync(Timeout).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(connectedWhileOldCallbackRuns, Is.False, "No new session while the old callback still runs.");
            Assert.That(lateSendFailure, Is.InstanceOf<UdpNotConnectedException>());
            Assert.That(transport.GetWireFrames(), Has.Count.EqualTo(1), "The stale send is never captured.");
            Assert.That(transport.IsConnected, Is.True);
        }
    }

    [Test]
    public static async Task ConnectFromInsideADelivery_FailsInsteadOfDeadlocking()
    {
        using var transport = CreateTransport();
        var outcome = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.Received += (_, _) =>
        {
            try
            {
                transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).GetAwaiter().GetResult();
                transport.StopAsync().GetAwaiter().GetResult();
                outcome.TrySetResult(null);
            }
            catch (InvalidOperationException ex)
            {
                outcome.TrySetResult(ex);
            }
        };
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);

        await transport.SendAsync(Handshake).ConfigureAwait(false);
        var failure = await outcome.Task.WaitAsync(Timeout).ConfigureAwait(false);

        Assert.That(failure, Is.InstanceOf<InvalidOperationException>());
    }

    [Test]
    public static async Task Dispose_WaitsForTheInFlightCallback_AndNothingIsDeliveredAfterwards()
    {
        // The explicit Dispose below is under test; the using only repeats it after the delivery ended.
        using var transport = CreateTransport();
        using var handlerEntered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var deliveries = 0;
        transport.Received += (_, _) =>
        {
            Interlocked.Increment(ref deliveries);
            handlerEntered.Set();
            release.Wait(Timeout);
        };
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
        await transport.SendAsync(Handshake).ConfigureAwait(false);
        Assert.That(handlerEntered.Wait(Timeout), Is.True);
        await transport.SendAsync(Handshake).ConfigureAwait(false);

        var dispose = Task.Run(transport.Dispose);
        await Task.Delay(50).ConfigureAwait(false);
        var disposedWhileDelivering = dispose.IsCompleted;
        release.Set();
        await dispose.WaitAsync(Timeout).ConfigureAwait(false);
        var deliveriesWhenDisposed = Volatile.Read(ref deliveries);
        await Task.Delay(50).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(disposedWhileDelivering, Is.False, "Dispose returns only after the in-flight callback.");
            Assert.That(deliveriesWhenDisposed, Is.EqualTo(1));
            Assert.That(Volatile.Read(ref deliveries), Is.EqualTo(1), "Nothing is delivered after Dispose returned.");
        }
    }

    [Test]
    public static async Task ASubscriberDisposingTheTransport_StopsTheRemainingSubscribersOfThatDelivery()
    {
        using var transport = CreateTransport();
        var laterCalls = 0;
        var firstDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.Received += (_, _) =>
        {
            transport.Dispose();
            firstDone.TrySetResult();
        };
        transport.Received += (_, _) => Interlocked.Increment(ref laterCalls);
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);

        await transport.SendAsync(Handshake).ConfigureAwait(false);
        await firstDone.Task.WaitAsync(Timeout).ConfigureAwait(false);
        await Task.Delay(50).ConfigureAwait(false);

        Assert.That(Volatile.Read(ref laterCalls), Is.Zero);
    }

    [Test]
    public static async Task ACancellationRequestedAfterTheOldPumpEnded_StillInstallsNoSession()
    {
        using var transport = CreateTransport();
        using var cancellation = new CancellationTokenSource();
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);

        // The old pump has already ended when the cancellation arrives, right before the new session would be installed.
        transport.BeforeSessionInstall = cancellation.Cancel;
        await Assert.CatchAsync<OperationCanceledException>(
            () => transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress, cancellationToken: cancellation.Token)).ConfigureAwait(false);

        Assert.That(transport.IsConnected, Is.False);
        await Assert.ThrowsAsync<UdpNotConnectedException>(() => transport.SendAsync(Handshake)).ConfigureAwait(false);
    }

    [Test]
    public static async Task ACancelledReconnect_WhileWaitingForTheOldCallback_InstallsNoSession()
    {
        using var transport = CreateTransport();
        using var handlerEntered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        transport.Received += (_, _) =>
        {
            handlerEntered.Set();
            release.Wait(Timeout);
        };
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
        await transport.SendAsync(Handshake).ConfigureAwait(false);
        Assert.That(handlerEntered.Wait(Timeout), Is.True);
        using var cancellation = new CancellationTokenSource();

        var reconnect = Task.Run(() => transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress, cancellationToken: cancellation.Token));
        Assert.That(SpinWait.SpinUntil(() => !transport.IsConnected, Timeout), Is.True);
        await cancellation.CancelAsync().ConfigureAwait(false);
        await Assert.CatchAsync<OperationCanceledException>(() => reconnect.WaitAsync(Timeout)).ConfigureAwait(false);
        release.Set();
        await Task.Delay(50).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(transport.IsConnected, Is.False);
            Assert.That(transport.GetWireFrames(), Has.Count.EqualTo(1));
        }

        await Assert.ThrowsAsync<UdpNotConnectedException>(() => transport.SendAsync(Handshake)).ConfigureAwait(false);
    }

    [Test]
    public static async Task AFailedConnect_LeavesNoSession_AndALaterConnectWorks()
    {
        using var transport = CreateTransport();
        transport.ConnectFault = new IOException("Injected connect failure.");

        await Assert.ThrowsAsync<IOException>(() => transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress)).ConfigureAwait(false);
        Assert.That(transport.IsConnected, Is.False);
        await Assert.ThrowsAsync<UdpNotConnectedException>(() => transport.SendAsync(Handshake)).ConfigureAwait(false);

        transport.ConnectFault = null;
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
        Assert.That(transport.IsConnected, Is.True);
    }

    [Test]
    public static async Task ACancelledConnect_LeavesNoSession()
    {
        using var transport = CreateTransport();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync().ConfigureAwait(false);

        await Assert.CatchAsync<OperationCanceledException>(
            () => transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress, cancellationToken: cancellation.Token)).ConfigureAwait(false);
        Assert.That(transport.IsConnected, Is.False);
    }

    [Test]
    public static async Task Dispose_EndsTheSession()
    {
        var transport = CreateTransport();
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);

        transport.Dispose();
        transport.Dispose();

        Assert.That(transport.IsConnected, Is.False);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress)).ConfigureAwait(false);
    }

    [Test]
    public static async Task TheWireCaptureAndLog_AreRingBuffers_ThatCountEvictedEntries()
    {
        using var transport = new SimulatedZ21Transport(
            NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System, captureCapacity: 3);
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);

        for (var i = 0; i < 5; i++)
        {
            await transport.SendAsync(GetSerialNumber).ConfigureAwait(false);
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(SimulatedZ21Transport.DefaultCaptureCapacity, Is.EqualTo(10_000));
            Assert.That(transport.GetWireFrames().Select(frame => frame.Sequence), Is.EqualTo(LastThreeSequences));
            Assert.That(transport.GetLog().Select(entry => entry.Sequence), Is.EqualTo(LastThreeSequences));
            Assert.That(transport.EvictedCaptureCount, Is.EqualTo(2));
            Assert.Throws<ArgumentOutOfRangeException>(() => _ = new SimulatedZ21Transport(
                NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System, captureCapacity: 0));
        }
    }

    [Test]
    public static async Task WorkAHandlerStartsOnAnotherThread_CanReconnect_WhileTheDeliveryStillRuns()
    {
        using var transport = CreateTransport();
        using var connectStarted = new ManualResetEventSlim();
        Task? reconnect = null;
        var faultedWhileDeliveryRan = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.Received += (_, _) =>
        {
            if (reconnect is not null)
            {
                return;
            }

            // Like Z21.RecoverConnectionAsync started with Task.Run from a handler: another thread, same context.
            reconnect = Task.Run(() =>
            {
                var connect = transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress);
                connectStarted.Set();
                return connect;
            });
            connectStarted.Wait(Timeout);
            faultedWhileDeliveryRan.TrySetResult(reconnect.IsFaulted);
        };
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);

        await transport.SendAsync(Handshake).ConfigureAwait(false);
        var faulted = await faultedWhileDeliveryRan.Task.WaitAsync(Timeout).ConfigureAwait(false);
        await reconnect!.WaitAsync(Timeout).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(faulted, Is.False, "Only the callback's own thread is inside the delivery.");
            Assert.That(transport.IsConnected, Is.True, "The reconnect waits for the delivery and then installs a new session.");
        }
    }

    [Test]
    public static async Task Z21RecoveryStartedFromAHandler_ReconnectsTheSimulatedZ21()
    {
        using var transport = CreateTransport();
        var z21 = TestRuntimes.CreateZ21(transport, new EventBus(NullLogger<EventBus>.Instance));
        Task? recovery = null;
        try
        {
            await z21.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
            transport.Received += (_, _) =>
            {
                if (recovery is not null)
                {
                    return;
                }

                // The handler drops the session and starts recovery on another thread while its delivery still runs.
                transport.StopAsync().GetAwaiter().GetResult();
                recovery = Task.Run(() => z21.RecoverConnectionAsync(SimulatedZ21Address.SimulatorAddress));
                SpinWait.SpinUntil(() => recovery.IsCompleted, TimeSpan.FromMilliseconds(200));
            };

            await transport.SendAsync(GetSerialNumber).ConfigureAwait(false);
            await WaitUntilAsync(() => recovery is not null).ConfigureAwait(false);
            await recovery!.WaitAsync(Timeout).ConfigureAwait(false);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(transport.IsConnected, Is.True);
                Assert.That(transport.GetWireFrames().Select(frame => frame.Data.ToArray()), Has.Some.EqualTo(Logoff),
                    "The recovery sequence (LAN_LOGOFF) reached the simulator.");
            }
        }
        finally
        {
            await z21.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10).ConfigureAwait(false);
        }
    }

    private static SimulatedZ21Transport CreateTransport(int replyCapacity = SimulatedZ21Transport.DefaultReplyCapacity) =>
        new(NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System, replyCapacity);
}
