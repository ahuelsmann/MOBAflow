// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Backend;

using Moba.Test.Helpers;

using Moba.Backend;
using Moba.Backend.Interface;
using Moba.Backend.Protocol;
using Moba.Backend.Service;
using Moba.Common.Configuration;
using Moba.Common.Events;
using Moba.Test.Mocks;

using Microsoft.Extensions.Logging.Abstractions;

using Moq;

/// <summary>
/// Verifies track power synchronization behavior between runtime commands and Z21 status events.
/// </summary>
[TestFixture]
internal sealed partial class MobaRuntimeServiceTrackPowerTests : IDisposable
{
    private readonly TestRuntimes _runtimes = new();

    public void Dispose() => _runtimes.Dispose();

    [Test]
    public async Task SetTrackPowerAsync_OnlySendsCommand_StateChangesOnSystemStateEvent()
    {
        var z21Mock = CreateZ21Mock();
        using var runtime = CreateRuntime(z21Mock.Object);

        Assert.That(runtime.Current.IsTrackPowerOn, Is.False);

        await runtime.SetTrackPowerAsync(true);

        z21Mock.Verify(z => z.SetTrackPowerOnAsync(It.IsAny<CancellationToken>()), Times.Once);
        Assert.That(runtime.Current.IsTrackPowerOn, Is.False, "State must wait for a Z21 confirmation event.");

        z21Mock.Raise(
            z => z.OnSystemStateChanged += null,
            new SystemState
            {
                // Bit 1 not set => track power ON
                CentralState = 0x00
            });

        Assert.That(runtime.Current.IsTrackPowerOn, Is.True);
    }

    [Test]
    public void ExternalTrackPowerStatus_FromXBusUpdatesRuntimeWithoutSendingCommands()
    {
        var z21Mock = CreateZ21Mock();
        using var runtime = CreateRuntime(z21Mock.Object);

        z21Mock.Raise(
            z => z.OnXBusStatusChanged += null,
            new XBusStatus(emergencyStop: false, trackOff: false, shortCircuit: false, programming: false));

        Assert.That(runtime.Current.IsTrackPowerOn, Is.True);

        z21Mock.Raise(
            z => z.OnXBusStatusChanged += null,
            new XBusStatus(emergencyStop: false, trackOff: true, shortCircuit: false, programming: false));

        Assert.That(runtime.Current.IsTrackPowerOn, Is.False);
        z21Mock.Verify(z => z.SetTrackPowerOnAsync(It.IsAny<CancellationToken>()), Times.Never);
        z21Mock.Verify(z => z.SetTrackPowerOffAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task Constructor_DoesNotStartZ21AutoConnect()
    {
        var z21Mock = CreateZ21Mock();

        using var runtime = CreateRuntime(z21Mock.Object, new AppSettings());
        await runtime.ActivateProjectAsync(Layout).ConfigureAwait(false);

        z21Mock.Verify(
            z => z.ConnectAsync(It.IsAny<System.Net.IPAddress>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Test]
    public async Task StartAsync_QueuesZ21AutoConnectWithoutWaitingAndOnlyOnce()
    {
        var z21Mock = CreateZ21Mock();
        var connectAttempted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var connectRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        z21Mock.Setup(z => z.ConnectAsync(It.IsAny<System.Net.IPAddress>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback(() => connectAttempted.SetResult())
            .Returns(connectRelease.Task);

        using var runtime = CreateRuntime(
            z21Mock.Object,
            new AppSettings
            {
                Z21 = new Z21Settings { AutoConnectRetryIntervalSeconds = 60 }
            });
        await runtime.ActivateProjectAsync(Layout).ConfigureAwait(false);

        var startTask = runtime.StartAsync();

        var completedTask = await Task.WhenAny(startTask, Task.Delay(200));
        Assert.That(completedTask, Is.SameAs(startTask), "Runtime startup must not wait for the first Z21 connection attempt.");
        await startTask;
        await connectAttempted.Task;

        await runtime.StartAsync();

        z21Mock.Verify(
            z => z.ConnectAsync(It.IsAny<System.Net.IPAddress>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Once);

        connectRelease.SetResult();
    }

    [Test]
    public void ConnectionWithoutAPowerReport_LeavesTrackPowerUnknown()
    {
        var z21 = CreateZ21Mock();
        using var runtime = CreateRuntime(z21.Object);

        RaiseConnected(z21, true);
        z21.Raise(z => z.OnVersionInfoChanged += null, new Moba.Backend.Model.Z21VersionInfo { SerialNumber = 123456 });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(runtime.Current.IsConnected, Is.True);
            Assert.That(runtime.Current.IsTrackPowerKnown, Is.False);
        }
    }

    [TestCase((byte)0x00, true, TestName = "{m}(On)")]
    [TestCase((byte)0x02, false, TestName = "{m}(Off)")]
    public void SystemState_MakesTrackPowerKnown(byte centralState, bool expectedOn)
    {
        var z21 = CreateZ21Mock();
        using var runtime = CreateRuntime(z21.Object);

        z21.Raise(z => z.OnSystemStateChanged += null, new SystemState { CentralState = centralState });

        AssertTrackPower(runtime, isKnown: true, isOn: expectedOn);
    }

    [Test]
    public void XBusStatus_MakesTrackPowerKnownOnlyWhenItReportsPower([Values] bool isReported)
    {
        var z21 = CreateZ21Mock();
        using var runtime = CreateRuntime(z21.Object);
        RaiseConnected(z21, true);

        z21.Raise(z => z.OnXBusStatusChanged += null, Status(trackOff: true) with { ReportsTrackPower = isReported });

        AssertTrackPower(runtime, isKnown: isReported, isOn: false);
    }

    [Test]
    public void LosingTheConnection_MakesTrackPowerUnknownUntilTheNextReport([Values] bool isConnectionLost)
    {
        var z21 = CreateZ21Mock();
        using var runtime = CreateRuntime(z21.Object);
        ConnectWithPowerOn(z21);

        if (isConnectionLost) z21.Raise(z => z.OnConnectionLost += null);
        else RaiseConnected(z21, false);
        var afterLoss = runtime.Current.IsTrackPowerKnown;
        RaiseConnected(z21, true);
        var afterReconnect = runtime.Current.IsTrackPowerKnown;
        RaisePowerOn(z21);

        Assert.That((afterLoss, afterReconnect), Is.EqualTo((false, false)));
        AssertTrackPower(runtime, isKnown: true, isOn: true);
    }

    [Test]
    public async Task ManualDisconnect_MakesTrackPowerUnknown()
    {
        var z21 = CreateZ21Mock();
        using var runtime = CreateRuntime(z21.Object);
        ConnectWithPowerOn(z21);

        // The mock raises no callback, so only the command itself can clear the status.
        await runtime.DisconnectAsync().ConfigureAwait(false);

        AssertTrackPower(runtime, isKnown: false, isOn: false);
    }

    [Test]
    public void PowerReportWhileDisconnected_DoesNotMakeTrackPowerKnown()
    {
        var z21 = CreateZ21Mock();
        using var runtime = CreateRuntime(z21.Object);
        ConnectWithPowerOn(z21);
        RaiseConnected(z21, false);

        RaisePowerOn(z21);
        var whileDisconnected = runtime.Current.IsTrackPowerKnown;
        RaiseConnected(z21, true);

        Assert.That((whileDisconnected, runtime.Current.IsTrackPowerKnown), Is.EqualTo((false, false)));
    }

    [Test]
    public void SystemStateWhileDisconnected_SetsConnectedAndKnownTogether()
    {
        var z21 = CreateZ21Mock();
        using var runtime = CreateRuntime(z21.Object);
        ConnectWithPowerOn(z21);
        RaiseConnected(z21, false);

        z21.Raise(z => z.OnSystemStateChanged += null, new SystemState { CentralState = 0x00 });

        Assert.That(runtime.Current.IsConnected, Is.True);
        AssertTrackPower(runtime, isKnown: true, isOn: true);
    }

    [Test]
    public async Task NewConnectionAttemptWhileConnected_MakesTrackPowerUnknownUntilAReport()
    {
        var z21 = CreateZ21Mock();
        using var runtime = CreateRuntime(z21.Object);
        await runtime.ActivateProjectAsync(Layout).ConfigureAwait(false);
        ConnectWithPowerOn(z21);

        await runtime.ConnectAsync().ConfigureAwait(false);
        RaiseConnected(z21, true);
        var afterReplyWithoutPower = runtime.Current.IsTrackPowerKnown;
        RaisePowerOn(z21);

        z21.Verify(z => z.ConnectAsync(It.IsAny<System.Net.IPAddress>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.That(afterReplyWithoutPower, Is.False);
        AssertTrackPower(runtime, isKnown: true, isOn: true);
    }

    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x00, 0x81, 0x00, 0x81 }, TestName = "{m}(EmergencyStop)")]
    [TestCase(new byte[] { 0x07, 0x00, 0x40, 0x00, 0x61, 0x02, 0x63 }, TestName = "{m}(ProgrammingMode)")]
    public async Task PartialFrame_KeepsKnowledgeButDoesNotGiveItToARuntimeThatTakesOver(byte[] partialFrame)
    {
        byte[] trackPowerOn = [0x07, 0x00, 0x40, 0x00, 0x61, 0x01, 0x60];
        using var udp = new FakeUdpClientWrapper();
        using var z21 = TestRuntimes.CreateZ21(udp, new EventBus(NullLogger<EventBus>.Instance));
        using (var first = CreateRuntime(z21))
        {
            udp.RaiseReceived(trackPowerOn);
            udp.RaiseReceived(partialFrame);
            AssertTrackPower(first, isKnown: true, isOn: true);
        }

        using var second = CreateRuntime(z21);
        await second.StartAsync().ConfigureAwait(false);
        udp.RaiseReceived(partialFrame);
        var afterPartialFrame = second.Current.IsTrackPowerKnown;
        udp.RaiseReceived(trackPowerOn);

        Assert.That(afterPartialFrame, Is.False);
        AssertTrackPower(second, isKnown: true, isOn: true);
    }

    [Test]
    public async Task ReportWhileAnAttemptStarts_DoesNotSurviveTheNextConnectionConfirmation()
    {
        var z21 = CreateZ21Mock();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var runtime = CreateRuntime(z21.Object, eventBus: eventBus);
        await runtime.ActivateProjectAsync(Layout).ConfigureAwait(false);
        ConnectWithPowerOn(z21);
        var reports = 0;
        eventBus.Subscribe<RuntimeSnapshotChangedEvent>(changed =>
        {
            // The old connection still answers while the runtime announces the new attempt.
            if (changed.Snapshot is { IsZ21Connecting: true, IsTrackPowerKnown: false } && reports++ == 0) RaisePowerOn(z21);
        });

        await runtime.ConnectAsync().ConfigureAwait(false);
        RaiseConnected(z21, true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(reports, Is.GreaterThan(0));
            Assert.That(runtime.Current.IsTrackPowerKnown, Is.False);
        }
    }

    [Test]
    public async Task TakingOverAnOpenConnection_StartsWithUnknownTrackPower()
    {
        var z21 = CreateZ21Mock();
        z21.SetupGet(z => z.IsConnected).Returns(true);
        using var runtime = CreateRuntime(z21.Object);

        await runtime.StartAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(runtime.Current.IsConnected, Is.True);
            Assert.That(runtime.Current.IsTrackPowerKnown, Is.False);
        }
    }

    [Test]
    public async Task PowerCommand_IsSentWhileUnknownAndDoesNotMakeTrackPowerKnown([Values] bool turnOn)
    {
        var z21 = CreateZ21Mock();
        using var runtime = CreateRuntime(z21.Object);
        RaiseConnected(z21, true);

        await runtime.SetTrackPowerAsync(turnOn).ConfigureAwait(false);

        z21.Verify(z => z.SetTrackPowerOnAsync(It.IsAny<CancellationToken>()), Times.Exactly(turnOn ? 1 : 0));
        z21.Verify(z => z.SetTrackPowerOffAsync(It.IsAny<CancellationToken>()), Times.Exactly(turnOn ? 0 : 1));
        Assert.That(runtime.Current.IsTrackPowerKnown, Is.False);
    }

    private static XBusStatus Status(bool trackOff) =>
        new(emergencyStop: false, trackOff: trackOff, shortCircuit: false, programming: false);

    private static void ConnectWithPowerOn(Mock<IZ21> z21)
    {
        RaiseConnected(z21, true);
        RaisePowerOn(z21);
    }

    private static void RaiseConnected(Mock<IZ21> z21, bool isConnected) =>
        z21.Raise(z => z.OnConnectedChanged += null, isConnected);

    private static void RaisePowerOn(Mock<IZ21> z21) =>
        z21.Raise(z => z.OnXBusStatusChanged += null, Status(trackOff: false));

    private static void AssertTrackPower(MobaRuntimeService runtime, bool isKnown, bool isOn) =>
        Assert.That((runtime.Current.IsTrackPowerKnown, runtime.Current.IsTrackPowerOn), Is.EqualTo((isKnown, isOn)));

    private static readonly Project Layout = new() { Name = "Layout", Z21 = { IpAddress = "192.168.0.111" } };

    private static Mock<IZ21> CreateZ21Mock()
    {
        var z21Mock = new Mock<IZ21>();
        z21Mock.SetupGet(z => z.TrafficMonitor).Returns((Z21Monitor?)null);
        z21Mock.SetupGet(z => z.IsConnected).Returns(false);
        z21Mock.Setup(z => z.SetTrackPowerOnAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        z21Mock.Setup(z => z.SetTrackPowerOffAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        z21Mock.Setup(z => z.ConnectAsync(It.IsAny<System.Net.IPAddress>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        z21Mock.Setup(z => z.DisconnectAsync()).Returns(Task.CompletedTask);
        return z21Mock;
    }

    // Without an active project the runtime has no Z21 to connect to.
    private MobaRuntimeService CreateRuntime(IZ21 z21, AppSettings? settings = null, IEventBus? eventBus = null) =>
        _runtimes.Create(z21, new TestRuntimeOptions
        {
            Settings = settings,
            EventBus = eventBus,
            // As in the hosts, the runtime connects to the Z21 of the project it runs.
            EndpointSource = new ProjectZ21EndpointSource(() => Layout)
        });
}
