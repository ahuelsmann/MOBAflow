// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service.AutomationTestbench;

using Common.Events;

using Domain;

using Interface;

using Model;

using System.Net;

/// <summary>
/// Private synthetic <see cref="IZ21"/> implementation used inside isolated automation runs.
/// Delivers typed logical feedback pulses on a run-owned bus and rejects any live command-station calls.
/// </summary>
internal sealed class SyntheticFeedbackSource(IEventBus eventBus, VirtualAutomationClock clock) : IZ21
{
    private readonly IEventBus _eventBus = eventBus ?? throw new ArgumentNullException(nameof(eventBus));
    private readonly VirtualAutomationClock _clock = clock ?? throw new ArgumentNullException(nameof(clock));

    public event Feedback? Received;

    event Action<int, Guid>? IZ21Connection.FeedbackReleased { add { } remove { } }

    event SystemStateChanged? IZ21Connection.OnSystemStateChanged { add { } remove { } }

    event XBusStatusChanged? IZ21Connection.OnXBusStatusChanged { add { } remove { } }

    event Action? IZ21Connection.OnConnectionLost { add { } remove { } }

    event Action<bool>? IZ21Connection.OnConnectedChanged { add { } remove { } }

    event Action<LocoInfo>? ILocoControl.OnLocoInfoChanged { add { } remove { } }

    event VersionInfoChanged? IZ21Diagnostics.OnVersionInfoChanged { add { } remove { } }

    public bool IsConnected => true;

    public Z21Monitor? TrafficMonitor => null;

    public Z21VersionInfo? VersionInfo => null;

    public Z21EventPipelineSnapshot EventPipelineSnapshot => new(0, 0, 0, 0, 0, 0, 0, 0, 0);

    /// <summary>
    /// Synchronously injects one typed logical feedback input into the isolated runtime graph.
    /// </summary>
    public void Emit(FeedbackSyntheticInput input, Guid correlationId)
    {
        ArgumentNullException.ThrowIfNull(input);
        var inPort = checked((int)input.InPort);
        var resolvedCorrelationId = correlationId == Guid.Empty ? Guid.NewGuid() : correlationId;

        if (input.IsActive)
        {
            var packet = BuildFeedbackPacket(inPort);
            var feedback = new FeedbackResult(packet, resolvedCorrelationId);
            Received?.Invoke(feedback);
            _eventBus.Publish(new FeedbackReceivedEvent(inPort, resolvedCorrelationId));
            _eventBus.Publish(new FeedbackStateChangedEvent(inPort, true, resolvedCorrelationId));
            return;
        }

        _eventBus.Publish(new FeedbackStateChangedEvent(inPort, false, resolvedCorrelationId));
    }

    private static byte[] BuildFeedbackPacket(int inPort)
    {
        var portIndex = Math.Max(inPort - 1, 0);
        var groupNumber = portIndex / 64;
        var byteIndex = portIndex % 64 / 8;
        var bitPosition = portIndex % 8;

        var content = new byte[15];
        content[0] = 0x0F;
        content[1] = 0x00;
        content[2] = 0x80;
        content[3] = 0x00;
        content[4] = checked((byte)groupNumber);
        content[5 + byteIndex] = (byte)(1 << bitPosition);
        return content;
    }

    public Task ConnectAsync(IPAddress address, int port = 21105, CancellationToken cancellationToken = default) =>
        ThrowForbidden();

    public Task DisconnectAsync() => Task.CompletedTask;

    public Task SetTrackPowerOnAsync(CancellationToken cancellationToken = default) => ThrowForbidden();

    public Task SetTrackPowerOffAsync(CancellationToken cancellationToken = default) => ThrowForbidden();

    public Task SetEmergencyStopAsync(CancellationToken cancellationToken = default) => ThrowForbidden();

    public Task GetStatusAsync(CancellationToken cancellationToken = default) => ThrowForbidden();

    public Task RecoverConnectionAsync(IPAddress address, int port = 21105, CancellationToken cancellationToken = default) =>
        ThrowForbidden();

    public Task SetLocoDriveAsync(int address, int speed, bool forward, CancellationToken cancellationToken = default) =>
        ThrowForbidden();

    public Task SetLocoFunctionAsync(int address, int functionIndex, bool on, CancellationToken cancellationToken = default) =>
        ThrowForbidden();

    public Task SetAllLocoFunctionsOffAsync(int address, CancellationToken cancellationToken = default) => ThrowForbidden();

    public Task GetLocoInfoAsync(int address, CancellationToken cancellationToken = default) => ThrowForbidden();

    public Task SetTurnoutAsync(int decoderAddress, int output, bool activate, bool queue = false, CancellationToken cancellationToken = default) =>
        ThrowForbidden();

    public Task SetExtAccessoryAsync(int extAccessoryAddress, int commandValue, CancellationToken cancellationToken = default) =>
        ThrowForbidden();

    public Task GetTurnoutInfoAsync(int decoderAddress, CancellationToken cancellationToken = default) => ThrowForbidden();

    public Task SendCommandAsync(byte[] sendBytes) => ThrowForbidden();

    public Task SendCommandAsync(byte[] sendBytes, CancellationToken cancellationToken) => ThrowForbidden();

    public Task GetRailComDataAsync(int address, CancellationToken cancellationToken = default) => ThrowForbidden();

    public void SimulateFeedback(int inPort) =>
        throw new InvalidOperationException("Direct Z21 SimulateFeedback is forbidden during isolated testbench execution.");

    public void SetSystemStatePollingInterval(int intervalSeconds)
    {
        _ = _clock;
        _ = intervalSeconds;
    }

    public void Dispose()
    {
        Received = null;
    }

    private static Task ThrowForbidden() =>
        throw new InvalidOperationException("Live Z21 transport calls are forbidden in isolated testbench execution.");
}
