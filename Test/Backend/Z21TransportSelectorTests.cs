// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Backend;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Network;
using Moba.Backend.Simulation;

using Moq;

using System.Net;
using System.Net.Sockets;

/// <summary>
/// The WinUI Z21 transport selector fails closed both ways: the simulated Z21 only while the simulator is on,
/// a reserved address never reaches a socket, and simulator-only mode blocks every real Z21 (#476).
/// </summary>
[TestFixture]
internal static partial class Z21TransportSelectorTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly byte[] Handshake = [0x04, 0x00, 0x85, 0x00];

    [TestCase(Z21TransportMode.SimulatorEnabled, "192.0.2.21")]
    [TestCase(Z21TransportMode.SimulatorEnabled, "::ffff:192.0.2.21")]
    [TestCase(Z21TransportMode.SimulatorOnly, "192.0.2.21")]
    public static async Task TheSimulatedZ21_WithTheSimulatorOn_UsesTheSimulator_AndNeverARealTransport(Z21TransportMode mode, string address)
    {
        using var fixture = new Fixture(mode);

        await fixture.Selector.ConnectAsync(IPAddress.Parse(address)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(fixture.Selector.IsConnected, Is.True);
            Assert.That(fixture.Simulated, Is.Not.Null);
            Assert.That(fixture.Simulated!.IsConnected, Is.True);
            Assert.That(fixture.RealTransportsCreated, Is.Zero);
            Assert.That(fixture.Sockets, Is.Zero);
        }
    }

    [TestCase(Z21TransportMode.Off, "192.0.2.21")]
    [TestCase(Z21TransportMode.Off, "192.0.2.22")]
    [TestCase(Z21TransportMode.Off, "::ffff:192.0.2.21")]
    [TestCase(Z21TransportMode.SimulatorEnabled, "192.0.2.22")]
    [TestCase(Z21TransportMode.SimulatorEnabled, "192.0.2.0")]
    [TestCase(Z21TransportMode.SimulatorOnly, "192.0.2.22")]
    public static async Task AReservedAddressTheSimulatorDoesNotServe_FailsTypedWithoutAnyTransport(Z21TransportMode mode, string address)
    {
        using var fixture = new Fixture(mode);

        var failure = await Assert.ThrowsAsync<ReservedZ21AddressException>(
            () => fixture.Selector.ConnectAsync(IPAddress.Parse(address))).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(failure!.Address, Is.EqualTo(IPAddress.Parse(address)));
            Assert.That(fixture.Selector.IsConnected, Is.False);
            Assert.That(fixture.Simulated, Is.Null);
            Assert.That(fixture.RealTransportsCreated, Is.Zero);
            Assert.That(fixture.Sockets, Is.Zero);
        }
    }

    [TestCase("192.168.0.111")]
    [TestCase("10.0.0.5")]
    [TestCase("198.51.100.7")]
    public static async Task ARealAddress_InSimulatorOnlyMode_IsBlockedTypedWithoutAnyTransport(string address)
    {
        using var fixture = new Fixture(Z21TransportMode.SimulatorOnly);

        var failure = await Assert.ThrowsAsync<RealZ21BlockedException>(
            () => fixture.Selector.ConnectAsync(IPAddress.Parse(address))).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(failure!.Address, Is.EqualTo(IPAddress.Parse(address)));
            Assert.That(fixture.Selector.IsConnected, Is.False);
            Assert.That(fixture.Simulated, Is.Null);
            Assert.That(fixture.RealTransportsCreated, Is.Zero);
            Assert.That(fixture.Sockets, Is.Zero);
        }
    }

    [TestCase(Z21TransportMode.Off)]
    [TestCase(Z21TransportMode.SimulatorEnabled)]
    public static async Task ARealAddress_WhileRealZ21sAreAllowed_UsesTheRealTransport_NeverTheSimulator(Z21TransportMode mode)
    {
        var real = new Mock<IUdpClientWrapper>();
        IPAddress? connected = null;
        real.Setup(value => value.ConnectAsync(It.IsAny<IPAddress>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback<IPAddress, int, CancellationToken>((address, _, _) => connected = address)
            .Returns(Task.CompletedTask);
        real.SetupGet(value => value.IsConnected).Returns(() => connected is not null);
        real.Setup(value => value.SendAsync(It.IsAny<byte[]>(), It.IsAny<CancellationToken>(), It.IsAny<int>()))
            .Returns(Task.CompletedTask);
        using var fixture = new Fixture(mode, () => real.Object);
        var callerAddress = IPAddress.Parse("192.168.0.111");

        await fixture.Selector.ConnectAsync(callerAddress, 21106).ConfigureAwait(false);
        await fixture.Selector.SendAsync(Handshake).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(fixture.Selector.IsConnected, Is.True);
            Assert.That(fixture.Simulated, Is.Null);
            Assert.That(connected, Is.EqualTo(callerAddress));
            Assert.That(connected, Is.Not.SameAs(callerAddress), "The real transport gets the validated snapshot.");
            real.Verify(value => value.ConnectAsync(It.IsAny<IPAddress>(), 21106, It.IsAny<CancellationToken>()), Times.Once);
            real.Verify(value => value.SendAsync(Handshake, It.IsAny<CancellationToken>(), It.IsAny<int>()), Times.Once);
        }
    }

    [Test]
    public static async Task AFailingSimulatedConnect_IsReportedTyped_AndNeverFallsBackToTheRealTransport()
    {
        using var fixture = new Fixture(Z21TransportMode.SimulatorEnabled, simulatedConnectFault: new IOException("Injected connect failure."));

        await Assert.ThrowsAsync<IOException>(
            () => fixture.Selector.ConnectAsync(SimulatedZ21Address.SimulatorAddress)).ConfigureAwait(false);
        await Assert.ThrowsAsync<UdpNotConnectedException>(() => fixture.Selector.SendAsync(Handshake)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(fixture.Selector.IsConnected, Is.False);
            Assert.That(fixture.RealTransportsCreated, Is.Zero, "No fallback to a real transport.");
            Assert.That(fixture.Sockets, Is.Zero);
        }
    }

    [Test]
    public static async Task RepliesOfTheSimulatedZ21_ReachTheSelectorsSubscribers()
    {
        using var fixture = new Fixture(Z21TransportMode.SimulatorEnabled);
        var received = new TaskCompletionSource<UdpReceivedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Selector.Received += (_, args) => received.TrySetResult(args);

        await fixture.Selector.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
        await fixture.Selector.SendAsync(Handshake).ConfigureAwait(false);
        var reply = await received.Task.WaitAsync(Timeout).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(reply.Buffer[2], Is.EqualTo(0x84), "LAN_SYSTEMSTATE_DATACHANGED answers the handshake.");
            Assert.That(reply.RemoteEndPoint.Address, Is.EqualTo(SimulatedZ21Address.SimulatorAddress));
        }
    }

    [Test]
    public static async Task BeforeAnyConnect_SendFailsClosed_AndStopIsHarmless()
    {
        using var fixture = new Fixture(Z21TransportMode.SimulatorEnabled);

        await Assert.ThrowsAsync<UdpNotConnectedException>(() => fixture.Selector.SendAsync(Handshake)).ConfigureAwait(false);
        await fixture.Selector.StopAsync().ConfigureAwait(false);
        await Assert.ThrowsAsync<ArgumentNullException>(() => fixture.Selector.ConnectAsync(null!)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(fixture.Selector.IsConnected, Is.False);
            Assert.That(fixture.RealTransportsCreated, Is.Zero);
        }
    }

    [Test]
    public static async Task SwitchingFromTheRealToTheSimulatedZ21_StopsTheRealTransportFirst_AndDisposeDisposesBoth()
    {
        var real = new Mock<IUdpClientWrapper>();
        real.Setup(value => value.ConnectAsync(It.IsAny<IPAddress>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        real.Setup(value => value.StopAsync()).Returns(Task.CompletedTask);
        var fixture = new Fixture(Z21TransportMode.SimulatorEnabled, () => real.Object);

        await fixture.Selector.ConnectAsync(IPAddress.Parse("192.168.0.111")).ConfigureAwait(false);
        await fixture.Selector.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
        fixture.Dispose();

        using (Assert.EnterMultipleScope())
        {
            real.Verify(value => value.StopAsync(), Times.Once);
            real.Verify(value => value.Dispose(), Times.Once);
            Assert.That(fixture.Simulated!.IsConnected, Is.False, "Dispose ends the simulated session too.");
            Assert.That(fixture.Selector.IsConnected, Is.False);
        }
    }

    [Test]
    public static async Task Dispose_DisposesEveryTransport_EvenWhenOneFails_AndLogsEachFailureWithoutThrowing()
    {
        var real = new Mock<IUdpClientWrapper>();
        real.Setup(value => value.ConnectAsync(It.IsAny<IPAddress>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        real.Setup(value => value.StopAsync()).Returns(Task.CompletedTask);
        real.Setup(value => value.Dispose()).Throws(new InvalidOperationException("real dispose failed"));
        var simulated = new Mock<IUdpClientWrapper>();
        simulated.Setup(value => value.ConnectAsync(It.IsAny<IPAddress>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        simulated.Setup(value => value.Dispose()).Throws(new IOException("simulated dispose failed"));
        var logger = new Mock<ILogger<Z21TransportSelector>>();
        logger.Setup(value => value.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        var selector = new Z21TransportSelector(
            new Z21TransportPolicy(Z21TransportMode.SimulatorEnabled), () => real.Object, () => simulated.Object, logger.Object);
        await selector.ConnectAsync(IPAddress.Parse("192.168.0.111")).ConfigureAwait(false);
        await selector.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);

        Assert.DoesNotThrow(selector.Dispose);
        selector.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => selector.ConnectAsync(SimulatedZ21Address.SimulatorAddress)).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            real.Verify(value => value.Dispose(), Times.Once);
            simulated.Verify(value => value.Dispose(), Times.Once);
            logger.Verify(value => value.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.Is<Exception>(ex => ex is InvalidOperationException || ex is IOException),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Exactly(2));
            Assert.That(selector.IsConnected, Is.False);
        }
    }

    [Test]
    public static void Constructor_RefusesMissingDependencies()
    {
        var policy = Z21TransportPolicy.Off;
        static IUdpClientWrapper CreateTransport() => new Mock<IUdpClientWrapper>().Object;

        using (Assert.EnterMultipleScope())
        {
            Assert.Throws<ArgumentNullException>(() => _ = new Z21TransportSelector(null!, CreateTransport, CreateTransport));
            Assert.Throws<ArgumentNullException>(() => _ = new Z21TransportSelector(policy, null!, CreateTransport));
            Assert.Throws<ArgumentNullException>(() => _ = new Z21TransportSelector(policy, CreateTransport, null!));
        }
    }

    /// <summary>A selector over a real <see cref="UdpWrapper"/> with counted sockets and a real simulated transport.</summary>
    private sealed partial class Fixture : IDisposable
    {
        private int _realTransports;
        private int _sockets;

        public Fixture(Z21TransportMode mode, Func<IUdpClientWrapper>? createReal = null, Exception? simulatedConnectFault = null)
        {
            Selector = new Z21TransportSelector(
                new Z21TransportPolicy(mode),
                () =>
                {
                    Interlocked.Increment(ref _realTransports);
                    return createReal?.Invoke() ?? new UdpWrapper(NullLogger<UdpWrapper>.Instance, CreateSocket);
                },
                () =>
                {
                    Simulated = new SimulatedZ21Transport(
                        NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System)
                    {
                        ConnectFault = simulatedConnectFault
                    };
                    return Simulated;
                });
        }

        public Z21TransportSelector Selector { get; }

        public SimulatedZ21Transport? Simulated { get; private set; }

        public int RealTransportsCreated => Volatile.Read(ref _realTransports);

        public int Sockets => Volatile.Read(ref _sockets);

        public void Dispose() => Selector.Dispose();

        private UdpClient CreateSocket()
        {
            Interlocked.Increment(ref _sockets);
            return new UdpClient();
        }
    }
}
