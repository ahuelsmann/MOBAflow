// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Backend;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Discovery;
using Moba.Backend.Network;
using Moba.Backend.Protocol;
using Moba.Backend.Service;
using Moba.Backend.Simulation;
using Moba.Common.Discovery;
using Moba.Common.Events;
using Moba.Domain;
using Moba.Test.Helpers;

using Moq;

using System.Net;
using System.Net.Sockets;

/// <summary>
/// The reserved simulation range never reaches a real socket: not through <see cref="UdpWrapper"/>, not through
/// discovery and not through a runtime that loads a persisted simulated assignment (#476).
/// </summary>
[TestFixture]
internal static class ReservedZ21AddressGuardTests
{
    [TestCase("192.0.2.21", 21105)]
    [TestCase("192.0.2.21", 21106)]
    [TestCase("192.0.2.21", 1)]
    [TestCase("192.0.2.22", 21105)]
    [TestCase("::ffff:192.0.2.21", 21105)]
    public static async Task UdpWrapper_ConnectAsync_RefusesTheReservedRangeBeforeCreatingASocket(string address, int port)
    {
        var sockets = new SocketCounter();
        using var wrapper = new UdpWrapper(NullLogger<UdpWrapper>.Instance, sockets.Create);

        var exception = await Assert.ThrowsAsync<ReservedZ21AddressException>(
            () => wrapper.ConnectAsync(IPAddress.Parse(address), port)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exception!.Address, Is.EqualTo(IPAddress.Parse(address)));
            Assert.That(sockets.Count, Is.Zero);
            Assert.That(wrapper.IsConnected, Is.False);
        }
    }

    [Test]
    public static async Task Discovery_PreferredProbeOfTheSimulatedZ21_SendsNothing()
    {
        var sockets = new SocketCounter();
        var discovery = new Z21DiscoveryService(LocalAddresses(), sockets.Create);

        var found = await discovery.DiscoverZ21Async("192.0.2.21").ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(found, Is.Null);
            Assert.That(sockets.Count, Is.Zero);
        }
    }

    [Test]
    public static async Task Discovery_OnALocalInterfaceInsideTheReservedRange_ScansNothing()
    {
        var sockets = new SocketCounter();
        var discovery = new Z21DiscoveryService(LocalAddresses(IPAddress.Parse("192.0.2.5")), sockets.Create);

        var all = await discovery.DiscoverAllAsync().ConfigureAwait(false);
        var single = await discovery.DiscoverZ21Async().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(all, Is.Empty);
            Assert.That(single, Is.Null);
            Assert.That(sockets.Count, Is.Zero, "Every candidate is reserved, so no socket may be opened.");
        }
    }

    [Test]
    public static void Discovery_IgnoresASerialNumberAnswerFromTheReservedRange()
    {
        var packet = new byte[] { 0x08, 0x00, Z21Protocol.Header.LAN_GET_SERIAL_NUMBER, 0x00, 0x39, 0x30, 0x00, 0x00 };

        var read = Z21DiscoveryService.TryReadSerialNumberResponse(
            packet, new IPEndPoint(IPAddress.Parse("192.0.2.21"), 21105), out var z21);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(read, Is.False);
            Assert.That(z21, Is.Null);
        }
    }

    [Test]
    public static async Task Runtime_InAHostWithoutSimulatorSupport_LoadsAPersistedSimulatedAssignmentWithoutAnyTraffic()
    {
        var sockets = new SocketCounter();
        using var wrapper = new UdpWrapper(NullLogger<UdpWrapper>.Instance, sockets.Create);
        using var z21 = TestRuntimes.CreateZ21(wrapper, new EventBus(NullLogger<EventBus>.Instance));
        var project = new Project { Name = "Shared solution", Z21 = { IpAddress = "192.0.2.21", Port = 21105 } };
        using var runtimes = new TestRuntimes();
        using var runtime = runtimes.Create(z21, new TestRuntimeOptions { EndpointSource = new ProjectZ21EndpointSource(() => project) });
        await runtime.ActivateProjectAsync(project).ConfigureAwait(false);

        await runtime.ConnectAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(runtime.Current.StatusText, Is.EqualTo(Z21TransportPolicy.SimulatorNotSupportedReason));
            Assert.That(sockets.Count, Is.Zero);
            Assert.That(z21.TrafficMonitor.GetPackets(), Is.Empty, "Not a single datagram may be sent.");
        }
    }

    [Test]
    public static async Task Runtime_WithTheSimulatorOffAtStartup_StaysDisconnectedWithoutAnyTraffic()
    {
        var sockets = new SocketCounter();
        using var wrapper = new UdpWrapper(NullLogger<UdpWrapper>.Instance, sockets.Create);
        using var z21 = TestRuntimes.CreateZ21(wrapper, new EventBus(NullLogger<EventBus>.Instance));
        var project = new Project { Name = "Simulated", Z21 = { IpAddress = "192.0.2.21", Port = 21105 } };
        var source = new ProjectZ21EndpointSource(() => project, transportPolicy: Z21TransportPolicy.FromStartup(false, false, false));
        using var runtimes = new TestRuntimes();
        using var runtime = runtimes.Create(z21, new TestRuntimeOptions { EndpointSource = source });
        await runtime.ActivateProjectAsync(project).ConfigureAwait(false);

        await runtime.StartAsync().ConfigureAwait(false);
        await runtime.ConnectAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(runtime.Current.StatusText, Is.EqualTo(Z21TransportPolicy.SimulatorTurnedOffReason));
            Assert.That(sockets.Count, Is.Zero);
            Assert.That(z21.TrafficMonitor.GetPackets(), Is.Empty);
        }
    }

    [Test]
    public static async Task Z21_ConnectingDirectlyToTheReservedRange_FailsTypedAndSendsNothing()
    {
        var sockets = new SocketCounter();
        using var wrapper = new UdpWrapper(NullLogger<UdpWrapper>.Instance, sockets.Create);
        using var z21 = TestRuntimes.CreateZ21(wrapper, new EventBus(NullLogger<EventBus>.Instance));

        await Assert.ThrowsAsync<ReservedZ21AddressException>(() => z21.ConnectAsync(SimulatedZ21Address.SimulatorAddress)).ConfigureAwait(false);
        await z21.DisconnectAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(sockets.Count, Is.Zero);
            Assert.That(z21.TrafficMonitor.GetPackets(), Is.Empty);
        }
    }

    [Test]
    public static async Task UdpWrapper_ConnectsWithASnapshot_SoAMutatedCallerAddressCannotReachTheReservedRange()
    {
        // 198.51.100.7 (RFC 5737 TEST-NET-2) passes the guard; a UDP connect sends nothing.
        var callerAddress = IPAddress.Parse("198.51.100.7");
        UdpClient? created = null;
        using var wrapper = new UdpWrapper(NullLogger<UdpWrapper>.Instance, () =>
        {
            // The caller rewrites its instance after the guard ran, before the socket connects. The obsolete but
            // still working IPv4 setter IPAddress.Address is the mutation path, reached by reflection.
            typeof(IPAddress).GetProperty("Address")!.SetValue(
                callerAddress, (long)BitConverter.ToUInt32(SimulatedZ21Address.SimulatorAddress.GetAddressBytes()));
            created = new UdpClient();
            return created;
        });

        await wrapper.ConnectAsync(callerAddress).ConfigureAwait(false);
        var remote = (IPEndPoint?)created?.Client.RemoteEndPoint;
        await wrapper.StopAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(callerAddress, Is.EqualTo(SimulatedZ21Address.SimulatorAddress), "The caller really mutated its instance.");
            Assert.That(remote?.Address, Is.EqualTo(IPAddress.Parse("198.51.100.7")), "The socket uses the validated snapshot.");
        }
    }

    private sealed class SocketCounter
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public UdpClient Create()
        {
            Interlocked.Increment(ref _count);
            return new UdpClient();
        }
    }

    private static ILocalIpv4AddressSource LocalAddresses(params IPAddress[] addresses)
    {
        var source = new Mock<ILocalIpv4AddressSource>();
        source.Setup(value => value.GetCandidateLocalIpv4Addresses()).Returns(addresses);
        return source.Object;
    }
}
