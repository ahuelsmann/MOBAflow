// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Interface;

using Contracts.Runtime;

using Domain;

using Model;

/// <summary>
/// Read-only runtime snapshot access.
/// </summary>
public interface IRuntimeSnapshotProvider
{
    MobaRuntimeSnapshot Current { get; }
}

/// <summary>
/// Runtime lifecycle and Z21 connection. ViewModels may use this role; operator commands go through the
/// runtime command gateway instead.
/// </summary>
public interface IConnectionRuntime
{
    Task StartAsync(CancellationToken cancellationToken = default);

    Task ActivateProjectAsync(Project editableProject, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retires the active project's feedback sources, journey manager, and interlocking runtime when no project is selected.
    /// </summary>
    Task DeactivateProjectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>
    /// Refreshes the runtime's snapshot of the active project's master data after an editor change, without
    /// restarting project execution. Journey progress, running workflows and current signal aspects are kept;
    /// a running workflow finishes with the master data it started with. Ignored for another project.
    /// </summary>
    Task UpdateProjectAsync(Project editableProject, CancellationToken cancellationToken = default);

    Task ConnectAsync(CancellationToken cancellationToken = default);

    Task DisconnectAsync(CancellationToken cancellationToken = default);

    /// <summary>Logs off a phone connection during project selection without stopping the layout's trains.</summary>
    Task DisconnectForProjectSwitchAsync(CancellationToken cancellationToken = default);

    Task RequestSystemStateAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Locomotive command role of the runtime.
/// </summary>
public interface ILocomotiveRuntime
{
    Task SetLocomotiveDriveAsync(int address, int speed, bool forward, CancellationToken cancellationToken = default);

    Task SetLocomotiveFunctionAsync(int address, int functionIndex, bool isOn, CancellationToken cancellationToken = default);

    Task SetAllLocomotiveFunctionsOffAsync(int address, CancellationToken cancellationToken = default);

    Task RequestLocomotiveInfoAsync(int address, CancellationToken cancellationToken = default);
}

/// <summary>
/// Layout control commands: track power, fail-safe, feedback simulation, journeys, counters, signals and turnouts.
/// </summary>
public interface ILayoutControlRuntime
{
    Task SetTrackPowerAsync(bool isOn, CancellationToken cancellationToken = default);

    Task AcknowledgeFailSafeAsync(CancellationToken cancellationToken = default);

    Task SimulateFeedbackAsync(int inPort, CancellationToken cancellationToken = default);

    Task ResetJourneyAsync(Guid journeyId, CancellationToken cancellationToken = default);

    Task ResetInPortCountersAsync(CancellationToken cancellationToken = default);

    Task SetInPortCounterAsync(uint inPort, ulong value, CancellationToken cancellationToken = default);

    Task ResetInPortCounterAsync(uint inPort, CancellationToken cancellationToken = default);

    Task SetSignalAspectAsync(Guid signalId, SignalAspect signalAspect, CancellationToken cancellationToken = default);

    Task SendTurnoutCommandAsync(int decoderAddress, int output, bool activate, bool queue = false, CancellationToken cancellationToken = default);
}

/// <summary>
/// Runtime traffic monitoring and polling diagnostics.
/// </summary>
public interface ITrafficMonitor
{
    void SetSystemStatePollingInterval(int intervalSeconds);

    IReadOnlyList<Z21TrafficPacket> GetTrafficPackets();

    void ClearTrafficMonitor();
}

/// <summary>
/// Complete runtime surface for hosts, runtime command gateways and runtime services.
/// ViewModels depend on <see cref="IRuntimeSnapshotProvider"/>, <see cref="IConnectionRuntime"/> and
/// <see cref="ITrafficMonitor"/> and send commands through the runtime command gateway.
/// </summary>
public interface IMobaRuntime :
    IRuntimeSnapshotProvider,
    IConnectionRuntime,
    ILocomotiveRuntime,
    ILayoutControlRuntime,
    ITrafficMonitor
{
}
