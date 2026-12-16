// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Backend;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Protocol;
using Moba.Backend.Simulation;
using Moba.Common.Events;
using Moba.Test.Helpers;

/// <summary>
/// The production <see cref="Moba.Backend.Z21"/> client connects to the simulated Z21 and works as with hardware;
/// the wire capture shows exactly what the client sent (#476).
/// </summary>
[TestFixture]
internal static class SimulatedZ21IntegrationTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Test]
    public static async Task Connect_ConfirmsTheConnection_ReadsTheVersion_AndSendsTheLiteralHandshake()
    {
        using var transport = CreateTransport();
        var z21 = TestRuntimes.CreateZ21(transport, new EventBus(NullLogger<EventBus>.Instance));
        var hardwareKnown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        z21.OnVersionInfoChanged += info =>
        {
            if (info.HardwareTypeCode != 0 && info.SerialNumber != 0)
            {
                hardwareKnown.TrySetResult();
            }
        };

        try
        {
            await z21.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
            await hardwareKnown.Task.WaitAsync(Timeout).ConfigureAwait(false);

            var sent = transport.GetWireFrames().Take(5).Select(frame => frame.Data.ToArray());
            using (Assert.EnterMultipleScope())
            {
                Assert.That(z21.IsConnected, Is.True);
                Assert.That(z21.VersionInfo!.SerialNumber, Is.EqualTo(SimulatedZ21Device.SerialNumber));
                Assert.That(z21.VersionInfo.HardwareTypeCode, Is.EqualTo(Z21Protocol.HardwareType.Z21New));
                Assert.That(sent, Is.EqualTo(new[]
                {
                    new byte[] { 0x04, 0x00, 0x85, 0x00 },
                    new byte[] { 0x08, 0x00, 0x50, 0x00, 0x03, 0x01, 0x00, 0x00 },
                    new byte[] { 0x07, 0x00, 0x40, 0x00, 0x21, 0x24, 0x05 },
                    new byte[] { 0x04, 0x00, 0x10, 0x00 },
                    new byte[] { 0x04, 0x00, 0x1A, 0x00 }
                }));
            }
        }
        finally
        {
            await z21.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Test]
    public static async Task TrackPowerOffAndStop_ReachTheClientAsSystemStateBroadcasts()
    {
        using var transport = CreateTransport();
        var z21 = TestRuntimes.CreateZ21(transport, new EventBus(NullLogger<EventBus>.Instance));
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var trackOff = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        z21.OnConnectedChanged += isConnected =>
        {
            if (isConnected)
            {
                connected.TrySetResult();
            }
        };
        z21.OnSystemStateChanged += state =>
        {
            if (state.CentralState == Z21Protocol.CentralState.TrackVoltageOff)
            {
                trackOff.TrySetResult();
            }

            if (state.CentralState == Z21Protocol.CentralState.EmergencyStop)
            {
                stopped.TrySetResult();
            }
        };

        try
        {
            await z21.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
            await connected.Task.WaitAsync(Timeout).ConfigureAwait(false);

            await z21.SetTrackPowerOffAsync().ConfigureAwait(false);
            await trackOff.Task.WaitAsync(Timeout).ConfigureAwait(false);
            await z21.SetTrackPowerOnAsync().ConfigureAwait(false);
            await z21.SetEmergencyStopAsync().ConfigureAwait(false);
            await stopped.Task.WaitAsync(Timeout).ConfigureAwait(false);

            Assert.That(transport.GetState(), Is.EqualTo(new SimulatedZ21State(
                TrackPowerOn: true, EmergencyStop: true, BroadcastFlags: Z21Protocol.BroadcastFlags.Basic)));
        }
        finally
        {
            await z21.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Test]
    public static async Task PowerAndStopCommands_ReachTheClientAsLiteralXBusBroadcasts_InCommandOrder()
    {
        using var transport = CreateTransport();
        var z21 = TestRuntimes.CreateZ21(transport, new EventBus(NullLogger<EventBus>.Instance));
        var xBus = new System.Collections.Concurrent.ConcurrentQueue<byte[]>();
        transport.Received += (_, args) =>
        {
            if (args.Buffer.Length == 7 && args.Buffer[4] is 0x61 or 0x81)
            {
                xBus.Enqueue(args.Buffer);
            }
        };

        try
        {
            await z21.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
            await z21.SetTrackPowerOffAsync().ConfigureAwait(false);
            await z21.SetTrackPowerOnAsync().ConfigureAwait(false);
            await z21.SetEmergencyStopAsync().ConfigureAwait(false);

            var deadline = DateTime.UtcNow + Timeout;
            while (xBus.Count < 3 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(10).ConfigureAwait(false);
            }

            Assert.That(xBus, Is.EqualTo(new[]
            {
                new byte[] { 0x07, 0x00, 0x40, 0x00, 0x61, 0x00, 0x61 },
                new byte[] { 0x07, 0x00, 0x40, 0x00, 0x61, 0x01, 0x60 },
                new byte[] { 0x07, 0x00, 0x40, 0x00, 0x81, 0x00, 0x81 }
            }));
        }
        finally
        {
            await z21.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Test]
    public static async Task PowerAndStopCommands_UpdateRuntimeViewAndXBusStatusOverSimulator()
    {
        using var transport = CreateTransport();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = TestRuntimes.CreateZ21(transport, eventBus);
        using var runtimes = new TestRuntimes();
        using var runtime = runtimes.Create(z21, new TestRuntimeOptions { EventBus = eventBus });

        var sawInitialOn = new TaskCompletionSource<XBusStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sawTrackOff = new TaskCompletionSource<XBusStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sawTrackOn = new TaskCompletionSource<XBusStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sawStopped = new TaskCompletionSource<XBusStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        var phase = 0;

        eventBus.Subscribe<XBusStatusChangedEvent>(e =>
        {
            var status = new XBusStatus(e.EmergencyStop, e.TrackOff, e.ShortCircuit, e.Programming);
            switch (Volatile.Read(ref phase))
            {
                case 0 when status is { TrackOff: false, EmergencyStop: false, ShortCircuit: false, Programming: false }:
                    sawInitialOn.TrySetResult(status);
                    break;
                case 1 when status is { TrackOff: true, EmergencyStop: false, ShortCircuit: false, Programming: false }:
                    sawTrackOff.TrySetResult(status);
                    break;
                case 2 when status is { TrackOff: false, EmergencyStop: false, ShortCircuit: false, Programming: false }:
                    sawTrackOn.TrySetResult(status);
                    break;
                case 3 when status is { EmergencyStop: true, TrackOff: false, ShortCircuit: false, Programming: false }:
                    sawStopped.TrySetResult(status);
                    break;
            }
        });

        try
        {
            await z21.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
            await z21.SetTrackPowerOnAsync().ConfigureAwait(false);
            await sawInitialOn.Task.WaitAsync(Timeout).ConfigureAwait(false);

            // Disable SystemState broadcasts (0x100) so the runtime view updates strictly via LAN_X_BC_* / LAN_X_BC_STOPPED.
            await z21.SendCommandAsync([0x08, 0x00, 0x50, 0x00, 0x01, 0x00, 0x00, 0x00]).ConfigureAwait(false);
            var deadline = DateTime.UtcNow + Timeout;
            while (transport.GetState().BroadcastFlags != Z21Protocol.BroadcastFlags.Driving && DateTime.UtcNow < deadline)
            {
                await Task.Delay(10).ConfigureAwait(false);
            }
            Assert.That(transport.GetState().BroadcastFlags, Is.EqualTo(Z21Protocol.BroadcastFlags.Driving));

            Volatile.Write(ref phase, 1);
            await z21.SetTrackPowerOffAsync().ConfigureAwait(false);
            var offStatus = await sawTrackOff.Task.WaitAsync(Timeout).ConfigureAwait(false);
            var offSnapshot = runtime.Current;

            Volatile.Write(ref phase, 2);
            await z21.SetTrackPowerOnAsync().ConfigureAwait(false);
            var onStatus = await sawTrackOn.Task.WaitAsync(Timeout).ConfigureAwait(false);
            var onSnapshot = runtime.Current;

            Volatile.Write(ref phase, 3);
            await z21.SetEmergencyStopAsync().ConfigureAwait(false);
            var stoppedStatus = await sawStopped.Task.WaitAsync(Timeout).ConfigureAwait(false);
            var stoppedSnapshot = runtime.Current;

            using (Assert.EnterMultipleScope())
            {
                Assert.That(offStatus, Is.EqualTo(new XBusStatus(false, true, false, false)));
                Assert.That((offSnapshot.IsTrackPowerOn, offSnapshot.IsEmergencyStopActive), Is.EqualTo((false, false)));

                Assert.That(onStatus, Is.EqualTo(new XBusStatus(false, false, false, false)));
                Assert.That((onSnapshot.IsTrackPowerOn, onSnapshot.IsEmergencyStopActive), Is.EqualTo((true, false)));

                Assert.That(stoppedStatus, Is.EqualTo(new XBusStatus(true, false, false, false)));
                Assert.That((stoppedSnapshot.IsTrackPowerOn, stoppedSnapshot.IsEmergencyStopActive), Is.EqualTo((true, true)));
            }
        }
        finally
        {
            await z21.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Test]
    public static async Task ACancellationDuringTheHandshake_FailsTyped_AndDisconnectEndsTheSession()
    {
        using var transport = CreateTransport();
        var z21 = TestRuntimes.CreateZ21(transport, new EventBus(NullLogger<EventBus>.Instance));
        using var cancellation = new CancellationTokenSource();
        transport.Received += (_, _) => cancellation.Cancel();

        try
        {
            await Assert.CatchAsync<OperationCanceledException>(
                () => z21.ConnectAsync(SimulatedZ21Address.SimulatorAddress, cancellationToken: cancellation.Token)).ConfigureAwait(false);

            await z21.DisconnectAsync().ConfigureAwait(false);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(transport.IsConnected, Is.False);
                Assert.That(z21.IsConnected, Is.False);
            }
        }
        finally
        {
            await z21.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static SimulatedZ21Transport CreateTransport() =>
        new(NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System);
}
