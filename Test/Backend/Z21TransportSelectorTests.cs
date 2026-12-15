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
    public static async Task AStopDuringASimulatorToRealSwitch_LeavesNoOpenSocketAfterItReturned()
    {
        using var simulated = new FakeTransport { HoldStop = true };
        UdpWrapper? real = null;
        var sockets = 0;
        using var selector = new Z21TransportSelector(
            new Z21TransportPolicy(Z21TransportMode.SimulatorEnabled),
            () => real = new UdpWrapper(NullLogger<UdpWrapper>.Instance, () =>
            {
                Interlocked.Increment(ref sockets);
                return new UdpClient();
            }),
            () => simulated);
        await selector.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);

        // The switch waits for the simulator to stop; a Stop arrives meanwhile.
        var toReal = selector.ConnectAsync(IPAddress.Parse("198.51.100.7"));
        await simulated.StopStarted.Task.WaitAsync(Timeout).ConfigureAwait(false);
        var stop = selector.StopAsync();
        simulated.ReleaseStop();
        await stop.WaitAsync(Timeout).ConfigureAwait(false);
        var stopReturnedWithOpenSocket = real?.IsConnected == true;
        await toReal.WaitAsync(Timeout).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(stopReturnedWithOpenSocket, Is.False, "No socket is open once StopAsync returned.");
            Assert.That(real?.IsConnected ?? false, Is.False, "The earlier reconnect never opens a socket after the Stop.");
            Assert.That(selector.IsConnected, Is.False);
            Assert.That(simulated.IsConnected, Is.False);
        }
    }

    [Test]
    public static async Task OverlappingSwitches_EndInTheStateOfTheLastCall_WithoutALeakedConnection()
    {
        using var real = new FakeTransport();
        using var simulated = new FakeTransport();
        using var selector = new Z21TransportSelector(
            new Z21TransportPolicy(Z21TransportMode.SimulatorEnabled), () => real, () => simulated);
        await selector.ConnectAsync(IPAddress.Parse("198.51.100.7")).ConfigureAwait(false);
        real.HoldStop = true;

        var toSimulator = selector.ConnectAsync(SimulatedZ21Address.SimulatorAddress);
        await real.StopStarted.Task.WaitAsync(Timeout).ConfigureAwait(false);
        var backToReal = selector.ConnectAsync(IPAddress.Parse("198.51.100.7"));
        real.HoldStop = false;
        real.ReleaseStop();
        await Task.WhenAll(toSimulator, backToReal).WaitAsync(Timeout).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(real.IsConnected, Is.True, "The last call connected the real Z21.");
            Assert.That(simulated.IsConnected, Is.False, "The simulator of the earlier call is stopped again.");
            Assert.That(selector.IsConnected, Is.True);
            Assert.That(real.Connects, Is.EqualTo(2));
            Assert.That(simulated.Connects, Is.EqualTo(1));
        }
    }

    [Test]
    public static async Task ADisposeThatOvertakesAPendingSwitch_FailsTheSwitch_AndOpensNoSocket()
    {
        using var simulated = new FakeTransport { HoldStop = true };
        var realCreated = 0;
        using var selector = new Z21TransportSelector(
            new Z21TransportPolicy(Z21TransportMode.SimulatorEnabled),
            () =>
            {
                Interlocked.Increment(ref realCreated);
                return new FakeTransport();
            },
            () => simulated);
        await selector.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);

        var toReal = selector.ConnectAsync(IPAddress.Parse("198.51.100.7"));
        await simulated.StopStarted.Task.WaitAsync(Timeout).ConfigureAwait(false);
        selector.Dispose();
        simulated.ReleaseStop();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => toReal.WaitAsync(Timeout)).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Volatile.Read(ref realCreated), Is.Zero, "The overtaken switch never builds the real transport.");
            Assert.That(simulated.Disposed, Is.True);
            Assert.That(selector.IsConnected, Is.False);
        }
    }

    [Test]
    public static async Task AStopFromInsideTheSelectorsOwnCallback_DoesNotWaitForItself()
    {
        using var fixture = new Fixture(Z21TransportMode.SimulatorEnabled);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? connectFailure = null;
        fixture.Selector.Received += (_, _) =>
        {
            try
            {
                fixture.Selector.ConnectAsync(SimulatedZ21Address.SimulatorAddress).GetAwaiter().GetResult();
            }
            catch (InvalidOperationException ex)
            {
                connectFailure = ex;
            }

            fixture.Selector.StopAsync().GetAwaiter().GetResult();
            stopped.TrySetResult();
        };
        await fixture.Selector.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);

        await fixture.Selector.SendAsync(Handshake).ConfigureAwait(false);
        await stopped.Task.WaitAsync(Timeout).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(connectFailure, Is.InstanceOf<InvalidOperationException>(), "A connect from inside the callback fails instead of deadlocking.");
            Assert.That(fixture.Selector.IsConnected, Is.False);
        }
    }

    [Test]
    public static async Task Dispose_DisposesEveryTransport_EvenWhenTheLoggerFails()
    {
        using var real = new FakeTransport { DisposeFault = new InvalidOperationException("real dispose failed") };
        using var simulated = new FakeTransport { DisposeFault = new IOException("simulated dispose failed") };
        var logger = new ThrowingLogger();
        using var selector = new Z21TransportSelector(
            new Z21TransportPolicy(Z21TransportMode.SimulatorEnabled), () => real, () => simulated, logger);
        await selector.ConnectAsync(IPAddress.Parse("198.51.100.7")).ConfigureAwait(false);
        await selector.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);

        Assert.DoesNotThrow(selector.Dispose);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(real.Disposed, Is.True);
            Assert.That(simulated.Disposed, Is.True, "A failing logger never skips the next transport.");
            Assert.That(logger.Calls, Is.EqualTo(2), "Each dispose failure was reported.");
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

    /// <summary>A transport that records its state and can hold a stop until the test releases it.</summary>
    private sealed partial class FakeTransport : IUdpClientWrapper
    {
        private TaskCompletionSource _stopGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _connects;
        private volatile bool _connected;

        public event EventHandler<UdpReceivedEventArgs>? Received;

        public bool HoldStop { get; set; }

        public Exception? DisposeFault { get; init; }

        public TaskCompletionSource StopStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsConnected => _connected;

        public int Connects => Volatile.Read(ref _connects);

        public bool Disposed { get; private set; }

        public Task ConnectAsync(IPAddress address, int port = 21105, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(Disposed, this);
            Interlocked.Increment(ref _connects);
            _connected = true;
            return Task.CompletedTask;
        }

        public Task SendAsync(byte[] data, CancellationToken cancellationToken = default, int maxRetries = 3)
        {
            Received?.Invoke(this, new UdpReceivedEventArgs(data, new IPEndPoint(IPAddress.Loopback, port: 21105)));
            return Task.CompletedTask;
        }

        public async Task StopAsync()
        {
            if (HoldStop)
            {
                // Capture the gate before signalling, so a ReleaseStop right after the signal completes this gate.
                var gate = _stopGate;
                StopStarted.TrySetResult();
                await gate.Task.ConfigureAwait(false);
            }

            _connected = false;
        }

        public void ReleaseStop()
        {
            var gate = _stopGate;
            _stopGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            gate.TrySetResult();
        }

        public void Dispose()
        {
            var first = !Disposed;
            Disposed = true;
            _connected = false;

            // Fails only on the first call, like a transport whose cleanup broke once.
            if (first && DisposeFault is not null)
            {
                throw DisposeFault;
            }
        }
    }

    /// <summary>A logger that fails on every entry.</summary>
    private sealed class ThrowingLogger : ILogger<Z21TransportSelector>
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Interlocked.Increment(ref _calls);
            throw new InvalidOperationException("logger failed");
        }
    }
}
