// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Backend;

using Microsoft.Extensions.Logging.Abstractions;
using Moba.Backend.Network;

/// <summary>
/// Tests for the real <see cref="UdpWrapper"/> lifecycle and guard rails.
/// Network I/O is avoided; these verify connection state, disposal and send preconditions.
/// </summary>
[TestFixture]
internal sealed class UdpWrapperTests
{
    [Test]
    public void IsConnected_InitiallyFalse()
    {
        using var wrapper = new UdpWrapper(NullLogger<UdpWrapper>.Instance);

        Assert.That(wrapper.IsConnected, Is.False);
    }

    [Test]
    public async Task SendAsync_WhenNotConnected_ThrowsUdpNotConnectedException()
    {
        using var wrapper = new UdpWrapper(NullLogger<UdpWrapper>.Instance);

        await Assert.ThrowsAsync<UdpNotConnectedException>(() =>
            wrapper.SendAsync([0x04, 0x00, 0x85, 0x00])).ConfigureAwait(false);
    }

    [Test]
    public void Dispose_SetsIsConnectedFalse()
    {
        var wrapper = new UdpWrapper(NullLogger<UdpWrapper>.Instance);

        wrapper.Dispose();

        Assert.That(wrapper.IsConnected, Is.False);
    }

    [Test]
    public void Dispose_CanBeCalledMultipleTimes()
    {
        var wrapper = new UdpWrapper(NullLogger<UdpWrapper>.Instance);

        wrapper.Dispose();
        wrapper.Dispose();

        Assert.That(wrapper.IsConnected, Is.False);
    }

    [Test]
    public async Task ConnectAsync_AfterDispose_ThrowsObjectDisposedException()
    {
        var wrapper = new UdpWrapper(NullLogger<UdpWrapper>.Instance);
        wrapper.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            wrapper.ConnectAsync(System.Net.IPAddress.Loopback)).ConfigureAwait(false);
    }

    [Test]
    public async Task ConnectAsync_LoopbackDatagram_InvokesReceivedHandler()
    {
        using var peer = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        var peerPort = ((System.Net.IPEndPoint)peer.Client.LocalEndPoint!).Port;
        using var wrapper = new UdpWrapper(NullLogger<UdpWrapper>.Instance);
        var receivedTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        wrapper.Received += (_, args) =>
        {
            if (args.IsCurrentSession)
            {
                receivedTcs.TrySetResult(args.Buffer);
            }
        };

        await wrapper.ConnectAsync(System.Net.IPAddress.Loopback, peerPort).ConfigureAwait(false);
        await wrapper.SendAsync([0x04, 0x00, 0x10, 0x00]).ConfigureAwait(false);

        var sentByWrapper = await peer.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        byte[] reply = [0x07, 0x00, 0x40, 0x00, 0x61, 0x01, 0x60];
        await peer.SendAsync(reply, sentByWrapper.RemoteEndPoint).ConfigureAwait(false);

        var received = await receivedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        Assert.That(received, Is.EqualTo(reply));
    }

    [Test]
    public async Task ConnectAsync_ConcurrentCalls_DoNotLeakPreviousSocket()
    {
        var createdClients = new List<TrackingUdpClient>();
        var gate = new Lock();
        using var firstCreateEntered = new ManualResetEventSlim();
        using var releaseFirstCreate = new ManualResetEventSlim();
        var createCount = 0;

        using var wrapper = new UdpWrapper(NullLogger<UdpWrapper>.Instance, () =>
        {
            var index = Interlocked.Increment(ref createCount);
            if (index == 1)
            {
                firstCreateEntered.Set();
                Assert.That(releaseFirstCreate.Wait(TimeSpan.FromSeconds(5)), Is.True);
            }

            var client = new TrackingUdpClient();
            lock (gate)
            {
                createdClients.Add(client);
            }
            return client;
        });

        var firstConnect = Task.Run(() => wrapper.ConnectAsync(System.Net.IPAddress.Loopback));
        Assert.That(firstCreateEntered.Wait(TimeSpan.FromSeconds(5)), Is.True);

        var secondConnect = Task.Run(() => wrapper.ConnectAsync(System.Net.IPAddress.Loopback));
        Assert.That(
            SpinWait.SpinUntil(() => wrapper.LifecycleWaiterCountForTest == 1, TimeSpan.FromSeconds(5)),
            Is.True,
            "Second ConnectAsync must block on the lifecycle gate while first ConnectAsync is in flight.");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(createCount, Is.EqualTo(1));
            Assert.That(secondConnect.IsCompleted, Is.False);
        }

        releaseFirstCreate.Set();
        await Task.WhenAll(firstConnect, secondConnect).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(wrapper.IsConnected, Is.True);
            Assert.That(createdClients, Has.Count.EqualTo(2));
            Assert.That(createdClients.Count(client => !client.IsDisposed), Is.EqualTo(1));
        }

        await wrapper.StopAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(wrapper.IsConnected, Is.False);
            Assert.That(createdClients.All(client => client.IsDisposed), Is.True);
        }
    }

    private sealed class TrackingUdpClient : System.Net.Sockets.UdpClient
    {
        public bool IsDisposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }
}
