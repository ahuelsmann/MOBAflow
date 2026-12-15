// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Backend;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend;
using Moba.Backend.Discovery;
using Moba.Backend.Network;
using Moba.Backend.Service.ProjectRuntimes;
using Moba.Backend.Simulation;
using Moba.Common.Discovery;
using Moba.Common.Events;
using Moba.Domain;
using Moba.Test.Helpers;

using Moq;

using System.Net;
using System.Net.Sockets;

/// <summary>
/// A loaded solution with one simulated and two real projects in simulator-only mode: the simulated project
/// connects, the real ones show the blocked reason, and not a single real socket exists across startup,
/// auto-connect, recovery and discovery (#476).
/// </summary>
[TestFixture]
internal static class SimulatorOnlyMixedSolutionTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly Z21TransportPolicy SimulatorOnly = new(Z21TransportMode.SimulatorOnly);

    [Test]
    public static async Task StartupAutoConnectRecoveryAndDiscovery_ConnectOnlyTheSimulatedProject_WithZeroRealSockets()
    {
        var fixture = new Fixture();
        await using var lifetime = fixture.ConfigureAwait(false);
        var host = fixture.Host;
        var z21s = fixture.Z21s;
        var simulated = TestProjectRuntimeHost.Project("A simulated", "192.0.2.21");
        var station = TestProjectRuntimeHost.Project("B station", "192.168.0.111");
        var yard = TestProjectRuntimeHost.Project("C yard", "10.0.0.5");
        string? Status(Project project) => host.Get(project.Id)?.Runtime.Current.StatusText;

        // Startup and the first auto-connect attempt of every project.
        await host.LoadAsync((Project[])[simulated, station, yard]).ConfigureAwait(false);
        await WaitUntilAsync(() => host.Get(simulated.Id)!.IsConnected).ConfigureAwait(false);
        await WaitUntilAsync(() => Status(station) == Z21TransportPolicy.RealZ21BlockedReason
            && Status(yard) == Z21TransportPolicy.RealZ21BlockedReason).ConfigureAwait(false);

        // A later auto-connect round of the blocked projects.
        await host.Get(station.Id)!.Runtime.ConnectAsync().ConfigureAwait(false);
        await host.Get(yard.Id)!.Runtime.ConnectAsync().ConfigureAwait(false);

        // Recovery: the simulated Z21 recovers in process; a real Z21 is refused before any transport.
        await z21s[0].RecoverConnectionAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
        await Assert.ThrowsAsync<RealZ21BlockedException>(
            () => z21s[1].RecoverConnectionAsync(IPAddress.Parse("192.168.0.111"))).ConfigureAwait(false);
        await Assert.ThrowsAsync<RealZ21BlockedException>(
            () => z21s[2].RecoverConnectionAsync(IPAddress.Parse("10.0.0.5"))).ConfigureAwait(false);

        // Discovery: only the simulated Z21, the physical scan never runs.
        var localAddresses = new Mock<ILocalIpv4AddressSource>();
        localAddresses.Setup(value => value.GetCandidateLocalIpv4Addresses()).Returns((IPAddress[])[IPAddress.Parse("192.168.0.5")]);
        var discovery = new SimulatedZ21DiscoveryService(
            SimulatorOnly, new Z21DiscoveryService(localAddresses.Object, fixture.CreateSocket));
        var found = await discovery.DiscoverAllAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(z21s, Has.Count.EqualTo(3), "Each project has its own Z21 connection.");
            Assert.That(host.Get(simulated.Id)!.IsConnected, Is.True);
            Assert.That(host.Get(station.Id)!.IsConnected, Is.False);
            Assert.That(host.Get(yard.Id)!.IsConnected, Is.False);
            Assert.That(Status(station), Is.EqualTo(Z21TransportPolicy.RealZ21BlockedReason));
            Assert.That(Status(yard), Is.EqualTo(Z21TransportPolicy.RealZ21BlockedReason));
            Assert.That(z21s[1].TrafficMonitor.GetPackets(), Is.Empty, "Not a single datagram to a real Z21.");
            Assert.That(z21s[2].TrafficMonitor.GetPackets(), Is.Empty, "Not a single datagram to a real Z21.");
            Assert.That(found, Is.EqualTo(new[] { SimulatedZ21DiscoveryService.SimulatedZ21 }));
            Assert.That(fixture.RealTransports, Is.Zero, "No real transport was ever built.");
            Assert.That(fixture.Sockets, Is.Zero, "No real socket was ever opened.");
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail("The condition was not reached in time.");
            }

            await Task.Delay(20).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// A real <see cref="ProjectRuntimeHost"/> whose Z21 connections use the production client over the transport
    /// selector in simulator-only mode, with counted real transports and sockets.
    /// </summary>
    private sealed class Fixture : IAsyncDisposable
    {
        private readonly Z21ConnectionRegistry _registry;
        private int _sockets;
        private int _realTransports;

        public Fixture()
        {
            var applicationBus = new EventBus(NullLogger<EventBus>.Instance);
            _registry = new Z21ConnectionRegistry(
                () => new ForwardingEventBus(new EventBus(NullLogger<EventBus>.Instance), applicationBus),
                bus =>
                {
                    var z21 = TestRuntimes.CreateZ21(CreateSelector(), bus);
                    Z21s.Add(z21);
                    return z21;
                });
            var defaults = TestProjectRuntimeHost.CreateServices();
            var services = new ProjectRuntimeServices
            {
                Settings = defaults.Settings,
                ActionExecutor = defaults.ActionExecutor,
                WorkflowDependencies = defaults.WorkflowDependencies,
                SharedExecutionContext = defaults.SharedExecutionContext,
                StopTransitionService = defaults.StopTransitionService,
                RuntimeStateStore = defaults.RuntimeStateStore,
                TimeProvider = defaults.TimeProvider,
                LoggerFactory = defaults.LoggerFactory,
                CounterPersistence = defaults.CounterPersistence,
                TransportPolicy = SimulatorOnly
            };
            Host = new ProjectRuntimeHost(
                new ProjectRuntimeFactory(_registry, services),
                NullLogger<ProjectRuntimeHost>.Instance,
                new Moba.Backend.Service.Validation.LocomotiveTrainReferenceAnalyzer());
        }

        public ProjectRuntimeHost Host { get; }

        /// <summary>The Z21 connections in the order the projects were loaded.</summary>
        public List<Z21> Z21s { get; } = [];

        public int Sockets => Volatile.Read(ref _sockets);

        public int RealTransports => Volatile.Read(ref _realTransports);

        public UdpClient CreateSocket()
        {
            Interlocked.Increment(ref _sockets);
            return new UdpClient();
        }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync().ConfigureAwait(false);
            await _registry.DisposeAsync().ConfigureAwait(false);
        }

        private Z21TransportSelector CreateSelector() => new(
            SimulatorOnly,
            () =>
            {
                Interlocked.Increment(ref _realTransports);
                return new UdpWrapper(NullLogger<UdpWrapper>.Instance, CreateSocket);
            },
            () => new SimulatedZ21Transport(NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System));
    }
}
