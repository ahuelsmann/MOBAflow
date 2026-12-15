// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Backend;

using Moba.Backend.Discovery;
using Moba.Backend.Simulation;

using System.Net.Sockets;

using Moq;

/// <summary>
/// The Z21 finder lists the simulated Z21 only while the simulator is on, never picks it automatically, and in
/// simulator-only mode never searches the physical network (#476).
/// </summary>
[TestFixture]
internal static class SimulatedZ21DiscoveryServiceTests
{
    private static readonly DiscoveredZ21 Real = new("192.168.0.111", 21105, 1001);

    [Test]
    public static async Task SimulatorOff_PassesThePhysicalSearchThroughUnchanged()
    {
        var physical = Physical();
        var discovery = new SimulatedZ21DiscoveryService(Z21TransportPolicy.Off, physical.Object);

        var all = await discovery.DiscoverAllAsync().ConfigureAwait(false);
        var single = await discovery.DiscoverZ21Async("192.168.0.111").ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(all, Is.EqualTo(new[] { Real }));
            Assert.That(single, Is.EqualTo("192.168.0.111"));
        }
    }

    [Test]
    public static async Task SimulatorEnabled_ListsTheSimulatedZ21LastNextToThePhysicalResults()
    {
        var physical = Physical();
        var discovery = new SimulatedZ21DiscoveryService(new Z21TransportPolicy(Z21TransportMode.SimulatorEnabled), physical.Object);

        var all = await discovery.DiscoverAllAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(all, Is.EqualTo(new[] { Real, SimulatedZ21DiscoveryService.SimulatedZ21 }));
            Assert.That(SimulatedZ21DiscoveryService.SimulatedZ21.IpAddress, Is.EqualTo("192.0.2.21"));
            Assert.That(SimulatedZ21DiscoveryService.SimulatedZ21.Port, Is.EqualTo(21105));
            Assert.That(SimulatedZ21DiscoveryService.SimulatedZ21.SerialNumber, Is.EqualTo(SimulatedZ21Device.SerialNumber));
        }
    }

    [TestCase(Z21TransportMode.Off)]
    [TestCase(Z21TransportMode.SimulatorEnabled)]
    public static async Task SingleTargetDiscovery_NeverReturnsTheSimulatedZ21(Z21TransportMode mode)
    {
        var physical = Physical();
        physical.Setup(value => value.DiscoverZ21Async(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);
        var discovery = new SimulatedZ21DiscoveryService(new Z21TransportPolicy(mode), physical.Object);

        var found = await discovery.DiscoverZ21Async("192.0.2.21").ConfigureAwait(false);

        Assert.That(found, Is.Null);
    }

    [Test]
    public static async Task SimulatorOnly_ListsOnlyTheSimulatedZ21_AndNeverSearchesThePhysicalNetwork()
    {
        var physical = new Mock<IZ21DiscoveryService>(MockBehavior.Strict);
        var discovery = new SimulatedZ21DiscoveryService(new Z21TransportPolicy(Z21TransportMode.SimulatorOnly), physical.Object);

        var all = await discovery.DiscoverAllAsync().ConfigureAwait(false);
        var single = await discovery.DiscoverZ21Async("192.168.0.111").ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(all, Is.EqualTo(new[] { SimulatedZ21DiscoveryService.SimulatedZ21 }));
            Assert.That(single, Is.Null, "Simulator-only mode never picks a Z21 automatically.");
            physical.VerifyNoOtherCalls();
        }
    }

    [Test]
    public static async Task SimulatorEnabled_StillListsTheSimulatedZ21_WhenTheNetworkSearchFails()
    {
        var socketFailure = new SocketException(10050);
        var operationFailure = new InvalidOperationException("No local IPv4 address.");

        var afterSocketFailure = await SearchFailureOf(socketFailure).ConfigureAwait(false);
        var afterOperationFailure = await SearchFailureOf(operationFailure).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(afterSocketFailure.Found, Is.EqualTo(new[] { SimulatedZ21DiscoveryService.SimulatedZ21 }));
            Assert.That(afterSocketFailure.InnerException, Is.SameAs(socketFailure));
            Assert.That(afterOperationFailure.Found, Is.EqualTo(new[] { SimulatedZ21DiscoveryService.SimulatedZ21 }));
            Assert.That(afterOperationFailure.InnerException, Is.SameAs(operationFailure));
            Assert.That(afterOperationFailure.Message, Is.EqualTo(operationFailure.Message));
        }
    }

    [Test]
    public static async Task SimulatorOff_LetsANetworkSearchFailureThroughUnchanged()
    {
        var failure = new SocketException(10050);
        var physical = new Mock<IZ21DiscoveryService>();
        physical.Setup(value => value.DiscoverAllAsync(It.IsAny<CancellationToken>())).ThrowsAsync(failure);
        var discovery = new SimulatedZ21DiscoveryService(Z21TransportPolicy.Off, physical.Object);

        var thrown = await Assert.ThrowsAsync<SocketException>(() => discovery.DiscoverAllAsync()).ConfigureAwait(false);

        Assert.That(thrown, Is.SameAs(failure));
    }

    [Test]
    public static async Task SimulatorEnabled_DoesNotHideACancelledNetworkSearch()
    {
        var physical = new Mock<IZ21DiscoveryService>();
        physical.Setup(value => value.DiscoverAllAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());
        var discovery = new SimulatedZ21DiscoveryService(new Z21TransportPolicy(Z21TransportMode.SimulatorEnabled), physical.Object);

        await Assert.ThrowsAsync<OperationCanceledException>(() => discovery.DiscoverAllAsync()).ConfigureAwait(false);
    }

    [Test]
    public static void ASearchFailureRefusesMissingDetails()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.Throws<ArgumentNullException>(() => _ = new Z21NetworkSearchFailedException((IReadOnlyList<DiscoveredZ21>)null!, new SocketException(10050)));
            Assert.Throws<ArgumentNullException>(() => _ = new Z21NetworkSearchFailedException(Array.Empty<DiscoveredZ21>(), null!));
        }
    }

    [Test]
    public static async Task ACancelledSearch_FailsClosedInEveryMode()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync().ConfigureAwait(false);
        var discovery = new SimulatedZ21DiscoveryService(
            new Z21TransportPolicy(Z21TransportMode.SimulatorOnly), new Mock<IZ21DiscoveryService>(MockBehavior.Strict).Object);

        await Assert.ThrowsAsync<OperationCanceledException>(() => discovery.DiscoverAllAsync(cancelled.Token)).ConfigureAwait(false);
        await Assert.ThrowsAsync<OperationCanceledException>(() => discovery.DiscoverZ21Async(null, cancelled.Token)).ConfigureAwait(false);
    }

    [Test]
    public static void Constructor_RefusesMissingDependencies()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.Throws<ArgumentNullException>(() => _ = new SimulatedZ21DiscoveryService(null!, Physical().Object));
            Assert.Throws<ArgumentNullException>(() => _ = new SimulatedZ21DiscoveryService(Z21TransportPolicy.Off, null!));
        }
    }

    private static async Task<Z21NetworkSearchFailedException> SearchFailureOf(Exception failure)
    {
        var physical = new Mock<IZ21DiscoveryService>();
        physical.Setup(value => value.DiscoverAllAsync(It.IsAny<CancellationToken>())).ThrowsAsync(failure);
        var discovery = new SimulatedZ21DiscoveryService(new Z21TransportPolicy(Z21TransportMode.SimulatorEnabled), physical.Object);
        try
        {
            await discovery.DiscoverAllAsync().ConfigureAwait(false);
        }
        catch (Z21NetworkSearchFailedException searchFailure)
        {
            return searchFailure;
        }

        throw new AssertionException("The failed network search was not reported.");
    }

    private static Mock<IZ21DiscoveryService> Physical()
    {
        var physical = new Mock<IZ21DiscoveryService>();
        physical.Setup(value => value.DiscoverAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync((DiscoveredZ21[])[Real]);
        physical.Setup(value => value.DiscoverZ21Async("192.168.0.111", It.IsAny<CancellationToken>())).ReturnsAsync("192.168.0.111");
        return physical;
    }
}
